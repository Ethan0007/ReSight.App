WITH requests AS (
    SELECT operation, durationms, failed, CASE WHEN status BETWEEN 100 AND 599 THEN status/100 ELSE 0 END AS class,
        floor(extract(epoch FROM (at - @from)) * 1000 / @bucketMs)::bigint AS bucket
    FROM ds.telemetry WHERE scope=@scope AND service=@service AND kind='Request' AND at>=@from AND at<@end
), baseline AS (
    SELECT count(*) AS calls, count(*) FILTER (WHERE failed) AS failures FROM ds.telemetry
    WHERE scope=@scope AND service=@service AND kind='Request' AND at>=@previous AND at<@from
), buckets AS (
    SELECT bucket,count(*) AS requests,count(*) FILTER (WHERE failed) AS failures FROM requests GROUP BY bucket
), routes AS (
    SELECT operation,count(*) AS requests,percentile_cont(0.95) WITHIN GROUP (ORDER BY durationms) AS p95
    FROM requests GROUP BY operation ORDER BY p95 DESC,requests DESC,operation LIMIT 3
), top_failure AS (
    SELECT operation,count(*) AS failures FROM requests WHERE failed GROUP BY operation ORDER BY failures DESC,operation LIMIT 1
)
SELECT json_build_object('requests',count(*),'failures',count(*) FILTER (WHERE failed),
    'other',count(*) FILTER (WHERE class=0),'informational',count(*) FILTER (WHERE class=1),
    'success',count(*) FILTER (WHERE class=2),'redirect',count(*) FILTER (WHERE class=3),
    'clientError',count(*) FILTER (WHERE class=4),'serverError',count(*) FILTER (WHERE class=5),
    'previousRequests',(SELECT calls FROM baseline),'previousFailures',(SELECT failures FROM baseline))::text AS summary,
    (SELECT coalesce(json_agg(b ORDER BY bucket),'[]')::text FROM buckets b) AS buckets,
    (SELECT coalesce(json_agg(r ORDER BY p95 DESC,requests DESC,operation),'[]')::text FROM routes r) AS routes,
    (SELECT coalesce(json_agg(f),'[]')::text FROM top_failure f) AS "topFailure"
FROM requests;
