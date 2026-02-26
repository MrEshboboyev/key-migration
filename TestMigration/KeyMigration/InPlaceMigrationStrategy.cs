using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TestMigration.KeyMigration.Abstractions;
using TestMigration.KeyMigration.Postgres;

namespace TestMigration.KeyMigration;

/// <summary>
/// An in-place migration strategy that uses <c>ALTER TABLE ... ALTER COLUMN ... TYPE</c>
/// to change the PK column type directly.
///
/// <b>Characteristics:</b>
/// <list type="bullet">
///   <item><description>Acquires an ACCESS EXCLUSIVE lock for the duration of the ALTER.</description></item>
///   <item><description>Suitable for small tables (&lt;100k rows) or maintenance-window migrations.</description></item>
///   <item><description>Requires a USING expression that PostgreSQL can evaluate inline.</description></item>
///   <item><description>Does NOT support application-side custom converters — the cast happens in the database.</description></item>
/// </list>
///
/// For production systems with millions of rows use <see cref="ShadowColumnMigrationStrategy{TSource,TTarget}"/> instead.
/// </summary>
/// <typeparam name="TSource">Source key CLR type.</typeparam>
/// <typeparam name="TTarget">Target key CLR type.</typeparam>
public sealed class InPlaceMigrationStrategy<TSource, TTarget>
    : BaseMigrationStrategy<TSource, TTarget>
{
    private readonly DbContext _db;
    private readonly ILogger<InPlaceMigrationStrategy<TSource, TTarget>> _logger;

    /// <summary>
    /// Optional SQL USING expression for the column type cast, e.g.
    /// <c>"id::text::uuid"</c> or <c>"gen_random_uuid()"</c>.
    /// If null, defaults to a direct cast: <c>"{column}::{pgNewType}"</c>.
    /// </summary>
    public string? UsingExpression { get; set; }

    public InPlaceMigrationStrategy(
        DbContext db,
        ILogger<InPlaceMigrationStrategy<TSource, TTarget>> logger)
        : base(logger)
    {
        _db = db;
        _logger = logger;
    }

    public override async Task<bool> ValidateAsync(
        IMigrationContext context, CancellationToken ct = default)
    {
        var sql = PostgresMigrationSqlBuilder.TableExistsSql(context.Schema, context.TableName);
        var connection = _db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var result = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        return result > 0;
    }

    protected override async Task<(long RowsMigrated, List<BatchError> Errors)> ExecuteCoreAsync(
        IMigrationContext context, CancellationToken ct)
    {
        var pgTargetType = MapClrTypeToPostgres(context.TargetType);
        var pgSourceType = MapClrTypeToPostgres(context.SourceType);
        var usingExpr = UsingExpression ?? $"\"{context.PrimaryKeyColumn}\"::{pgTargetType}";

        _logger.LogWarning(
            "[InPlace] Executing ALTER COLUMN on [{Schema}].[{Table}] — table will be exclusively locked.",
            context.Schema, context.TableName);

        // Drop FK constraints first (tracked by base class)
        foreach (var fk in context.DependentForeignKeys)
        {
            await _db.Database.ExecuteSqlRawAsync(
                PostgresMigrationSqlBuilder.DropForeignKey(fk.ChildSchema, fk.ChildTable, fk.ConstraintName), ct);
        }

        // Alter PK column type in-place
        var alterSql = PostgresMigrationSqlBuilder.AlterColumnType(
            context.Schema, context.TableName,
            context.PrimaryKeyColumn, pgTargetType, usingExpr);

        await _db.Database.ExecuteSqlRawAsync(alterSql, ct);
        _logger.LogInformation("[InPlace] ALTER COLUMN complete.");

        // Re-create FK constraints with updated types
        foreach (var fk in context.DependentForeignKeys)
        {
            // Also alter the FK column in child table
            var childAlter = PostgresMigrationSqlBuilder.AlterColumnType(
                fk.ChildSchema, fk.ChildTable, fk.ForeignKeyColumn,
                pgTargetType, $"\"{fk.ForeignKeyColumn}\"::{pgTargetType}");
            await _db.Database.ExecuteSqlRawAsync(childAlter, ct);

            var addFk = PostgresMigrationSqlBuilder.AddForeignKey(
                fk.ChildSchema, fk.ChildTable, fk.ForeignKeyColumn, fk.ConstraintName,
                context.Schema, context.TableName, context.PrimaryKeyColumn);
            await _db.Database.ExecuteSqlRawAsync(addFk, ct);
        }

        // Row count is unknown without a SELECT COUNT(*) — return -1 to signal "all rows"
        _logger.LogInformation("[InPlace] In-place migration finished.");
        return (-1L, []);
    }

    protected override async Task RebuildIndexesAsync(IMigrationContext context, CancellationToken ct)
    {
        await _db.Database.ExecuteSqlRawAsync(
            PostgresMigrationSqlBuilder.ReindexTable(context.Schema, context.TableName), ct);
    }

    private static string MapClrTypeToPostgres(Type t)
    {
        if (t == typeof(Guid)) return "uuid";
        if (t == typeof(int)) return "integer";
        if (t == typeof(long)) return "bigint";
        if (t == typeof(string)) return "text";
        throw new NotSupportedException($"No default PostgreSQL mapping for CLR type '{t.Name}'.");
    }
}
