using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TestMigration.KeyMigration.Abstractions;
using TestMigration.KeyMigration.Postgres;

namespace TestMigration.KeyMigration;

/// <summary>
/// Zero-downtime migration strategy using the "shadow column" technique.
///
/// Production Algorithm:
/// ──────────────────────────────────────────────────────────────────────
///  Phase 0 – Validate       : Table/column type pre-flight check.
///  Phase 1 – Add Shadow      : ADD COLUMN "pk_new" target_type NULL.
///  Phase 2 – Backfill Batches: Select un-migrated rows → convert in app
///                              → bulk UPDATE via unnest(); short tx per batch.
///  Phase 3 – Finalize Shadow : SET NOT NULL + SET DEFAULT on shadow column.
///  Phase 4 – Swap FK Children: Update child FK columns from old→new values.
///  Phase 5 – Drop Old PK     : DROP CONSTRAINT pk; RENAME shadow → pk name;
///                              RENAME old pk → "_old_id".
///  Phase 6 – New PK          : ADD CONSTRAINT pk PRIMARY KEY (new column).
///  Phase 7 – Drop Retired    : DROP COLUMN "_old_id".
///  Phase 8 – REINDEX         : REINDEX TABLE for index consistency.
/// ──────────────────────────────────────────────────────────────────────
///
/// Each batch UPDATE runs in its own short transaction to avoid WAL bloat
/// on large tables and to keep deadlock windows minimal.
/// </summary>
/// <typeparam name="TSource">Source (old) key CLR type.</typeparam>
/// <typeparam name="TTarget">Target (new) key CLR type.</typeparam>
public sealed class ShadowColumnMigrationStrategy<TSource, TTarget>
    : BaseMigrationStrategy<TSource, TTarget>
{
    private readonly DbContext _db;
    private readonly IKeyConverter<TSource, TTarget> _converter;
    private readonly ILogger<ShadowColumnMigrationStrategy<TSource, TTarget>> _logger;

    public ShadowColumnMigrationStrategy(
        DbContext db,
        IKeyConverter<TSource, TTarget> converter,
        ILogger<ShadowColumnMigrationStrategy<TSource, TTarget>> logger)
        : base(logger)
    {
        _db = db;
        _converter = converter;
        _logger = logger;
    }

    // ── Pre-flight ────────────────────────────────────────────────────────────

    public override async Task<bool> ValidateAsync(
        IMigrationContext context, CancellationToken ct = default)
    {
        var connection = _db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using var cmd = connection.CreateCommand();

        // 1. Table must exist
        cmd.CommandText = PostgresMigrationSqlBuilder.TableExistsSql(context.Schema, context.TableName);
        var tableCount = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        if (tableCount == 0)
        {
            _logger.LogError("[Validate] Table [{Schema}].[{Table}] not found.", context.Schema, context.TableName);
            return false;
        }

        // 2. PK column must exist
        cmd.CommandText = PostgresMigrationSqlBuilder.ColumnExistsSql(
            context.Schema, context.TableName, context.PrimaryKeyColumn);
        var colCount = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        if (colCount == 0)
        {
            _logger.LogError("[Validate] PK column [{Col}] not found.", context.PrimaryKeyColumn);
            return false;
        }

        _logger.LogInformation("[Validate] Pre-flight passed for [{Schema}].[{Table}].",
            context.Schema, context.TableName);
        return true;
    }

    // ── Rollback ──────────────────────────────────────────────────────────────

    public override async Task RollbackAsync(IMigrationContext context, CancellationToken ct = default)
    {
        _logger.LogWarning("[Rollback] Dropping shadow column [{Shadow}] if it exists.",
            context.ShadowColumnName);
        var sql = PostgresMigrationSqlBuilder.DropColumn(
            context.Schema, context.TableName, context.ShadowColumnName);
        await _db.Database.ExecuteSqlRawAsync(sql, ct);
    }

    // ── Core algorithm ────────────────────────────────────────────────────────

    protected override async Task<(long RowsMigrated, List<BatchError> Errors)> ExecuteCoreAsync(
        IMigrationContext context, CancellationToken ct)
    {
        long totalRows = 0;
        var errors = new List<BatchError>();
        var pgTargetType = MapClrTypeToPostgres(context.TargetType);
        var pgSourceType = MapClrTypeToPostgres(context.SourceType);
        var retiredPkColumn = $"{context.PrimaryKeyColumn}_old";

        // ── Phase 1: Add shadow column ────────────────────────────────────────
        _logger.LogInformation("[Phase 1] Adding shadow column [{Shadow}] ({Type}).",
            context.ShadowColumnName, pgTargetType);
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.AddShadowColumn(
                context.Schema, context.TableName,
                context.ShadowColumnName, pgTargetType), ct);

        // ── Phase 2: Batch backfill ───────────────────────────────────────────
        _logger.LogInformation("[Phase 2] Starting batch backfill (batchSize={Size}).", context.BatchSize);
        totalRows = await BackfillInBatchesAsync(context, pgSourceType, pgTargetType, errors, ct);

        if (errors.Count > 0)
        {
            _logger.LogError("[Phase 2] {Count} batch(es) failed. Aborting phase transitions.", errors.Count);
            return (totalRows, errors);
        }

        // ── Phase 3: Make shadow column NOT NULL ──────────────────────────────
        _logger.LogInformation("[Phase 3] Setting NOT NULL on shadow column.");
        var defaultExpr = pgTargetType == "uuid" ? "gen_random_uuid()" : "0";
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.MakeShadowColumnNotNull(
                context.Schema, context.TableName,
                context.ShadowColumnName, defaultExpr), ct);

        // ── Phase 4: Backfill FK child columns ────────────────────────────────
        if (context.DependentForeignKeys.Count > 0)
        {
            _logger.LogInformation("[Phase 4] Backfilling {Count} FK child table(s).",
                context.DependentForeignKeys.Count);
            await BackfillChildTablesAsync(context, pgTargetType, ct);
        }

        // ── Phase 5: PK surgery ───────────────────────────────────────────────
        _logger.LogInformation("[Phase 5] Swapping PK columns.");
        var pkConstraintName = $"pk_{context.TableName}";
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.DropPrimaryKey(context.Schema, context.TableName, pkConstraintName), ct);
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.RenameColumn(
                context.Schema, context.TableName, context.PrimaryKeyColumn, retiredPkColumn), ct);
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.RenameColumn(
                context.Schema, context.TableName, context.ShadowColumnName, context.PrimaryKeyColumn), ct);

        // ── Phase 6: Restore PK constraint ───────────────────────────────────
        _logger.LogInformation("[Phase 6] Re-creating primary key constraint.");
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.AddPrimaryKey(
                context.Schema, context.TableName, context.PrimaryKeyColumn, pkConstraintName), ct);

        // ── Phase 7: Drop retired column ─────────────────────────────────────
        _logger.LogInformation("[Phase 7] Dropping retired column [{Retired}].", retiredPkColumn);
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.DropColumn(context.Schema, context.TableName, retiredPkColumn), ct);

        _logger.LogInformation("[Shadow Migration] All phases complete. Total rows: {Total}.", totalRows);
        return (totalRows, errors);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<long> BackfillInBatchesAsync(
        IMigrationContext context,
        string pgSourceType,
        string pgTargetType,
        List<BatchError> errors,
        CancellationToken ct)
    {
        long totalRows = 0;
        int batchIndex = 0;
        long selectOffset = 0;

        var selectSql = PostgresMigrationSqlBuilder.SelectBatchForBackfill(
            context.Schema, context.TableName,
            context.PrimaryKeyColumn, context.ShadowColumnName,
            context.BatchSize);

        var updateSql = PostgresMigrationSqlBuilder.BulkUpdateShadowColumn(
            context.Schema, context.TableName,
            context.PrimaryKeyColumn, context.ShadowColumnName,
            pgSourceType, pgTargetType);

        var connection = (NpgsqlConnection)_db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            // 1. Select batch of un-migrated source IDs
            var sourceIds = new List<TSource>(context.BatchSize);
            await using (var selectCmd = new NpgsqlCommand(selectSql, connection))
            {
                await using var reader = await selectCmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    sourceIds.Add(reader.GetFieldValue<TSource>(0));
            }

            if (sourceIds.Count == 0)
                break; // All rows backfilled

            // 2. Convert in application (custom IKeyConverter)
            var targetIds = new List<TTarget>(sourceIds.Count);
            var skipped = 0;
            foreach (var src in sourceIds)
            {
                if (!_converter.CanConvert(src))
                {
                    skipped++;
                    continue;
                }
                targetIds.Add(_converter.Convert(src));
            }

            if (skipped > 0)
                _logger.LogWarning("[Backfill] Batch {Batch}: skipped {Skip} rows (CanConvert=false).",
                    batchIndex, skipped);

            // 3. Bulk UPDATE via unnest — one short transaction per batch
            try
            {
                await using var tx = await connection.BeginTransactionAsync(ct);
                await using (var updateCmd = new NpgsqlCommand(updateSql, connection, tx))
                {
                    updateCmd.Parameters.AddWithValue("source_ids", sourceIds.ToArray());
                    updateCmd.Parameters.AddWithValue("target_ids", targetIds.ToArray());
                    await updateCmd.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);

                totalRows += sourceIds.Count - skipped;
                _logger.LogDebug("[Backfill] Batch {Batch} committed ({Rows} rows).",
                    batchIndex, sourceIds.Count - skipped);
            }
            catch (Exception ex)
            {
                errors.Add(new BatchError(batchIndex, selectOffset, ex));
                _logger.LogError(ex, "[Backfill] Batch {Batch} failed at offset {Offset}.",
                    batchIndex, selectOffset);
                break; // Abort remaining batches on error
            }

            selectOffset += sourceIds.Count;
            batchIndex++;
        }

        return totalRows;
    }

    private async Task BackfillChildTablesAsync(
        IMigrationContext context, string pgTargetType, CancellationToken ct)
    {
        foreach (var fk in context.DependentForeignKeys)
        {
            _logger.LogInformation("[Phase 4] Backfilling FK [{Schema}].[{Table}].[{Col}].",
                fk.ChildSchema, fk.ChildTable, fk.ForeignKeyColumn);

            var sql = PostgresMigrationSqlBuilder.BackfillChildForeignKey(
                fk.ChildSchema, fk.ChildTable, fk.ForeignKeyColumn,
                context.Schema, context.TableName,
                $"{context.PrimaryKeyColumn}_old", context.PrimaryKeyColumn,
                pgTargetType);

            await _db.Database.ExecuteSqlRawAsync(sql, ct);
        }
    }

    // Schema rebuild is done in Phase 8 via base class RebuildIndexesAsync override below
    protected override async Task RebuildIndexesAsync(IMigrationContext context, CancellationToken ct)
    {
        _logger.LogInformation("[Phase 8] REINDEX TABLE [{Schema}].[{Table}].",
            context.Schema, context.TableName);
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.ReindexTable(context.Schema, context.TableName), ct);
    }

    private static string MapClrTypeToPostgres(Type t)
    {
        if (t == typeof(Guid)) return "uuid";
        if (t == typeof(int)) return "integer";
        if (t == typeof(long)) return "bigint";
        if (t == typeof(string)) return "text";
        throw new NotSupportedException($"CLR type '{t.Name}' has no default PostgreSQL mapping. " +
                                        "Override MapClrTypeToPostgres or supply pgTargetType explicitly.");
    }
}
