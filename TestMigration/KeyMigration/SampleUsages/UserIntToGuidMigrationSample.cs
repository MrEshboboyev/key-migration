using Infrastructure.KeyMigration.Abstractions;
using Infrastructure.KeyMigration.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TestMigration.KeyMigration.Abstractions;
using TestMigration.KeyMigration.Converters;

namespace TestMigration.KeyMigration.SampleUsages;

/// <summary>
/// Concrete sample: migrating the <c>users.id</c> column from <c>integer</c> → <c>uuid</c>
/// using the zero-downtime Shadow Column strategy.
///
/// ─────────────────────────────────────────────────────────────────────────
///  How to trigger this migration:
///
///  Option A – Background service / one-shot console command:
///    var migrationService = app.Services.GetRequiredService&lt;UserIntToGuidMigrationSample&gt;();
///    var result = await migrationService.RunAsync(cancellationToken);
///
///  Option B – EF Core custom migration:
///    In the Up() method of a new Migration class create a TypeMigrationOperation
///    and add it to the MigrationBuilder.
/// ─────────────────────────────────────────────────────────────────────────
/// </summary>
public sealed class UserIntToGuidMigrationSample
{
    private readonly IServiceProvider _services;
    private readonly ILogger<UserIntToGuidMigrationSample> _logger;

    // Wired through DI
    public UserIntToGuidMigrationSample(
        IServiceProvider services,
        ILogger<UserIntToGuidMigrationSample> logger)
    {
        _services = services;
        _logger = logger;
    }

    public async Task<MigrationResult> RunAsync(CancellationToken ct = default)
    {
        // ── Step 1: Build the migration context ───────────────────────────────
        var context = new MigrationContextBuilder()
            .ForTable(schema: "user", table: "users")   // matches SchemaNames.User / UserTableNames.Users
            .WithPrimaryKey("id")
            .FromType<int>()
            .ToType<Guid>()
            .BatchSize(1_000)
            .WithAuditLog(enable: true)
            // If Users were referenced by other tables, add them here:
            // .WithForeignKey("public", "orders", "user_id", "fk_orders_users")
            .Build();

        _logger.LogInformation("[UserMigration] Context built for [{Schema}].[{Table}].",
            context.Schema, context.TableName);

        // ── Step 2: Choose a converter ────────────────────────────────────────
        // Option A: Deterministic (safe for idempotent re-runs)
        var converter = new GenericTypeConverter<int, Guid>(
            convert:    id => IntToGuidConverter.CreateDeterministicGuid("users-pk-migration", id),
            canConvert: id => id > 0);

        // Option B: Purely random (simpler, one-way)
        // var converter = new IntToGuidConverter();

        // ── Step 3: Resolve the strategy via DI factory helper ────────────────
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DbContext>();
        var strategyLogger = scope.ServiceProvider.GetRequiredService<
            ILogger<ShadowColumnMigrationStrategy<int, Guid>>>();

        var strategy = new ShadowColumnMigrationStrategy<int, Guid>(db, converter, strategyLogger);

        // ── Step 4: Pre-flight validate ───────────────────────────────────────
        var valid = await strategy.ValidateAsync(context, ct);
        if (!valid)
        {
            _logger.LogError("[UserMigration] Pre-flight validation failed. Aborting.");
            return MigrationResult.Failed(
                [new BatchError(0, 0, new InvalidOperationException("Pre-flight failed"))],
                0, TimeSpan.Zero);
        }

        // ── Step 5: Run the migration ─────────────────────────────────────────
        _logger.LogInformation("[UserMigration] Starting shadow column migration...");
        var result = await strategy.MigrateAsync(context, ct);

        // ── Step 6: Log the outcome ───────────────────────────────────────────
        if (result.Success)
            _logger.LogInformation("[UserMigration] Success. {Rows} rows migrated in {Elapsed:g}.",
                result.RowsMigrated, result.Elapsed);
        else
            _logger.LogError("[UserMigration] Completed with {ErrorCount} error(s). Rows migrated: {Rows}.",
                result.Errors.Count, result.RowsMigrated);

        return result;
    }
}
