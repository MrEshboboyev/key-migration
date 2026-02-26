using TestMigration.KeyMigration.Abstractions;

namespace TestMigration;

public sealed class UsersKeyMigrationService(
    IPrimaryKeyMigrationStrategy pkStrategy,
    IForeignKeyMigrationStrategy fkStrategy,
    ApplicationDbContext context)
{
    public async Task ExecuteAsync()
    {
        // INT -> GUID
        var mappingTable = await pkStrategy.MigrateAsync<int, Guid>(
            context,
            table: "Users",
            column: "Id");

        await fkStrategy.SyncAsync<int, Guid>(
            context,
            principalTable: "Users",
            principalColumn: "Id",
            mappingTable: mappingTable);
    }
}
