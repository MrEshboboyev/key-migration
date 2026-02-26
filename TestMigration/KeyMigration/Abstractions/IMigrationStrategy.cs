namespace TestMigration.KeyMigration.Abstractions;

/// <summary>
/// Core Strategy interface. Every migration algorithm (shadow column,
/// in-place alter, etc.) implements this contract.
/// </summary>
/// <typeparam name="TSource">Source (old) key CLR type.</typeparam>
/// <typeparam name="TTarget">Target (new) key CLR type.</typeparam>
public interface IMigrationStrategy<TSource, TTarget>
{
    /// <summary>
    /// Executes the full migration workflow described by <paramref name="context"/>.
    /// Implementations must be idempotent: calling this method twice on a
    /// fully-migrated table should be a safe no-op.
    /// </summary>
    /// <param name="context">The migration metadata bag.</param>
    /// <param name="ct">Cancellation token for graceful abort.</param>
    /// <returns>A rich <see cref="MigrationResult"/> describing the outcome.</returns>
    Task<MigrationResult> MigrateAsync(IMigrationContext context, CancellationToken ct = default);

    /// <summary>
    /// Performs a non-destructive pre-flight check, verifying that the
    /// target table, columns, and types match what the context describes.
    /// Does NOT modify any data or schema.
    /// </summary>
    Task<bool> ValidateAsync(IMigrationContext context, CancellationToken ct = default);

    /// <summary>
    /// Rolls back a partially-applied migration by dropping the shadow
    /// column and re-enabling any constraints that were disabled.
    /// </summary>
    Task RollbackAsync(IMigrationContext context, CancellationToken ct = default);
}
