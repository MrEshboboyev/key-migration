using TestMigration.KeyMigration.Abstractions;

namespace TestMigration.KeyMigration.Converters;

/// <summary>
/// A general-purpose, lambda-driven <see cref="IKeyConverter{TSource,TTarget}"/>
/// that accepts any transformation function at construction time.
///
/// This is the "swiss-army knife" converter — compose any mapping inline via
/// a lambda without creating a dedicated converter class:
///
/// <code>
/// var converter = new GenericTypeConverter&lt;int, Guid&gt;(
///     id =&gt; IntToGuidConverter.CreateDeterministicGuid("orders", id),
///     id =&gt; id &gt; 0);
/// </code>
/// </summary>
/// <typeparam name="TSource">Source key CLR type.</typeparam>
/// <typeparam name="TTarget">Target key CLR type.</typeparam>
public sealed class GenericTypeConverter<TSource, TTarget> : IKeyConverter<TSource, TTarget>
{
    private readonly Func<TSource, TTarget> _convert;
    private readonly Func<TSource, bool>? _canConvert;

    /// <summary>
    /// Creates a converter from a pure transformation function.
    /// </summary>
    /// <param name="convert">The conversion delegate. Must not be null.</param>
    /// <param name="canConvert">
    /// Optional guard predicate evaluated before conversion.
    /// Return <c>false</c> to skip a row (the strategy records it as skipped, not failed).
    /// Defaults to always-true.
    /// </param>
    public GenericTypeConverter(
        Func<TSource, TTarget> convert,
        Func<TSource, bool>? canConvert = null)
    {
        _convert = convert ?? throw new ArgumentNullException(nameof(convert));
        _canConvert = canConvert;
    }

    /// <inheritdoc/>
    public TTarget Convert(TSource source) => _convert(source);

    /// <inheritdoc/>
    public bool CanConvert(TSource source) =>
        _canConvert is null || _canConvert(source);

    // ── Factory helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// Convenience factory for the common int → Guid pattern with a deterministic
    /// namespace-scoped mapping.
    /// </summary>
    public static GenericTypeConverter<int, Guid> DeterministicIntToGuid(string migrationNamespace) =>
        new(id => IntToGuidConverter.CreateDeterministicGuid(migrationNamespace, id), id => id > 0);

    /// <summary>
    /// Convenience factory for identity mapping (same type, pass-through).
    /// Useful for no-op testing or chaining.
    /// </summary>
    public static GenericTypeConverter<T, T> Identity<T>() =>
        new(x => x);
}
