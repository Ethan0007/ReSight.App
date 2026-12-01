SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int, @resource nvarchar(255)=CONCAT('DotSight.Ingest.',@scope);
EXEC @lock=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51002, 'ReSight ingest lock timed out.', 1;
DECLARE @new TABLE(Id bigint, EventKey uniqueidentifier, Kind varchar(16), Operation nvarchar(512),Service nvarchar(160),Status int,TraceId varchar(32),Received datetime2(3));
INSERT ds.Telemetry(Scope,EventKey,Kind,Service,Peer,Operation,TraceId,SpanId,ParentId,At,DurationMs,Status,Failed,Level,Details,ExceptionType)
OUTPUT inserted.Id,inserted.EventKey,inserted.Kind,inserted.Operation,inserted.Service,inserted.Status,inserted.TraceId,inserted.Received INTO @new
SELECT @scope,j.eventKey,j.kind,j.service,j.peer,j.operation,j.traceId,j.spanId,j.parentId,j.at,j.durationMs,j.status,j.failed,j.level,j.details,j.exceptionType
FROM OPENJSON(@json) WITH (
 eventKey uniqueidentifier,kind varchar(16),service nvarchar(160),peer nvarchar(256),operation nvarchar(512),
 traceId varchar(32),spanId varchar(16),parentId varchar(16),at datetime2(3),durationMs float,status int,failed bit,level varchar(16),details nvarchar(4000),exceptionType nvarchar(256)
) j WHERE NOT EXISTS(SELECT 1 FROM ds.Telemetry t WHERE t.EventKey=j.eventKey);

DECLARE @key varchar(64),@event uniqueidentifier,@time datetime2(3),@hash binary(32),@cooldown int,
        @recipients nvarchar(1000),@title nvarchar(255),@body nvarchar(1500);
DECLARE matches CURSOR LOCAL FAST_FORWARD FOR
 SELECT m.ItemKey,n.EventKey,n.Received,HASHBYTES('SHA2_256',CONCAT(n.Service,NCHAR(10),n.Operation)),
        r.cooldown,r.recipients,CONCAT('ReSight alert - ',r.name),
        CONCAT(n.Service,' returned HTTP ',n.Status,' for ',n.Operation,'. Trace ',n.TraceId,'.')
 FROM @new n JOIN ds.Metadata m ON m.Scope=@scope AND m.Kind='rule'
 CROSS APPLY OPENJSON(m.Document) WITH (
   name nvarchar(80), route nvarchar(512),statusGroup varchar(8),threshold int,minutes int,cooldown int,recipients nvarchar(1000),enabled bit
 ) r
 WHERE n.Kind='Request' AND n.Status BETWEEN 400 AND 599 AND r.enabled=1
 AND (r.route='all' OR r.route=n.Operation)
 AND (r.statusGroup='both' OR LEFT(r.statusGroup,1)=CONVERT(varchar(1),n.Status/100))
 AND (r.threshold=1 OR r.threshold<=(
    SELECT COUNT_BIG(*) FROM ds.Telemetry t WHERE t.Scope=@scope AND t.Service=n.Service AND t.Kind='Request'
      AND t.Operation=n.Operation AND t.Id<=n.Id AND t.Received>DATEADD(minute,-r.minutes,n.Received)
      AND t.Status BETWEEN 400 AND 599 AND (r.statusGroup='both' OR LEFT(r.statusGroup,1)=CONVERT(varchar(1),t.Status/100))))
 ORDER BY n.Id;
OPEN matches;
FETCH NEXT FROM matches INTO @key,@event,@time,@hash,@cooldown,@recipients,@title,@body;
WHILE @@FETCH_STATUS=0
BEGIN
 IF NOT EXISTS(SELECT 1 FROM ds.AlertState WHERE Scope=@scope AND RuleKey=@key AND RouteKey=@hash AND DATEADD(minute,@cooldown,LastRaised)>@time)
 BEGIN
    UPDATE ds.AlertState SET LastRaised=@time WHERE Scope=@scope AND RuleKey=@key AND RouteKey=@hash;
    IF @@ROWCOUNT=0 INSERT ds.AlertState VALUES(@scope,@key,@hash,@time);
    INSERT ds.EmailOutbox(Scope,EventKey,RuleKey,Recipient,Subject,Body)
      SELECT @scope,@event,@key,TRIM(value),@title,@body FROM STRING_SPLIT(@recipients,',');
 END;
 FETCH NEXT FROM matches INTO @key,@event,@time,@hash,@cooldown,@recipients,@title,@body;
END;
CLOSE matches;
DEALLOCATE matches;
COMMIT;
