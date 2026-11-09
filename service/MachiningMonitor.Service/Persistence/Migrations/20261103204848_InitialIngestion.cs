// Module: 20261103204848_InitialIngestion.cs
// Creates or removes the initial message, context, and event storage schema and its identity indexes.

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MachiningMonitor.Service.Persistence.Migrations
{

    /// <inheritdoc />
    public partial class InitialIngestion : Migration
    {

        /// <summary>Creates the initial ingestion tables, relationships, and unique source identity indexes.</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ma");

            migrationBuilder.CreateTable(
                name: "Messages",
                schema: "ma",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    MachineId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    DriverSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    ExecutionId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true, collation: "Latin1_General_100_BIN2"),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClientName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    PayloadHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Messages", x => x.MessageId);
                });

            migrationBuilder.CreateTable(
                name: "Contexts",
                schema: "ma",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProgramName = table.Column<string>(type: "nvarchar(max)", maxLength: 8192, nullable: true),
                    Part = table.Column<string>(type: "nvarchar(max)", maxLength: 8192, nullable: true),
                    Tool = table.Column<string>(type: "nvarchar(max)", maxLength: 8192, nullable: true),
                    PartMaterial = table.Column<int>(type: "int", nullable: true),
                    ToolType = table.Column<int>(type: "int", nullable: true),
                    ToolMaterial = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Contexts", x => x.MessageId);
                    table.ForeignKey(
                        name: "FK_Contexts_Messages_MessageId",
                        column: x => x.MessageId,
                        principalSchema: "ma",
                        principalTable: "Messages",
                        principalColumn: "MessageId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Events",
                schema: "ma",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContextId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Category = table.Column<int>(type: "int", nullable: false),
                    Occurrence = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: true),
                    Classification = table.Column<int>(type: "int", nullable: true),
                    ClassificationSource = table.Column<int>(type: "int", nullable: true),
                    ActualSpindleRpm = table.Column<double>(type: "float", nullable: true),
                    ActualFeedMmPerMin = table.Column<double>(type: "float", nullable: true),
                    SPowerPercent = table.Column<double>(type: "float", nullable: true),
                    WPowerPercent = table.Column<double>(type: "float", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Events", x => x.MessageId);
                    table.ForeignKey(
                        name: "FK_Events_Messages_MessageId",
                        column: x => x.MessageId,
                        principalSchema: "ma",
                        principalTable: "Messages",
                        principalColumn: "MessageId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Events_Category_Occurrence",
                schema: "ma",
                table: "Events",
                columns: new[] { "Category", "Occurrence" });

            migrationBuilder.CreateIndex(
                name: "IX_Events_ContextId",
                schema: "ma",
                table: "Events",
                column: "ContextId");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_MachineId_DriverSessionId_Sequence",
                schema: "ma",
                table: "Messages",
                columns: new[] { "MachineId", "DriverSessionId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_MachineId_ExecutionId_OccurredAtUtc",
                schema: "ma",
                table: "Messages",
                columns: new[] { "MachineId", "ExecutionId", "OccurredAtUtc" });
        }

        /// <summary>Reverts the initial ingestion migration by dropping its projection and message tables.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Contexts",
                schema: "ma");

            migrationBuilder.DropTable(
                name: "Events",
                schema: "ma");

            migrationBuilder.DropTable(
                name: "Messages",
                schema: "ma");
        }
    }
}
