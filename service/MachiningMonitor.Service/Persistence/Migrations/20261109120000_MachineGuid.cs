using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MachiningMonitor.Service.Persistence.Migrations;
// Legacy names must be mapped before this schema change; never silently assign identities in SQL.

/// <summary>
/// Migrates the ingestion schema from legacy machine identifiers to the permanent GUID-based machine
/// identity.
/// </summary>
[DbContext(typeof(MonitorDbContext))]
[Migration("20261109120000_MachineGuid")]
public partial class MachineGuid : Migration
{

    /// <summary>Converts persistent machine columns to GUIDs while rebuilding dependent indexes for the new schema.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF EXISTS(SELECT 1 FROM [ma].[Messages] WHERE TRY_CONVERT(uniqueidentifier,[MachineId]) IS NULL
                OR TRY_CONVERT(uniqueidentifier,[MachineId]) = '00000000-0000-0000-0000-000000000000')
                THROW 51000, 'Run the reviewed v50 machine-ID mapping script before applying this migration.', 1;
            """);
        migrationBuilder.DropIndex("IX_Messages_MachineId_DriverSessionId_Sequence", "Messages", "ma");
        migrationBuilder.DropIndex("IX_Messages_MachineId_ExecutionId_OccurredAtUtc", "Messages", "ma");
        migrationBuilder.AlterColumn<Guid>("MachineId", "Messages", "uniqueidentifier", schema: "ma", nullable: false, oldClrType: typeof(string), oldType: "nvarchar(128)", oldMaxLength: 128, oldCollation: "Latin1_General_100_BIN2");
        Indexes(migrationBuilder);
        migrationBuilder.Sql("EXEC sys.sp_refreshview N'ma.ContextDetails'; EXEC sys.sp_refreshview N'ma.EventDetails';");
    }

    /// <summary>Restores name-compatible string columns when rolling this schema migration back.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_Messages_MachineId_DriverSessionId_Sequence", "Messages", "ma");
        migrationBuilder.DropIndex("IX_Messages_MachineId_ExecutionId_OccurredAtUtc", "Messages", "ma");
        migrationBuilder.AlterColumn<string>("MachineId", "Messages", "nvarchar(128)", schema: "ma", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2", oldClrType: typeof(Guid), oldType: "uniqueidentifier");
        Indexes(migrationBuilder);
        migrationBuilder.Sql("EXEC sys.sp_refreshview N'ma.ContextDetails'; EXEC sys.sp_refreshview N'ma.EventDetails';");
    }

    /// <summary>Recreates the machine-dependent indexes after the column type conversion.</summary>
    private static void Indexes(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex("IX_Messages_MachineId_DriverSessionId_Sequence", "Messages", new[] { "MachineId", "DriverSessionId", "Sequence" }, schema: "ma", unique: true);
        migrationBuilder.CreateIndex("IX_Messages_MachineId_ExecutionId_OccurredAtUtc", "Messages", new[] { "MachineId", "ExecutionId", "OccurredAtUtc" }, schema: "ma");
    }
}
