using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using TestMigration.KeyMigration.Postgres;

namespace TestMigration.KeyMigration.EfCore;

/// <summary>
/// Intercepts the standard EF Core migrations SQL generation pipeline and,
/// when it encounters a <see cref="TypeMigrationOperation"/>, emits the correct
/// PostgreSQL DDL sequence via <see cref="PostgresMigrationSqlBuilder"/>.
///
/// Uses the stable <see cref="MigrationsSqlGenerator"/> public API (not the
/// internal Npgsql subclass) to stay compatible across EF Core 9 and future versions.
///
/// Registration in <c>Infrastructure/ConfigureServices.cs</c>:
/// <code>
/// services.AddScoped&lt;IMigrationsSqlGenerator, TypeMigrationOperationGenerator&gt;();
/// </code>
/// </summary>
public sealed class TypeMigrationOperationGenerator : MigrationsSqlGenerator
{
    private readonly ILogger<TypeMigrationOperationGenerator> _logger;

    public TypeMigrationOperationGenerator(
        MigrationsSqlGeneratorDependencies dependencies,
        ILogger<TypeMigrationOperationGenerator> logger)
        : base(dependencies)
    {
        _logger = logger;
    }

    // ── Override the core generation entry point ──────────────────────────────

    public override IReadOnlyList<MigrationCommand> Generate(
        IReadOnlyList<MigrationOperation> operations,
        Microsoft.EntityFrameworkCore.Metadata.IModel? model = null,
        MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        var commands = new List<MigrationCommand>();

        foreach (var op in operations)
        {
            if (op is TypeMigrationOperation typeMigOp)
            {
                _logger.LogInformation(
                    "[EF Migration] Generating DDL for TypeMigrationOperation on [{Schema}].[{Table}].",
                    typeMigOp.Context.Schema, typeMigOp.Context.TableName);

                commands.AddRange(GenerateTypeMigrationCommands(typeMigOp));
            }
            else
            {
                // Forward all standard EF operations to the base generator
                commands.AddRange(base.Generate([op], model, options));
            }
        }

        return commands.AsReadOnly();
    }

    // ── Private DDL emission ──────────────────────────────────────────────────

    private IEnumerable<MigrationCommand> GenerateTypeMigrationCommands(TypeMigrationOperation op)
    {
        var ctx = op.Context;
        var pgTargetType = MapClrTypeToPostgres(ctx.TargetType);
        var shadowCol = ctx.ShadowColumnName;
        var pkCol = ctx.PrimaryKeyColumn;
        var retiredCol = $"{pkCol}_old";
        var pkConstraint = $"pk_{ctx.TableName}";

        // Phase 1 – Add shadow column
        yield return ToCommand(
            PostgresMigrationSqlBuilder.AddShadowColumn(ctx.Schema, ctx.TableName, shadowCol, pgTargetType));

        // Phase 2 – Backfill note (actual data migration runs at runtime via ShadowColumnMigrationStrategy)
        yield return ToCommand(
            "-- KeyMigration: data backfill into shadow column is handled at runtime by ShadowColumnMigrationStrategy.");

        // Phase 3 – NOT NULL
        var defaultExpr = pgTargetType == "uuid" ? "gen_random_uuid()" : "0";
        yield return ToCommand(
            PostgresMigrationSqlBuilder.MakeShadowColumnNotNull(ctx.Schema, ctx.TableName, shadowCol, defaultExpr));

        // Phase 4 – Drop FK constraints on child tables
        foreach (var fk in ctx.DependentForeignKeys)
        {
            yield return ToCommand(
                PostgresMigrationSqlBuilder.DropForeignKey(fk.ChildSchema, fk.ChildTable, fk.ConstraintName));
        }

        // Phase 5 – PK swap
        yield return ToCommand(
            PostgresMigrationSqlBuilder.DropPrimaryKey(ctx.Schema, ctx.TableName, pkConstraint));
        yield return ToCommand(
            PostgresMigrationSqlBuilder.RenameColumn(ctx.Schema, ctx.TableName, pkCol, retiredCol));
        yield return ToCommand(
            PostgresMigrationSqlBuilder.RenameColumn(ctx.Schema, ctx.TableName, shadowCol, pkCol));
        yield return ToCommand(
            PostgresMigrationSqlBuilder.AddPrimaryKey(ctx.Schema, ctx.TableName, pkCol, pkConstraint));

        // Phase 6 – Drop retired column
        yield return ToCommand(
            PostgresMigrationSqlBuilder.DropColumn(ctx.Schema, ctx.TableName, retiredCol));

        // Phase 7 – Re-add FK constraints
        foreach (var fk in ctx.DependentForeignKeys)
        {
            yield return ToCommand(
                PostgresMigrationSqlBuilder.AddForeignKey(
                    fk.ChildSchema, fk.ChildTable, fk.ForeignKeyColumn, fk.ConstraintName,
                    ctx.Schema, ctx.TableName, pkCol));
        }

        // Phase 8 – REINDEX
        yield return ToCommand(
            PostgresMigrationSqlBuilder.ReindexTable(ctx.Schema, ctx.TableName));
    }

    private MigrationCommand ToCommand(string sql)
    {
        var builder = Dependencies.CommandBuilderFactory.Create();
        builder.Append(sql);
        return new MigrationCommand(builder.Build(), null, Dependencies.Logger);
    }

    private static string MapClrTypeToPostgres(Type t)
    {
        if (t == typeof(Guid)) return "uuid";
        if (t == typeof(int)) return "integer";
        if (t == typeof(long)) return "bigint";
        if (t == typeof(string)) return "text";
        throw new NotSupportedException($"No default PostgreSQL mapping for CLR type '{t.Name}'.");
    }
}
