using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace TestMigration.KeyMigration.Abstractions;

/// <summary>
/// Abstract Template Method base for all migration strategies.
/// 
/// The sealed <see cref="MigrateAsync"/> method orchestrates the invariant
/// workflow. Subclasses implement only <see cref="ExecuteCoreAsync"/>, where
/// the actual schema surgery takes place.
/// 
/// Workflow:
///   ┌────────────────────────────────────┐
///   │  1. ValidateAsync (pre-flight)     │
///   │  2. DisableConstraintsAsync        │
///   │  3. ExecuteCoreAsync  ◄── override │
///   │  4. RebuildIndexesAsync            │
///   │  5. EnableConstraintsAsync         │
///   │  6. AuditAsync                     │
///   └────────────────────────────────────┘
/// </summary>
/// <typeparam name="TSource">Source key type.</typeparam>
/// <typeparam name="TTarget">Target key type.</typeparam>
public abstract class BaseMigrationStrategy<TSource, TTarget>
    : IMigrationStrategy<TSource, TTarget>
{
    private readonly ILogger _logger;
    private readonly List<string> _droppedConstraints = [];

    protected BaseMigrationStrategy(ILogger logger)
    {
        _logger = logger;
    }

    // ── Public contract ──────────────────────────────────────────────────────

    /// <summary>
    /// The sealed orchestration entry point. Runs the full Template Method
    /// workflow and returns a <see cref="MigrationResult"/>.
    /// </summary>
    public async Task<MigrationResult> MigrateAsync(
        IMigrationContext context,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        long totalRows = 0;
        var errors = new List<BatchError>();

        _logger.LogInformation(
            "[Migration] Starting {Strategy} on [{Schema}].[{Table}] ({Source}→{Target})",
            GetType().Name, context.Schema, context.TableName,
            typeof(TSource).Name, typeof(TTarget).Name);

        try
        {
            // Step 1 – pre-flight validation
            var valid = await ValidateAsync(context, ct);
            if (!valid)
            {
                _logger.LogError("[Migration] Pre-flight validation failed. Aborting.");
                return MigrationResult.Failed(
                    [new BatchError(0, 0, new InvalidOperationException("Pre-flight validation failed."))],
                    0, sw.Elapsed);
            }

            // Step 2 – disable FK constraints
            await DisableConstraintsAsync(context, ct);

            // Step 3 – core strategy-specific logic (abstract)
            (totalRows, errors) = await ExecuteCoreAsync(context, ct);

            // Step 4 – rebuild indexes
            await RebuildIndexesAsync(context, ct);

            // Step 5 – re-enable constraints
            await EnableConstraintsAsync(context, ct);

            // Step 6 – optional audit
            if (context.EnableAuditLog)
                await AuditAsync(context, totalRows, sw.Elapsed, ct);

            sw.Stop();
            _logger.LogInformation(
                "[Migration] Completed in {Elapsed}. Rows migrated: {Rows}. Errors: {Errors}",
                sw.Elapsed, totalRows, errors.Count);

            return errors.Count == 0
                ? MigrationResult.Succeeded(totalRows, sw.Elapsed)
                : MigrationResult.Failed(errors, totalRows, sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("[Migration] Cancelled after {Elapsed}.", sw.Elapsed);
            await SafeRollbackAsync(context);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Migration] Unhandled exception after {Elapsed}. Initiating rollback.", sw.Elapsed);
            await SafeRollbackAsync(context);
            return MigrationResult.Failed(
                [new BatchError(-1, totalRows, ex)], totalRows, sw.Elapsed);
        }
    }

    // ── Template steps (overridable, with sensible defaults) ─────────────────

    /// <inheritdoc/>
    public virtual Task<bool> ValidateAsync(IMigrationContext context, CancellationToken ct = default)
    {
        // Default: always pass. Concrete strategies or integration tests override this.
        return Task.FromResult(true);
    }

    /// <inheritdoc/>
    public virtual Task RollbackAsync(IMigrationContext context, CancellationToken ct = default)
    {
        _logger.LogWarning("[Migration] Rollback requested for [{Schema}].[{Table}]",
            context.Schema, context.TableName);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Drops FK constraints pointing at the PK column being migrated.
    /// Tracked in <see cref="_droppedConstraints"/> so they can be re-added.
    /// </summary>
    protected virtual Task DisableConstraintsAsync(IMigrationContext context, CancellationToken ct)
    {
        foreach (var fk in context.DependentForeignKeys)
            _droppedConstraints.Add(fk.ConstraintName);

        _logger.LogDebug("[Migration] Disabling {Count} FK constraint(s).", _droppedConstraints.Count);
        return Task.CompletedTask; // SQL emitted by concrete strategy / SQL builder
    }

    /// <summary>
    /// Re-adds any FK constraints that were dropped in <see cref="DisableConstraintsAsync"/>.
    /// </summary>
    protected virtual Task EnableConstraintsAsync(IMigrationContext context, CancellationToken ct)
    {
        _logger.LogDebug("[Migration] Re-enabling {Count} FK constraint(s).", _droppedConstraints.Count);
        _droppedConstraints.Clear();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Signals the database to rebuild indexes on the migrated column.
    /// Default: no-op. Override if your SQL builder emits REINDEX/ALTER INDEX.
    /// </summary>
    protected virtual Task RebuildIndexesAsync(IMigrationContext context, CancellationToken ct)
    {
        _logger.LogDebug("[Migration] RebuildIndexes step (no-op in base).");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Writes a migration audit record. Override to persist to a custom table.
    /// </summary>
    protected virtual Task AuditAsync(
        IMigrationContext context, long rowsMigrated, TimeSpan elapsed, CancellationToken ct)
    {
        _logger.LogInformation(
            "[MigrationAudit] Table={Table} Rows={Rows} Elapsed={Elapsed}",
            context.TableName, rowsMigrated, elapsed);
        return Task.CompletedTask;
    }

    // ── Abstract core ────────────────────────────────────────────────────────

    /// <summary>
    /// The strategy-specific implementation.
    /// Must return (<c>rowsMigrated</c>, <c>errors</c>).
    /// </summary>
    protected abstract Task<(long RowsMigrated, List<BatchError> Errors)> ExecuteCoreAsync(
        IMigrationContext context, CancellationToken ct);

    // ── Helpers ──────────────────────────────────────────────────────────────

    private async Task SafeRollbackAsync(IMigrationContext context)
    {
        try
        {
            await RollbackAsync(context);
        }
        catch (Exception rbEx)
        {
            _logger.LogCritical(rbEx, "[Migration] ROLLBACK FAILED for [{Table}]. Manual intervention required.",
                context.TableName);
        }
    }
}
