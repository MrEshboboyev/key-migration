using Infrastructure.KeyMigration.Converters;
using Microsoft.Extensions.DependencyInjection;
using TestMigration.KeyMigration.Abstractions;
using TestMigration.KeyMigration.Converters;
using TestMigration.KeyMigration.EfCore;

namespace TestMigration.KeyMigration;

/// <summary>
/// Options bag for configuring the Key Migration framework.
/// </summary>
public sealed class KeyMigrationOptions
{
    /// <summary>Default batch size for shadow column backfills. Default: 1 000.</summary>
    public int DefaultBatchSize { get; set; } = 1_000;

    /// <summary>Whether to write audit log entries for each DDL command. Default: true.</summary>
    public bool EnableAuditLog { get; set; } = true;
}

/// <summary>
/// <see cref="IServiceCollection"/> extension that wires all KeyMigration
/// services into the DI container.
///
/// Usage in <c>Infrastructure/ConfigureServices.cs</c>:
/// <code>
/// services.AddKeyMigration(options =>
/// {
///     options.DefaultBatchSize = 2_000;
///     options.EnableAuditLog  = true;
/// });
/// </code>
/// </summary>
public static class KeyMigrationServiceExtensions
{
    public static IServiceCollection AddKeyMigration(
        this IServiceCollection services,
        Action<KeyMigrationOptions>? configure = null)
    {
        var options = new KeyMigrationOptions();
        configure?.Invoke(options);

        // Register options as a singleton so strategies can read default batch size
        services.AddSingleton(options);

        // ── Built-in converters ───────────────────────────────────────────────
        services.AddScoped<IKeyConverter<int, Guid>, IntToGuidConverter>();
        services.AddScoped<IKeyConverter<Guid, int>>(_ => new GuidToIntConverter());

        // GenericTypeConverter is registered per-call by the consumer since it
        // requires a custom delegate; no default singleton is meaningful here.

        // ── Strategies ────────────────────────────────────────────────────────
        // Both strategies are registered as open-generic scoped services.
        // Consumers resolve: IServiceProvider.GetRequiredService<ShadowColumnMigrationStrategy<int, Guid>>()
        services.AddScoped(typeof(ShadowColumnMigrationStrategy<,>));
        services.AddScoped(typeof(InPlaceMigrationStrategy<,>));

        // ── EF Core audit interceptor ─────────────────────────────────────────
        if (options.EnableAuditLog)
            services.AddScoped<MigrationAuditInterceptor>();

        return services;
    }

    // ── Convenience typed factory ─────────────────────────────────────────────

    /// <summary>
    /// Resolves a <see cref="ShadowColumnMigrationStrategy{TSource,TTarget}"/> from the
    /// DI container with a <see cref="GenericTypeConverter{TSource,TTarget}"/> built
    /// from the supplied inline delegate. Ideal for one-off custom conversions.
    /// </summary>
    public static ShadowColumnMigrationStrategy<TSource, TTarget> GetShadowMigrationStrategy<TSource, TTarget>(
        this IServiceProvider provider,
        Func<TSource, TTarget> converter,
        Func<TSource, bool>? canConvert = null)
    {
        // Build a custom converter and construct the strategy manually (avoids extra DI registration)
        var conv = new GenericTypeConverter<TSource, TTarget>(converter, canConvert);
        var db = provider.GetRequiredService<Microsoft.EntityFrameworkCore.DbContext>();
        var logger = provider.GetRequiredService<
            Microsoft.Extensions.Logging.ILogger<ShadowColumnMigrationStrategy<TSource, TTarget>>>();
        return new ShadowColumnMigrationStrategy<TSource, TTarget>(db, conv, logger);
    }
}
