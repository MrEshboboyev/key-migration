using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore;

namespace TestMigration.KeyMigration.EfCore;

/// <summary>
/// <see cref="ModelBuilder"/> extension methods that register the shadow column
/// in the EF Core model, so <c>dotnet ef migrations add</c> discovers the change.
/// 
/// Usage in <see cref="DbContext.OnModelCreating"/>:
/// <code>
/// builder.Entity&lt;User&gt;()
///        .UseShadowKeyMigration&lt;User, int, Guid&gt;(
///            pkColumnName:  "id",
///            shadowColumn:  "id_new");
/// </code>
/// </summary>
public static class MigrationStrategyDbContextExtensions
{
    /// <summary>
    /// Adds the shadow column annotation to the EF model so the migration scaffold
    /// emits an <c>ADD COLUMN</c> when a new EF migration snapshot is created.
    /// </summary>
    /// <typeparam name="TEntity">The entity type whose PK is being migrated.</typeparam>
    /// <typeparam name="TSource">Source (old) key CLR type.</typeparam>
    /// <typeparam name="TTarget">Target (new) key CLR type.</typeparam>
    /// <param name="builder">The EF <see cref="ModelBuilder"/>.</param>
    /// <param name="pkColumnName">The existing PK column name (will be renamed after migration).</param>
    /// <param name="shadowColumn">Name of the shadow column to add. Defaults to "{pkColumnName}_new".</param>
    public static EntityTypeBuilder<TEntity> UseShadowKeyMigration<TEntity, TSource, TTarget>(
        this EntityTypeBuilder<TEntity> builder,
        string pkColumnName = "id",
        string? shadowColumn = null)
        where TEntity : class
    {
        var shadow = shadowColumn ?? $"{pkColumnName}_new";

        // Register the shadow as a "shadow property" in EF — it is mapped to the DB
        // column but does NOT appear on the CLR entity type. EF will track it in the
        // snapshot so Add-Migration picks up the ADD COLUMN change.
        builder.Property<TTarget>(shadow)
               .HasColumnName(shadow)
               .IsRequired(false);

        // Annotate with the migration intent so TypeMigrationOperationGenerator can detect it
        builder.HasAnnotation("KeyMigration:ShadowColumn", shadow);
        builder.HasAnnotation("KeyMigration:SourceType", typeof(TSource).AssemblyQualifiedName);
        builder.HasAnnotation("KeyMigration:TargetType", typeof(TTarget).AssemblyQualifiedName);

        return builder;
    }

    /// <summary>
    /// Removes the shadow column annotation once migration is complete and the column
    /// has been promoted. Call this AFTER the production migration finishes.
    /// </summary>
    public static EntityTypeBuilder<TEntity> RemoveShadowKeyMigration<TEntity>(
        this EntityTypeBuilder<TEntity> builder,
        string shadowColumn)
        where TEntity : class
    {
        // Removing the property from the model causes EF to emit DROP COLUMN in the next migration
        // after the shadow column has been promoted to the real PK.
        builder.Ignore(shadowColumn);
        return builder;
    }
}
