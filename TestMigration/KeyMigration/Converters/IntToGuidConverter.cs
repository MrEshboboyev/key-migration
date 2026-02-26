using TestMigration.KeyMigration.Abstractions;

namespace TestMigration.KeyMigration.Converters;

/// <summary>
/// Converts <see cref="int"/> primary keys to <see cref="Guid"/> values.
/// 
/// Default mapping: <see cref="Guid.NewGuid"/> (random, non-deterministic).
/// Override via <see cref="SetSeedFactory"/> for deterministic / idempotent re-runs.
/// 
/// Deterministic example (useful for replayable migrations):
/// <code>
///   converter.SetSeedFactory(id => GuidHelpers.CreateDeterministicGuid("users", id));
/// </code>
/// </summary>
public sealed class IntToGuidConverter : IKeyConverter<int, Guid>
{
    private Func<int, Guid> _factory = _ => Guid.NewGuid();

    /// <summary>
    /// Replaces the default random factory with a deterministic seed function.
    /// </summary>
    /// <param name="factory">A function that maps an <c>int</c> to a stable <see cref="Guid"/>.</param>
    public IntToGuidConverter SetSeedFactory(Func<int, Guid> factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <inheritdoc/>
    public Guid Convert(int source) => _factory(source);

    /// <inheritdoc/>
    public bool CanConvert(int source) => source > 0;

    // ── Static helpers ───────────────────────────────────────────────────────

    /// <summary>
    /// Generates a deterministic, namespace-scoped <see cref="Guid"/> from an
    /// integer value using a SHA-1 UUID v5 derivation approach.
    /// Same input always produces the same output — safe for re-runs.
    /// </summary>
    public static Guid CreateDeterministicGuid(string migrationNamespace, int id)
    {
        // Produce a stable 16-byte hash from namespace + id
        var namespaceBytes = System.Text.Encoding.UTF8.GetBytes(migrationNamespace);
        var idBytes = BitConverter.GetBytes(id);
        var combined = new byte[namespaceBytes.Length + idBytes.Length];
        Buffer.BlockCopy(namespaceBytes, 0, combined, 0, namespaceBytes.Length);
        Buffer.BlockCopy(idBytes, 0, combined, namespaceBytes.Length, idBytes.Length);

        var hash = System.Security.Cryptography.SHA256.HashData(combined);

        // Take first 16 bytes and set version bits (v4-style for simplicity)
        var guidBytes = hash[..16];
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x40); // version 4
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80); // variant RFC 4122

        return new Guid(guidBytes);
    }
}
