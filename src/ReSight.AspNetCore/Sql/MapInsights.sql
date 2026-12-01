SET NOCOUNT ON;
-- Only the selected service's incoming requests participate in response and latency statistics.
SELECT Operation, DurationMs, CONVERT(bigint, Failed) Failed,
       CASE WHEN Status BETWEEN 100 AND 599 THEN Status / 100 ELSE 0 END StatusClass,
       DATEDIFF_BIG(millisecond, CONVERT(datetime2(3),@from), At) / @bucketMs Bucket
INTO #requests
FROM ds.Telemetry
WHERE Scope=@scope AND Kind='Request' AND Service=@service AND At>=CONVERT(datetime2(3),@from) AND At<CONVERT(datetime2(3),@end);

SELECT COUNT_BIG(*) Calls, COALESCE(SUM(CONVERT(bigint,Failed)),0) Failures INTO #baseline
FROM ds.Telemetry
WHERE Scope=@scope AND Kind='Request' AND Service=@service AND At>=CONVERT(datetime2(3),@previous) AND At<CONVERT(datetime2(3),@from);

SELECT
 (SELECT COUNT_BIG(*) requests, COALESCE(SUM(Failed),0) failures,
    COUNT_BIG(CASE WHEN StatusClass=0 THEN 1 END) other,
    COUNT_BIG(CASE WHEN StatusClass=1 THEN 1 END) informational,
    COUNT_BIG(CASE WHEN StatusClass=2 THEN 1 END) success,
    COUNT_BIG(CASE WHEN StatusClass=3 THEN 1 END) redirect,
    COUNT_BIG(CASE WHEN StatusClass=4 THEN 1 END) clientError,
    COUNT_BIG(CASE WHEN StatusClass=5 THEN 1 END) serverError,
    (SELECT Calls FROM #baseline) previousRequests, (SELECT Failures FROM #baseline) previousFailures
    FROM #requests FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) Summary,
 (SELECT Bucket bucket, COUNT_BIG(*) requests, SUM(Failed) failures FROM #requests
    GROUP BY Bucket ORDER BY Bucket FOR JSON PATH) Buckets,
 (SELECT DISTINCT TOP (3) Operation operation, COUNT_BIG(*) OVER(PARTITION BY Operation) requests,
    PERCENTILE_CONT(0.95) WITHIN GROUP (ORDER BY DurationMs) OVER(PARTITION BY Operation) p95
    FROM #requests ORDER BY p95 DESC, requests DESC, operation FOR JSON PATH) Routes,
 (SELECT TOP (1) Operation operation, COUNT_BIG(*) failures FROM #requests WHERE Failed=1
    GROUP BY Operation ORDER BY failures DESC, operation FOR JSON PATH) TopFailure;
