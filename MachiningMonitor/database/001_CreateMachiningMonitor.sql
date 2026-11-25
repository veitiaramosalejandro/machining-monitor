-- Module: Create the complete MachiningMonitor schema in an existing empty database.
-- Run in SSMS with the intended MachiningMonitor database selected. No database is created or dropped.
-- Includes every table, column, index, read view, and EF migration history entry.
SET XACT_ABORT ON;

IF EXISTS (SELECT 1 FROM sys.tables WHERE is_ms_shipped = 0)
    THROW 50000, 'Select an empty database before running the MachiningMonitor creation script.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
IF SCHEMA_ID(N'ma') IS NULL EXEC(N'CREATE SCHEMA [ma];');

CREATE TABLE [ma].[Messages] (
    [MessageId] uniqueidentifier NOT NULL,
    [SchemaVersion] int NOT NULL DEFAULT 6,
    [Kind] nvarchar(16) NOT NULL,
    [MachineId] uniqueidentifier NOT NULL,
    [DriverSessionId] uniqueidentifier NOT NULL,
    [Sequence] bigint NOT NULL,
    [ExecutionId] nvarchar(256) COLLATE Latin1_General_100_BIN2 NULL,
    [OccurredAtUtc] datetimeoffset NOT NULL,
    [ReceivedAtUtc] datetimeoffset NOT NULL,
    [ClientName] nvarchar(128) NOT NULL,
    [PayloadHash] varchar(64) NOT NULL,
    [Payload] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_Messages] PRIMARY KEY ([MessageId])
);

CREATE TABLE [ma].[Contexts] (
    [MessageId] uniqueidentifier NOT NULL,
    [ProgramName] nvarchar(max) NULL,
    [ProgramPath] nvarchar(max) NULL,
    [MachineName] nvarchar(max) NULL,
    [Operator] nvarchar(max) NULL,
    [Work] nvarchar(max) NULL,
    [Part] nvarchar(max) NULL,
    [PartMaterial] int NULL,
    [PartMaterialDesignation] nvarchar(max) NULL,
    [Operation] nvarchar(max) NULL,
    [Strategy] nvarchar(max) NULL,
    [Tool] nvarchar(max) NULL,
    [ToolType] int NULL,
    [ToolTypeDesignation] nvarchar(max) NULL,
    [ToolMaterial] int NULL,
    [ToolMaterialDesignation] nvarchar(max) NULL,
    [ToolHeightMm] float NULL,
    [ToolDiameterMm] float NULL,
    [ToolCornerRadiusMm] float NULL,
    [ToolTeethCount] int NULL,
    [ToolRemainingUsePercent] float NULL,
    [ToolUsageTimeAtProgramStartMinutes] float NULL,
    [StockXYMm] float NULL,
    [StockZMm] float NULL,
    [IncrementXYMm] float NULL,
    [IncrementZMm] float NULL,
    [ProgrammedSpindleRpm] float NULL,
    [SpindleOverridePercent] float NULL,
    [AdjustedSpindleRpm] float NULL,
    [ProgrammedFeedMmPerMin] float NULL,
    [FeedOverridePercent] float NULL,
    [AdjustedFeedMmPerMin] float NULL,
    [ActualSpindleRpm] float NULL,
    [ActualFeedMmPerMin] float NULL,
    [SPowerPercent] float NULL,
    [WPowerPercent] float NULL,
    [Notes] nvarchar(max) NULL,
    CONSTRAINT [PK_Contexts] PRIMARY KEY ([MessageId]),
    CONSTRAINT [FK_Contexts_Messages_MessageId] FOREIGN KEY ([MessageId]) REFERENCES [ma].[Messages] ([MessageId]) ON DELETE NO ACTION
);

CREATE TABLE [ma].[Events] (
    [MessageId] uniqueidentifier NOT NULL,
    [ContextId] uniqueidentifier NULL,
    [Category] int NOT NULL,
    [Occurrence] int NOT NULL,
    [Classification] int NULL,
    [PreviousClassification] int NULL,
    [ClassificationSource] int NULL,
    [ClassifiedAtUtc] datetimeoffset NULL,
    [ClassifiedBy] nvarchar(max) NULL,
    [PreviousState] int NULL,
    [State] int NULL,
    [SpindleOverridePercent] float NULL,
    [PreviousSpindleOverridePercent] float NULL,
    [AdjustedSpindleRpm] float NULL,
    [PreviousAdjustedSpindleRpm] float NULL,
    [FeedOverridePercent] float NULL,
    [PreviousFeedOverridePercent] float NULL,
    [AdjustedFeedMmPerMin] float NULL,
    [PreviousAdjustedFeedMmPerMin] float NULL,
    [ActualSpindleRpm] float NULL,
    [PreviousActualSpindleRpm] float NULL,
    [ActualFeedMmPerMin] float NULL,
    [PreviousActualFeedMmPerMin] float NULL,
    [SPowerPercent] float NULL,
    [PreviousSPowerPercent] float NULL,
    [WPowerPercent] float NULL,
    [PreviousWPowerPercent] float NULL,
    [Code] nvarchar(max) NULL,
    [Message] nvarchar(max) NULL,
    CONSTRAINT [PK_Events] PRIMARY KEY ([MessageId]),
    CONSTRAINT [FK_Events_Messages_MessageId] FOREIGN KEY ([MessageId]) REFERENCES [ma].[Messages] ([MessageId]) ON DELETE NO ACTION
);

CREATE INDEX [IX_Events_Category_Occurrence] ON [ma].[Events] ([Category], [Occurrence]);

CREATE INDEX [IX_Events_ContextId] ON [ma].[Events] ([ContextId]);

CREATE UNIQUE INDEX [IX_Messages_MachineId_DriverSessionId_Sequence] ON [ma].[Messages] ([MachineId], [DriverSessionId], [Sequence]);

CREATE INDEX [IX_Messages_MachineId_ExecutionId_OccurredAtUtc] ON [ma].[Messages] ([MachineId], [ExecutionId], [OccurredAtUtc]);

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

CREATE TABLE [dbo].[__EFMigrationsHistory] (
    [MigrationId] nvarchar(150) NOT NULL,
    [ProductVersion] nvarchar(32) NOT NULL,
    CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
);
INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES (N'20261103204848_InitialIngestion', N'10.0.12');
INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES (N'20261104113126_CompleteContextAndEventColumns', N'10.0.12');

INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES (N'20261109120000_MachineGuid', N'10.0.12');
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
