using TestMigration.KeyMigration.Abstractions;

namespace TestMigration.KeyMigration.Converters;

/// <summary>
/// Converts <see cref="Guid"/> primary keys to <see cref="int"/> values.
///
/// <b>Warning:</b> This is a lossy, hash-based conversion. The default
/// implementation uses <c>Math.Abs(guid.GetHashCode())</c>, which is
/// suitable only for short-lived lookups or reference-table migrations,
/// not for high-cardinality production PKs. Provide a custom delegate
/// via the constructor for guaranteed uniqueness.
/// </summary>
public sealed class GuidToIntConverter : IKeyConverter<Guid, int>
{
    private readonly Func<Guid, int> _factory;

    /// <summary>
    /// Initialises with the default hash-based conversion.
    /// </summary>
    public GuidToIntConverter()
    {
        _factory = guid => Math.Abs(guid.GetHashCode());
    }

    /// <summary>
    /// Initialises with a custom conversion delegate.
    /// </summary>
    public GuidToIntConverter(Func<Guid, int> factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <inheritdoc/>
    public int Convert(Guid source) => _factory(source);

    /// <inheritdoc/>
    public bool CanConvert(Guid source) => source != Guid.Empty;
}
