namespace TestMigration.KeyMigration.Abstractions;

/// <summary>
/// Rich result value returned after a migration run.
/// Zero-allocation on the happy path (no heap ArrayList for errors).
/// </summary>
public sealed class MigrationResult
{
    private MigrationResult() { }

    // ── Factory helpers ──────────────────────────────────────────────────────

    public static MigrationResult Succeeded(long rowsMigrated, TimeSpan elapsed) =>
        new()
        {
            Success = true,
            RowsMigrated = rowsMigrated,
            Elapsed = elapsed,
            Errors = Array.Empty<BatchError>()
        };

    public static MigrationResult Failed(IReadOnlyList<BatchError> errors, long rowsMigrated, TimeSpan elapsed) =>
        new()
        {
            Success = false,
            RowsMigrated = rowsMigrated,
            Elapsed = elapsed,
            Errors = errors
        };

    // ── Properties ───────────────────────────────────────────────────────────

    /// <summary>True when ALL batches completed without terminal errors.</summary>
    public bool Success { get; private init; }

    /// <summary>Total rows successfully migrated.</summary>
    public long RowsMigrated { get; private init; }

    /// <summary>Wall-clock duration of the entire migration run.</summary>
    public TimeSpan Elapsed { get; private init; }

    /// <summary>Per-batch errors, if any. Empty on success.</summary>
    public IReadOnlyList<BatchError> Errors { get; private init; } = Array.Empty<BatchError>();

    public override string ToString() =>
        $"[MigrationResult] Success={Success} Rows={RowsMigrated} Elapsed={Elapsed:g} Errors={Errors.Count}";
}

/// <summary>Represents a failure that occurred processing a specific batch.</summary>
/// <param name="BatchIndex">Zero-based index of the failed batch.</param>
/// <param name="OffsetRow">Row offset at which the batch started.</param>
/// <param name="Exception">The exception that caused the failure.</param>
public sealed record BatchError(int BatchIndex, long OffsetRow, Exception Exception);
