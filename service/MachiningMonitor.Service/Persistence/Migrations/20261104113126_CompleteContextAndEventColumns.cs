// Module: 20261104113126_CompleteContextAndEventColumns.cs
// Adds complete relational context/event fields, restores historical payload values, and provides complete read views.

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MachiningMonitor.Service.Persistence.Migrations
{

    /// <inheritdoc />
    public partial class CompleteContextAndEventColumns : Migration
    {

        /// <summary>Adds all missing context/event columns, restores historical values, and creates complete read views.</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SchemaVersion",
                schema: "ma",
                table: "Messages",
                type: "int",
                nullable: false,
                defaultValue: 6);

            migrationBuilder.AddColumn<double>(
                name: "AdjustedFeedMmPerMin",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AdjustedSpindleRpm",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClassifiedAtUtc",
                schema: "ma",
                table: "Events",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClassifiedBy",
                schema: "ma",
                table: "Events",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Code",
                schema: "ma",
                table: "Events",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "FeedOverridePercent",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Message",
                schema: "ma",
                table: "Events",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousActualFeedMmPerMin",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousActualSpindleRpm",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousAdjustedFeedMmPerMin",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousAdjustedSpindleRpm",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PreviousClassification",
                schema: "ma",
                table: "Events",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousFeedOverridePercent",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousSPowerPercent",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousSpindleOverridePercent",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PreviousState",
                schema: "ma",
                table: "Events",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "PreviousWPowerPercent",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SpindleOverridePercent",
                schema: "ma",
                table: "Events",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ActualFeedMmPerMin",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ActualSpindleRpm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AdjustedFeedMmPerMin",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AdjustedSpindleRpm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "FeedOverridePercent",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "IncrementXYMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "IncrementZMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MachineName",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Operation",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Operator",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PartMaterialDesignation",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProgramPath",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProgrammedFeedMmPerMin",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProgrammedSpindleRpm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SPowerPercent",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SpindleOverridePercent",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "StockXYMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "StockZMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Strategy",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ToolCornerRadiusMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ToolDiameterMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ToolHeightMm",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolMaterialDesignation",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ToolRemainingUsePercent",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ToolTeethCount",
                schema: "ma",
                table: "Contexts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ToolTypeDesignation",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ToolUsageTimeAtProgramStartMinutes",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "WPowerPercent",
                schema: "ma",
                table: "Contexts",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Work",
                schema: "ma",
                table: "Contexts",
                type: "nvarchar(max)",
                maxLength: 8192,
                nullable: true);

            // Populate new columns from the preserved payload; OPENJSON preserves long strings.
            // Dynamic execution defers column binding until the preceding ALTER TABLE operations have completed.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE m
                SET [SchemaVersion] = COALESCE(TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(m.[Payload]) = 1 THEN m.[Payload] ELSE N''{}'' END, ''$.schemaVersion'')), m.[SchemaVersion])
                FROM [ma].[Messages] AS m;');
                """);

            migrationBuilder.Sql("""
                EXEC(N'UPDATE c SET
                    c.[ProgramPath] = j.[ProgramPath],
                    c.[MachineName] = j.[MachineName],
                    c.[Operator] = j.[Operator],
                    c.[Work] = j.[Work],
                    c.[PartMaterialDesignation] = j.[PartMaterialDesignation],
                    c.[Operation] = j.[Operation],
                    c.[Strategy] = j.[Strategy],
                    c.[ToolTypeDesignation] = j.[ToolTypeDesignation],
                    c.[ToolMaterialDesignation] = j.[ToolMaterialDesignation],
                    c.[ToolHeightMm] = TRY_CONVERT(float, j.[ToolHeightMm]),
                    c.[ToolDiameterMm] = TRY_CONVERT(float, j.[ToolDiameterMm]),
                    c.[ToolCornerRadiusMm] = TRY_CONVERT(float, j.[ToolCornerRadiusMm]),
                    c.[ToolTeethCount] = TRY_CONVERT(int, j.[ToolTeethCount]),
                    c.[ToolRemainingUsePercent] = TRY_CONVERT(float, j.[ToolRemainingUsePercent]),
                    c.[ToolUsageTimeAtProgramStartMinutes] = TRY_CONVERT(float, j.[ToolUsageTimeAtProgramStartMinutes]),
                    c.[StockXYMm] = TRY_CONVERT(float, j.[StockXYMm]),
                    c.[StockZMm] = TRY_CONVERT(float, j.[StockZMm]),
                    c.[IncrementXYMm] = TRY_CONVERT(float, j.[IncrementXYMm]),
                    c.[IncrementZMm] = TRY_CONVERT(float, j.[IncrementZMm]),
                    c.[ProgrammedSpindleRpm] = TRY_CONVERT(float, j.[ProgrammedSpindleRpm]),
                    c.[SpindleOverridePercent] = TRY_CONVERT(float, j.[SpindleOverridePercent]),
                    c.[AdjustedSpindleRpm] = TRY_CONVERT(float, j.[AdjustedSpindleRpm]),
                    c.[ProgrammedFeedMmPerMin] = TRY_CONVERT(float, j.[ProgrammedFeedMmPerMin]),
                    c.[FeedOverridePercent] = TRY_CONVERT(float, j.[FeedOverridePercent]),
                    c.[AdjustedFeedMmPerMin] = TRY_CONVERT(float, j.[AdjustedFeedMmPerMin]),
                    c.[ActualSpindleRpm] = TRY_CONVERT(float, j.[ActualSpindleRpm]),
                    c.[ActualFeedMmPerMin] = TRY_CONVERT(float, j.[ActualFeedMmPerMin]),
                    c.[SPowerPercent] = TRY_CONVERT(float, j.[SPowerPercent]),
                    c.[WPowerPercent] = TRY_CONVERT(float, j.[WPowerPercent]),
                    c.[Notes] = j.[Notes]
                FROM [ma].[Contexts] AS c
                JOIN [ma].[Messages] AS m ON m.[MessageId] = c.[MessageId]
                CROSS APPLY OPENJSON(CASE WHEN ISJSON(m.[Payload]) = 1 THEN m.[Payload] ELSE N''{}'' END)
                WITH (
                    [ProgramPath] nvarchar(max) ''$.programPath'',
                    [MachineName] nvarchar(max) ''$.machineName'',
                    [Operator] nvarchar(max) ''$.operator'',
                    [Work] nvarchar(max) ''$.work'',
                    [PartMaterialDesignation] nvarchar(max) ''$.partMaterialDesignation'',
                    [Operation] nvarchar(max) ''$.operation'',
                    [Strategy] nvarchar(max) ''$.strategy'',
                    [ToolTypeDesignation] nvarchar(max) ''$.toolTypeDesignation'',
                    [ToolMaterialDesignation] nvarchar(max) ''$.toolMaterialDesignation'',
                    [ToolHeightMm] nvarchar(max) ''$.toolHeightMm'',
                    [ToolDiameterMm] nvarchar(max) ''$.toolDiameterMm'',
                    [ToolCornerRadiusMm] nvarchar(max) ''$.toolCornerRadiusMm'',
                    [ToolTeethCount] nvarchar(max) ''$.toolTeethCount'',
                    [ToolRemainingUsePercent] nvarchar(max) ''$.toolRemainingUsePercent'',
                    [ToolUsageTimeAtProgramStartMinutes] nvarchar(max) ''$.toolUsageTimeAtProgramStartMinutes'',
                    [StockXYMm] nvarchar(max) ''$.stockXYMm'',
                    [StockZMm] nvarchar(max) ''$.stockZMm'',
                    [IncrementXYMm] nvarchar(max) ''$.incrementXYMm'',
                    [IncrementZMm] nvarchar(max) ''$.incrementZMm'',
                    [ProgrammedSpindleRpm] nvarchar(max) ''$.programmedSpindleRpm'',
                    [SpindleOverridePercent] nvarchar(max) ''$.spindleOverridePercent'',
                    [AdjustedSpindleRpm] nvarchar(max) ''$.adjustedSpindleRpm'',
                    [ProgrammedFeedMmPerMin] nvarchar(max) ''$.programmedFeedMmPerMin'',
                    [FeedOverridePercent] nvarchar(max) ''$.feedOverridePercent'',
                    [AdjustedFeedMmPerMin] nvarchar(max) ''$.adjustedFeedMmPerMin'',
                    [ActualSpindleRpm] nvarchar(max) ''$.actualSpindleRpm'',
                    [ActualFeedMmPerMin] nvarchar(max) ''$.actualFeedMmPerMin'',
                    [SPowerPercent] nvarchar(max) ''$.sPowerPercent'',
                    [WPowerPercent] nvarchar(max) ''$.wPowerPercent'',
                    [Notes] nvarchar(max) ''$.notes''
                ) AS j;');
                """);

            migrationBuilder.Sql("""
                EXEC(N'CREATE VIEW [ma].[ContextDetails] AS SELECT
                    m.[MessageId] AS [ContextId],
                    m.[SchemaVersion],
                    m.[MachineId],
                    m.[DriverSessionId],
                    m.[Sequence],
                    m.[ExecutionId],
                    m.[OccurredAtUtc],
                    c.[ProgramName],
                    c.[ProgramPath],
                    c.[MachineName],
                    c.[Operator],
                    c.[Work],
                    c.[Part],
                    c.[PartMaterial],
                    c.[PartMaterialDesignation],
                    c.[Operation],
                    c.[Strategy],
                    c.[Tool],
                    c.[ToolType],
                    c.[ToolTypeDesignation],
                    c.[ToolMaterial],
                    c.[ToolMaterialDesignation],
                    c.[ToolHeightMm],
                    c.[ToolDiameterMm],
                    c.[ToolCornerRadiusMm],
                    c.[ToolTeethCount],
                    c.[ToolRemainingUsePercent],
                    c.[ToolUsageTimeAtProgramStartMinutes],
                    c.[StockXYMm],
                    c.[StockZMm],
                    c.[IncrementXYMm],
                    c.[IncrementZMm],
                    c.[ProgrammedSpindleRpm],
                    c.[SpindleOverridePercent],
                    c.[AdjustedSpindleRpm],
                    c.[ProgrammedFeedMmPerMin],
                    c.[FeedOverridePercent],
                    c.[AdjustedFeedMmPerMin],
                    c.[ActualSpindleRpm],
                    c.[ActualFeedMmPerMin],
                    c.[SPowerPercent],
                    c.[WPowerPercent],
                    c.[Notes],
                    m.[ReceivedAtUtc],
                    m.[ClientName],
                    m.[PayloadHash],
                    m.[Payload] AS [OriginalPayload]
                FROM [ma].[Contexts] AS c JOIN [ma].[Messages] AS m ON m.[MessageId] = c.[MessageId];');
                """);

            migrationBuilder.Sql("""
                EXEC(N'UPDATE c SET
                    c.[PreviousClassification] = CASE j.[PreviousClassification] WHEN N''Unclassified'' THEN 0 WHEN N''VeryPoor'' THEN 1 WHEN N''Poor'' THEN 2 WHEN N''Acceptable'' THEN 3 WHEN N''Good'' THEN 4 WHEN N''Excellent'' THEN 5 ELSE TRY_CONVERT(int, j.[PreviousClassification]) END,
                    c.[ClassifiedAtUtc] = TRY_CONVERT(datetimeoffset(7), j.[ClassifiedAtUtc], 127),
                    c.[ClassifiedBy] = j.[ClassifiedBy],
                    c.[PreviousState] = CASE j.[PreviousState] WHEN N''Unknown'' THEN 0 WHEN N''Idle'' THEN 1 WHEN N''Running'' THEN 2 WHEN N''Paused'' THEN 3 WHEN N''Stopped'' THEN 4 WHEN N''Alarm'' THEN 5 ELSE TRY_CONVERT(int, j.[PreviousState]) END,
                    c.[SpindleOverridePercent] = TRY_CONVERT(float, j.[SpindleOverridePercent]),
                    c.[PreviousSpindleOverridePercent] = TRY_CONVERT(float, j.[PreviousSpindleOverridePercent]),
                    c.[AdjustedSpindleRpm] = TRY_CONVERT(float, j.[AdjustedSpindleRpm]),
                    c.[PreviousAdjustedSpindleRpm] = TRY_CONVERT(float, j.[PreviousAdjustedSpindleRpm]),
                    c.[FeedOverridePercent] = TRY_CONVERT(float, j.[FeedOverridePercent]),
                    c.[PreviousFeedOverridePercent] = TRY_CONVERT(float, j.[PreviousFeedOverridePercent]),
                    c.[AdjustedFeedMmPerMin] = TRY_CONVERT(float, j.[AdjustedFeedMmPerMin]),
                    c.[PreviousAdjustedFeedMmPerMin] = TRY_CONVERT(float, j.[PreviousAdjustedFeedMmPerMin]),
                    c.[PreviousActualSpindleRpm] = TRY_CONVERT(float, j.[PreviousActualSpindleRpm]),
                    c.[PreviousActualFeedMmPerMin] = TRY_CONVERT(float, j.[PreviousActualFeedMmPerMin]),
                    c.[PreviousSPowerPercent] = TRY_CONVERT(float, j.[PreviousSPowerPercent]),
                    c.[PreviousWPowerPercent] = TRY_CONVERT(float, j.[PreviousWPowerPercent]),
                    c.[Code] = j.[Code],
                    c.[Message] = j.[Message]
                FROM [ma].[Events] AS c
                JOIN [ma].[Messages] AS m ON m.[MessageId] = c.[MessageId]
                CROSS APPLY OPENJSON(CASE WHEN ISJSON(m.[Payload]) = 1 THEN m.[Payload] ELSE N''{}'' END)
                WITH (
                    [PreviousClassification] nvarchar(max) ''$.previousClassification'',
                    [ClassifiedAtUtc] nvarchar(max) ''$.classifiedAtUtc'',
                    [ClassifiedBy] nvarchar(max) ''$.classifiedBy'',
                    [PreviousState] nvarchar(max) ''$.previousState'',
                    [SpindleOverridePercent] nvarchar(max) ''$.spindleOverridePercent'',
                    [PreviousSpindleOverridePercent] nvarchar(max) ''$.previousSpindleOverridePercent'',
                    [AdjustedSpindleRpm] nvarchar(max) ''$.adjustedSpindleRpm'',
                    [PreviousAdjustedSpindleRpm] nvarchar(max) ''$.previousAdjustedSpindleRpm'',
                    [FeedOverridePercent] nvarchar(max) ''$.feedOverridePercent'',
                    [PreviousFeedOverridePercent] nvarchar(max) ''$.previousFeedOverridePercent'',
                    [AdjustedFeedMmPerMin] nvarchar(max) ''$.adjustedFeedMmPerMin'',
                    [PreviousAdjustedFeedMmPerMin] nvarchar(max) ''$.previousAdjustedFeedMmPerMin'',
                    [PreviousActualSpindleRpm] nvarchar(max) ''$.previousActualSpindleRpm'',
                    [PreviousActualFeedMmPerMin] nvarchar(max) ''$.previousActualFeedMmPerMin'',
                    [PreviousSPowerPercent] nvarchar(max) ''$.previousSPowerPercent'',
                    [PreviousWPowerPercent] nvarchar(max) ''$.previousWPowerPercent'',
                    [Code] nvarchar(max) ''$.code'',
                    [Message] nvarchar(max) ''$.message''
                ) AS j;');
                """);

            migrationBuilder.Sql("""
                EXEC(N'CREATE VIEW [ma].[EventDetails] AS SELECT
                    m.[MessageId] AS [EventId],
                    m.[SchemaVersion],
                    m.[MachineId],
                    m.[DriverSessionId],
                    m.[Sequence],
                    m.[ExecutionId],
                    m.[OccurredAtUtc],
                    c.[ContextId],
                    c.[Category],
                    c.[Occurrence],
                    c.[Classification],
                    c.[PreviousClassification],
                    c.[ClassificationSource],
                    c.[ClassifiedAtUtc],
                    c.[ClassifiedBy],
                    c.[PreviousState],
                    c.[State],
                    c.[SpindleOverridePercent],
                    c.[PreviousSpindleOverridePercent],
                    c.[AdjustedSpindleRpm],
                    c.[PreviousAdjustedSpindleRpm],
                    c.[FeedOverridePercent],
                    c.[PreviousFeedOverridePercent],
                    c.[AdjustedFeedMmPerMin],
                    c.[PreviousAdjustedFeedMmPerMin],
                    c.[ActualSpindleRpm],
                    c.[PreviousActualSpindleRpm],
                    c.[ActualFeedMmPerMin],
                    c.[PreviousActualFeedMmPerMin],
                    c.[SPowerPercent],
                    c.[PreviousSPowerPercent],
                    c.[WPowerPercent],
                    c.[PreviousWPowerPercent],
                    c.[Code],
                    c.[Message],
                    m.[ReceivedAtUtc],
                    m.[ClientName],
                    m.[PayloadHash],
                    m.[Payload] AS [OriginalPayload]
                FROM [ma].[Events] AS c JOIN [ma].[Messages] AS m ON m.[MessageId] = c.[MessageId];');
                """);

        }

        /// <summary>Removes the complete read views and reverts the added columns without deleting the preserved payloads.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {

            // Remove dependent read views before reverting their backing columns.
            migrationBuilder.Sql("DROP VIEW IF EXISTS [ma].[ContextDetails]; DROP VIEW IF EXISTS [ma].[EventDetails];");

            migrationBuilder.DropColumn(
                name: "SchemaVersion",
                schema: "ma",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "AdjustedFeedMmPerMin",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "AdjustedSpindleRpm",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ClassifiedAtUtc",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ClassifiedBy",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "Code",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "FeedOverridePercent",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "Message",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousActualFeedMmPerMin",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousActualSpindleRpm",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousAdjustedFeedMmPerMin",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousAdjustedSpindleRpm",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousClassification",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousFeedOverridePercent",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousSPowerPercent",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousSpindleOverridePercent",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousState",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "PreviousWPowerPercent",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "SpindleOverridePercent",
                schema: "ma",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ActualFeedMmPerMin",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ActualSpindleRpm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "AdjustedFeedMmPerMin",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "AdjustedSpindleRpm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "FeedOverridePercent",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "IncrementXYMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "IncrementZMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "MachineName",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "Notes",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "Operation",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "Operator",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "PartMaterialDesignation",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ProgramPath",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ProgrammedFeedMmPerMin",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ProgrammedSpindleRpm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "SPowerPercent",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "SpindleOverridePercent",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "StockXYMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "StockZMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "Strategy",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolCornerRadiusMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolDiameterMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolHeightMm",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolMaterialDesignation",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolRemainingUsePercent",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolTeethCount",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolTypeDesignation",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "ToolUsageTimeAtProgramStartMinutes",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "WPowerPercent",
                schema: "ma",
                table: "Contexts");

            migrationBuilder.DropColumn(
                name: "Work",
                schema: "ma",
                table: "Contexts");
        }
    }
}
