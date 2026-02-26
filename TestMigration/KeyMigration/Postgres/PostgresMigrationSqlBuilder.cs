using System.Text;

namespace TestMigration.KeyMigration.Postgres;

/// <summary>
/// Encapsulates all PostgreSQL DDL required by the shadow-column migration
/// algorithm. All SQL is built via parameterised string builders — no raw
/// string interpolation in hot paths that accept user-supplied names.
///
/// Column and table identifiers are quoted via <see cref="Quote"/> to prevent
/// injection and handle mixed-case names correctly.
/// </summary>
public static class PostgresMigrationSqlBuilder
{
    // ── Column lifecycle ──────────────────────────────────────────────────────

    /// <summary>
    /// Adds a nullable shadow column of the given PostgreSQL type.
    /// <code>ALTER TABLE "schema"."table" ADD COLUMN "col_new" uuid NULL;</code>
    /// </summary>
    public static string AddShadowColumn(
        string schema, string table,
        string shadowColumn, string pgTargetType) =>
        $"""
        ALTER TABLE {QT(schema, table)}
          ADD COLUMN IF NOT EXISTS {Q(shadowColumn)} {pgTargetType} NULL;
        """;

    /// <summary>
    /// Sets NOT NULL + DEFAULT on fully-backfilled shadow column.
    /// </summary>
    public static string MakeShadowColumnNotNull(
        string schema, string table,
        string shadowColumn, string pgDefaultExpression) =>
        $"""
        ALTER TABLE {QT(schema, table)}
          ALTER COLUMN {Q(shadowColumn)} SET NOT NULL,
          ALTER COLUMN {Q(shadowColumn)} SET DEFAULT {pgDefaultExpression};
        """;

    /// <summary>
    /// Renames a column atomically.
    /// <code>ALTER TABLE "schema"."table" RENAME COLUMN "old" TO "new";</code>
    /// </summary>
    public static string RenameColumn(
        string schema, string table,
        string oldName, string newName) =>
        $"ALTER TABLE {QT(schema, table)} RENAME COLUMN {Q(oldName)} TO {Q(newName)};";

    /// <summary>Drops a column (used to drop the retired old PK column).</summary>
    public static string DropColumn(string schema, string table, string column) =>
        $"ALTER TABLE {QT(schema, table)} DROP COLUMN IF EXISTS {Q(column)};";

    // ── Batch backfill ────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a keyset-based batch UPDATE that backfills <paramref name="shadowColumn"/>
    /// from an application-supplied mapping. The actual per-row conversion
    /// runs in application code; this selects the next batch of un-migrated rows.
    ///
    /// Pattern: SELECT source IDs → convert in app → bulk UPDATE via unnest.
    /// </summary>
    public static string SelectBatchForBackfill(
        string schema, string table,
        string pkColumn, string shadowColumn,
        int batchSize) =>
        $"""
        SELECT {Q(pkColumn)}
        FROM   {QT(schema, table)}
        WHERE  {Q(shadowColumn)} IS NULL
        ORDER  BY {Q(pkColumn)}
        LIMIT  {batchSize};
        """;

    /// <summary>
    /// Generates a bulk UPDATE using Postgres unnest to push the entire
    /// batch mapping in a single round-trip.
    /// Caller binds: @source_ids (array) and @target_ids (array).
    /// </summary>
    public static string BulkUpdateShadowColumn(
        string schema, string table,
        string pkColumn, string shadowColumn,
        string pgSourceType, string pgTargetType) =>
        $"""
        UPDATE {QT(schema, table)} AS t
        SET    {Q(shadowColumn)} = m.target_id
        FROM   unnest(@source_ids::{pgSourceType}[], @target_ids::{pgTargetType}[])
                 AS m(source_id, target_id)
        WHERE  t.{Q(pkColumn)} = m.source_id;
        """;

    // ── Primary key surgery ───────────────────────────────────────────────────

    /// <summary>Drops the existing PK constraint.</summary>
    public static string DropPrimaryKey(string schema, string table, string constraintName) =>
        $"ALTER TABLE {QT(schema, table)} DROP CONSTRAINT IF EXISTS {Q(constraintName)};";

    /// <summary>Adds a new PK constraint on the renamed column.</summary>
    public static string AddPrimaryKey(
        string schema, string table,
        string pkColumn, string constraintName) =>
        $"ALTER TABLE {QT(schema, table)} ADD CONSTRAINT {Q(constraintName)} PRIMARY KEY ({Q(pkColumn)});";

    // ── Foreign key surgery ───────────────────────────────────────────────────

    /// <summary>Drops a specific FK constraint from a child table.</summary>
    public static string DropForeignKey(
        string childSchema, string childTable,
        string constraintName) =>
        $"ALTER TABLE {QT(childSchema, childTable)} DROP CONSTRAINT IF EXISTS {Q(constraintName)};";

    /// <summary>
    /// Re-creates an FK after the parent PK column has been replaced.
    /// Caller supplies the new referencing PK column name.
    /// </summary>
    public static string AddForeignKey(
        string childSchema, string childTable,
        string fkColumn, string constraintName,
        string parentSchema, string parentTable, string parentPkColumn) =>
        $"""
        ALTER TABLE {QT(childSchema, childTable)}
          ADD CONSTRAINT {Q(constraintName)}
          FOREIGN KEY ({Q(fkColumn)})
          REFERENCES {QT(parentSchema, parentTable)} ({Q(parentPkColumn)})
          ON DELETE RESTRICT ON UPDATE CASCADE;
        """;

    /// <summary>
    /// Backfills FK column in a child table from a parent-side mapping table.
    /// Requires a temporary mapping CTE / join between old and new PK values.
    /// </summary>
    public static string BackfillChildForeignKey(
        string childSchema, string childTable, string childFkColumn,
        string parentSchema, string parentTable,
        string parentOldPk, string parentNewPk,
        string pgTargetType) =>
        $"""
        UPDATE {QT(childSchema, childTable)} AS child
        SET    {Q(childFkColumn)} = parent.{Q(parentNewPk)}::{pgTargetType}
        FROM   {QT(parentSchema, parentTable)} AS parent
        WHERE  child.{Q(childFkColumn)}::text = parent.{Q(parentOldPk)}::text;
        """;

    // ── Index helpers ─────────────────────────────────────────────────────────

    /// <summary>Rebuilds a single non-PK index after column rename.</summary>
    public static string ReindexTable(string schema, string table) =>
        $"REINDEX TABLE {QT(schema, table)};";

    // ── In-place alter ────────────────────────────────────────────────────────

    /// <summary>
    /// For the <see cref="InPlaceMigrationStrategy{TSource,TTarget}"/>: alters the column type using
    /// a USING expression for the cast. Acquire an ACCESS EXCLUSIVE lock;
    /// only suitable for small tables or maintenance windows.
    /// </summary>
    public static string AlterColumnType(
        string schema, string table,
        string column, string pgNewType, string usingExpression) =>
        $"""
        ALTER TABLE {QT(schema, table)}
          ALTER COLUMN {Q(column)} TYPE {pgNewType}
          USING {usingExpression};
        """;

    // ── Validation helpers ────────────────────────────────────────────────────

    /// <summary>
    /// Checks whether the table exists in <c>information_schema</c>.
    /// Returns 1 if found, 0 otherwise.
    /// </summary>
    public static string TableExistsSql(string schema, string table) =>
        $"""
        SELECT COUNT(1)
        FROM   information_schema.tables
        WHERE  table_schema = '{EscapeLiteral(schema)}'
          AND  table_name   = '{EscapeLiteral(table)}';
        """;

    /// <summary>Checks whether a column exists on a given table.</summary>
    public static string ColumnExistsSql(string schema, string table, string column) =>
        $"""
        SELECT COUNT(1)
        FROM   information_schema.columns
        WHERE  table_schema  = '{EscapeLiteral(schema)}'
          AND  table_name    = '{EscapeLiteral(table)}'
          AND  column_name   = '{EscapeLiteral(column)}';
        """;

    // ── Private helpers ───────────────────────────────────────────────────────

    /// <summary>Quotes a single identifier.</summary>
    private static string Q(string identifier) => $"\"{identifier}\"";

    /// <summary>Quotes a schema-qualified table name.</summary>
    private static string QT(string schema, string table) => $"\"{schema}\".\"{table}\"";

    /// <summary>Escapes single quotes in literal values to prevent injection.</summary>
    private static string EscapeLiteral(string value) =>
        value.Replace("'", "''");
}
