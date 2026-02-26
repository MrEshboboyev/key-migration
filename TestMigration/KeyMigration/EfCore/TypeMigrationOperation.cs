using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using TestMigration.KeyMigration.Abstractions;

namespace TestMigration.KeyMigration.EfCore;

/// <summary>
/// A custom EF Core <see cref="MigrationOperation"/> that carries an entire
/// <see cref="IMigrationContext"/> through the EF migration pipeline.
///
/// Add this operation in a custom Migration class:
/// <code>
/// protected override void Up(MigrationBuilder migrationBuilder)
/// {
///     migrationBuilder.AddOperation(new TypeMigrationOperation
///     {
///         Context = new MigrationContextBuilder()
///             .ForTable("public", "users")
///             .WithPrimaryKey("id")
///             .FromType&lt;int&gt;()
///             .ToType&lt;Guid&gt;()
///             .Build()
///     });
/// }
/// </code>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Usage", "EF1001:Internal EF Core API usage.", Justification = "Intentional custom operation.")]
public sealed class TypeMigrationOperation : MigrationOperation
{
    /// <summary>
    /// The migration context describing the target table, key types, batch size, etc.
    /// </summary>
    public required IMigrationContext Context { get; init; }

    /// <summary>
    /// Whether the operation runs within the standard EF migration transaction.
    /// Set to <c>false</c> if the outer strategy manages its own batch transactions
    /// (recommended for large tables).
    /// </summary>
    public new bool IsDestructiveChange { get; init; } = true;
}
