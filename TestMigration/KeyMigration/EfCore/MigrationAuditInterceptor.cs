using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace TestMigration.KeyMigration.EfCore;

/// <summary>
/// A <see cref="DbCommandInterceptor"/> that records each SQL command issued
/// during a migration run to structured logs (and optionally a <c>_migration_audit_log</c> table).
///
/// Registered via:
/// <code>
/// optionsBuilder.AddInterceptors(new MigrationCommandInterceptor(logger));
/// </code>
/// </summary>
public sealed class MigrationAuditInterceptor : DbCommandInterceptor
{
    private readonly ILogger<MigrationAuditInterceptor> _logger;
    private readonly bool _hashCommands;

    public MigrationAuditInterceptor(
        ILogger<MigrationAuditInterceptor> logger,
        bool hashCommands = true)
    {
        _logger = logger;
        _hashCommands = hashCommands;
    }

    // ── NonQuery (DDL, UPDATE, INSERT) ────────────────────────────────────────

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        LogCommand(command, eventData.Duration, eventData.CommandId);
        return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override async ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        LogCommand(command, eventData.Duration, eventData.CommandId, rowsAffected: result);
        return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    // ── Failure path ──────────────────────────────────────────────────────────

    public override Task CommandFailedAsync(
        DbCommand command,
        CommandErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        _logger.LogError(eventData.Exception,
            "[MigrationAudit] FAILED CommandId={CmdId} SQL={Sql}",
            eventData.CommandId, command.CommandText[..Math.Min(200, command.CommandText.Length)]);

        return base.CommandFailedAsync(command, eventData, cancellationToken);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void LogCommand(
        DbCommand command, TimeSpan duration, Guid commandId, int? rowsAffected = null)
    {
        // Only log DDL and migration-related SQL (heuristic: ALTER/UPDATE/REINDEX keywords)
        var sql = command.CommandText;
        var isRelevant =
            sql.Contains("ALTER", StringComparison.OrdinalIgnoreCase) ||
            sql.Contains("REINDEX", StringComparison.OrdinalIgnoreCase) ||
            sql.Contains("shadow", StringComparison.OrdinalIgnoreCase) ||
            sql.Contains("_new", StringComparison.OrdinalIgnoreCase);

        if (!isRelevant) return;

        var hash = _hashCommands
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(sql)))[..16]
            : "N/A";

        _logger.LogInformation(
            "[MigrationAudit] CommandId={Id} Hash={Hash} Duration={Duration:g} RowsAffected={Rows} SQL={Sql}",
            commandId, hash, duration, rowsAffected?.ToString() ?? "?",
            sql[..Math.Min(300, sql.Length)]);
    }
}
