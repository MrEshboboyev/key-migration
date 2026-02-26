namespace TestMigration.KeyMigration.Abstractions;

/// <summary>
/// Encapsulates the conversion logic from one key type to another.
/// Decoupled from the migration strategy so implementations can be
/// swapped / injected without touching the migration algorithm.
/// </summary>
/// <typeparam name="TSource">The source (old) key type, e.g. <see cref="int"/>.</typeparam>
/// <typeparam name="TTarget">The target (new) key type, e.g. <see cref="Guid"/>.</typeparam>
public interface IKeyConverter<TSource, TTarget>
{
    /// <summary>
    /// Converts a single source key value to the target key type.
    /// </summary>
    /// <param name="source">The source key value.</param>
    /// <returns>The converted target key value.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the conversion is not possible (e.g. hash collision on Guid→int).
    /// </exception>
    TTarget Convert(TSource source);

    /// <summary>
    /// Optionally validates that a source value can be converted before
    /// it is submitted to the database. Return <c>false</c> to skip the row.
    /// Default implementation always returns <c>true</c>.
    /// </summary>
    virtual bool CanConvert(TSource source) => true;
}
