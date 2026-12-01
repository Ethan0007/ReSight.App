SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @result int;
EXEC @result = sys.sp_getapplock @Resource=N'DotSight.Schema', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=20000;
IF @result < 0 THROW 51000, 'ReSight schema lock timed out.', 1;
IF SCHEMA_ID(N'ds') IS NULL EXEC(N'CREATE SCHEMA ds');
IF OBJECT_ID(N'ds.Metadata',N'U') IS NULL
    CREATE TABLE ds.Metadata (
        Scope varchar(64) NOT NULL, Kind varchar(20) NOT NULL, ItemKey varchar(64) NOT NULL,
        Document nvarchar(max) NOT NULL, Revision int NOT NULL DEFAULT 1,
        CONSTRAINT PK_ds_Metadata PRIMARY KEY(Scope, Kind, ItemKey)
    );
IF EXISTS (SELECT 1 FROM ds.Metadata WHERE Scope='' AND Kind='schema' AND TRY_CONVERT(int,ItemKey)>1)
    THROW 51001, 'This database requires a newer ReSight package.', 1;
IF NOT EXISTS (SELECT 1 FROM ds.Metadata WHERE Scope='' AND Kind='schema' AND ItemKey='1')
BEGIN
    CREATE TABLE ds.Telemetry (
        Id bigint IDENTITY PRIMARY KEY, Scope varchar(64) NOT NULL, EventKey uniqueidentifier NOT NULL UNIQUE,
        Kind varchar(16) NOT NULL, Service nvarchar(160) NOT NULL, Peer nvarchar(256) NOT NULL,
        Operation nvarchar(512) NOT NULL, TraceId varchar(32) NOT NULL, SpanId varchar(16) NOT NULL,
        ParentId varchar(16) NULL, At datetime2(3) NOT NULL, Received datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
        DurationMs float NOT NULL, Status int NULL, Failed bit NOT NULL, Level varchar(16) NULL, Details nvarchar(4000) NULL
    );
    CREATE INDEX IX_ds_Time ON ds.Telemetry(Scope,At DESC,Id DESC);
    CREATE INDEX IX_ds_Trace ON ds.Telemetry(Scope,TraceId,At);
    CREATE INDEX IX_ds_Threshold ON ds.Telemetry(Scope,Service,Operation,Received) INCLUDE(Status) WHERE Kind='Request';
    CREATE TABLE ds.AlertState (
        Scope varchar(64) NOT NULL, RuleKey varchar(64) NOT NULL, RouteKey binary(32) NOT NULL,
        LastRaised datetime2(3) NOT NULL, CONSTRAINT PK_ds_State PRIMARY KEY(Scope,RuleKey,RouteKey)
    );
    CREATE TABLE ds.EmailOutbox (
        Id bigint IDENTITY PRIMARY KEY, Scope varchar(64) NOT NULL, EventKey uniqueidentifier NOT NULL,
        RuleKey varchar(64) NOT NULL, Recipient nvarchar(320) NOT NULL, Subject nvarchar(255) NOT NULL,
        Body nvarchar(1500) NOT NULL, State varchar(10) NOT NULL DEFAULT 'Pending', Attempts int NOT NULL DEFAULT 0,
        Due datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(), Lease uniqueidentifier NULL, LastError nvarchar(120) NULL,
        Created datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_ds_Email UNIQUE(Scope,RuleKey,EventKey,Recipient)
    );
    CREATE INDEX IX_ds_Mail ON ds.EmailOutbox(Scope,State,Due);
    INSERT ds.Metadata(Scope,Kind,ItemKey,Document) VALUES('','schema','1','{}');
END;
-- Nullable so instances on the previous package can continue to insert telemetry.
IF COL_LENGTH(N'ds.Telemetry', N'ExceptionType') IS NULL
    ALTER TABLE ds.Telemetry ADD ExceptionType nvarchar(256) NULL;
-- Upgrade only this application's SMTP profile and retain its authentication requirement.
UPDATE ds.Metadata SET Revision=Revision+1,
    Document=JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(Document, '$.requiresAuthentication',
        CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM OPENJSON(Document) WHERE [key] IN ('username','protectedPassword') AND [value] <> '')
                          THEN 1 ELSE 0 END)), '$.username', NULL), '$.protectedPassword', NULL)
WHERE Scope=@scope AND Kind='email' AND ItemKey='smtp'
  AND EXISTS (SELECT 1 FROM OPENJSON(Document) WHERE [key] IN ('username','protectedPassword'));
IF OBJECT_ID(N'ds.TestRun', N'U') IS NULL
BEGIN
    CREATE TABLE ds.TestRun (
        Id bigint IDENTITY PRIMARY KEY,
        Scope char(64) NOT NULL, RunKey char(64) NOT NULL,
        BuildId nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
        Kind varchar(12) NOT NULL, Suite nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
        FinishedAt datetimeoffset(3) NOT NULL, Attempt int NOT NULL, Document nvarchar(max) NOT NULL,
        CONSTRAINT UQ_ds_TestRun UNIQUE(Scope, RunKey)
    );
    CREATE INDEX IX_ds_TestRun_Build ON ds.TestRun(Scope, BuildId, Kind, Suite, FinishedAt DESC, Attempt DESC, Id DESC);
    CREATE INDEX IX_ds_TestRun_History ON ds.TestRun(Scope, Id DESC);
END;
COMMIT;
