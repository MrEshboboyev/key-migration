namespace TestMigration.KeyMigration.Abstractions;

/// <summary>
/// Provides a fluent, strongly-typed builder for constructing an <see cref="IMigrationContext"/>.
/// </summary>
public sealed class MigrationContextBuilder
{
    private string _schema = "public";
    private string _table = string.Empty;
    private string _pkColumn = "id";
    private Type _sourceType = typeof(object);
    private Type _targetType = typeof(object);
    private readonly List<ForeignKeyDescriptor> _fks = [];
    private int _batchSize = 1_000;
    private string? _shadowColumn;
    private string _provider = "postgresql";
    private bool _enableAudit = true;

    public MigrationContextBuilder ForTable(string schema, string table)
    {
        _schema = schema;
        _table = table;
        return this;
    }

    public MigrationContextBuilder WithPrimaryKey(string columnName)
    {
        _pkColumn = columnName;
        return this;
    }

    public MigrationContextBuilder FromType<TSource>()
    {
        _sourceType = typeof(TSource);
        return this;
    }

    public MigrationContextBuilder ToType<TTarget>()
    {
        _targetType = typeof(TTarget);
        return this;
    }

    public MigrationContextBuilder WithForeignKey(
        string childSchema, string childTable,
        string fkColumn, string constraintName)
    {
        _fks.Add(new ForeignKeyDescriptor(childSchema, childTable, fkColumn, constraintName));
        return this;
    }

    public MigrationContextBuilder BatchSize(int size)
    {
        _batchSize = size > 0 ? size : throw new ArgumentOutOfRangeException(nameof(size));
        return this;
    }

    public MigrationContextBuilder ShadowColumn(string name)
    {
        _shadowColumn = name;
        return this;
    }

    public MigrationContextBuilder Provider(string providerName)
    {
        _provider = providerName;
        return this;
    }

    public MigrationContextBuilder WithAuditLog(bool enable = true)
    {
        _enableAudit = enable;
        return this;
    }

    public IMigrationContext Build()
    {
        if (string.IsNullOrWhiteSpace(_table))
            throw new InvalidOperationException("Table name must be specified via ForTable().");

        return new DefaultMigrationContext(
            Schema: _schema,
            TableName: _table,
            PrimaryKeyColumn: _pkColumn,
            SourceType: _sourceType,
            TargetType: _targetType,
            DependentForeignKeys: _fks.AsReadOnly(),
            BatchSize: _batchSize,
            ShadowColumnName: _shadowColumn ?? $"{_pkColumn}_new",
            ProviderName: _provider,
            EnableAuditLog: _enableAudit);
    }

    // ── Private record implementation ────────────────────────────────────────

    private sealed record DefaultMigrationContext(
        string Schema,
        string TableName,
        string PrimaryKeyColumn,
        Type SourceType,
        Type TargetType,
        IReadOnlyList<ForeignKeyDescriptor> DependentForeignKeys,
        int BatchSize,
        string ShadowColumnName,
        string ProviderName,
        bool EnableAuditLog) : IMigrationContext;
}
