namespace TestMigration.KeyMigration.Abstractions;

/// <summary>
/// Carries all runtime metadata required by any migration strategy.
/// Acts as the immutable "configuration bag" flowing through each step
/// of the Template Method workflow.
/// </summary>
public interface IMigrationContext
{
    /// <summary>Database schema (e.g. "public" for Postgres, "dbo" for SQL Server).</summary>
    string Schema { get; }

    /// <summary>Target table name (unquoted, provider-agnostic).</summary>
    string TableName { get; }

    /// <summary>Current PK column name that is being migrated.</summary>
    string PrimaryKeyColumn { get; }

    /// <summary>CLR type of the source (old) key, e.g. typeof(int).</summary>
    Type SourceType { get; }

    /// <summary>CLR type of the target (new) key, e.g. typeof(Guid).</summary>
    Type TargetType { get; }

    /// <summary>
    /// Tables that hold a FK referencing <see cref="PrimaryKeyColumn"/>.
    /// Each entry is (ChildSchema, ChildTable, FkColumnName).
    /// </summary>
    IReadOnlyList<ForeignKeyDescriptor> DependentForeignKeys { get; }

    /// <summary>Number of rows processed per batch UPDATE. Default: 1 000.</summary>
    int BatchSize { get; }

    /// <summary>
    /// Name of the temporary shadow column added during migration.
    /// Defaults to "{PrimaryKeyColumn}_new".
    /// </summary>
    string ShadowColumnName { get; }

    /// <summary>Identifies the DB provider ("postgresql", "sqlserver").</summary>
    string ProviderName { get; }

    /// <summary>
    /// Whether to write every DDL statement to the audit log table.
    /// </summary>
    bool EnableAuditLog { get; }
}

/// <summary>
/// Describes a FK relationship that must be maintained during key type evolution.
/// </summary>
/// <param name="ChildSchema">Schema of the child table.</param>
/// <param name="ChildTable">Name of the child table.</param>
/// <param name="ForeignKeyColumn">Column in the child table that references the PK.</param>
/// <param name="ConstraintName">Existing FK constraint name (for DROP / re-add).</param>
public sealed record ForeignKeyDescriptor(
    string ChildSchema,
    string ChildTable,
    string ForeignKeyColumn,
    string ConstraintName);
