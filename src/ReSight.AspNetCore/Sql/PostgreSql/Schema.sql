BEGIN;
SELECT pg_advisory_xact_lock(hashtextextended('ReSight.Schema', 0));
CREATE SCHEMA IF NOT EXISTS ds;

CREATE TABLE IF NOT EXISTS ds.metadata (
    scope text NOT NULL, kind text NOT NULL, itemkey text NOT NULL, document text NOT NULL,
    revision integer NOT NULL DEFAULT 1, PRIMARY KEY (scope, kind, itemkey)
);
DO $version$
BEGIN
    IF EXISTS (SELECT FROM ds.metadata WHERE scope='' AND kind='schema' AND itemkey <> '1') THEN
        RAISE EXCEPTION 'This database requires a newer ReSight package.';
    END IF;
END $version$;

CREATE TABLE IF NOT EXISTS ds.telemetry (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, scope text NOT NULL,
    eventkey uuid NOT NULL UNIQUE, kind text NOT NULL, service text NOT NULL, peer text NOT NULL,
    operation text NOT NULL, traceid text NOT NULL, spanid text NOT NULL, parentid text,
    at timestamptz(3) NOT NULL, received timestamptz(3) NOT NULL DEFAULT statement_timestamp(),
    durationms double precision NOT NULL, status integer, failed boolean NOT NULL,
    level text, details text, exceptiontype text
);
CREATE INDEX IF NOT EXISTS ix_ds_time ON ds.telemetry(scope, at DESC, id DESC);
CREATE INDEX IF NOT EXISTS ix_ds_trace ON ds.telemetry(scope, traceid, at);
CREATE INDEX IF NOT EXISTS ix_ds_threshold ON ds.telemetry(scope, service, operation, received)
    INCLUDE(status) WHERE kind='Request';
CREATE TABLE IF NOT EXISTS ds.alertstate (
    scope text NOT NULL, rulekey text NOT NULL, routekey bytea NOT NULL, lastraised timestamptz NOT NULL,
    PRIMARY KEY(scope, rulekey, routekey)
);
CREATE TABLE IF NOT EXISTS ds.emailoutbox (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, scope text NOT NULL, eventkey uuid NOT NULL,
    rulekey text NOT NULL, recipient text NOT NULL, subject text NOT NULL, body text NOT NULL,
    state text NOT NULL DEFAULT 'Pending', attempts integer NOT NULL DEFAULT 0,
    due timestamptz NOT NULL DEFAULT now(), lease uuid, lasterror text, created timestamptz NOT NULL DEFAULT now(),
    UNIQUE(scope, eventkey, rulekey, recipient)
);
CREATE INDEX IF NOT EXISTS ix_ds_mail ON ds.emailoutbox(scope, state, due);
CREATE TABLE IF NOT EXISTS ds.testrun (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, scope text NOT NULL, runkey text NOT NULL,
    buildid text NOT NULL, kind text NOT NULL, suite text NOT NULL, finishedat timestamptz NOT NULL,
    attempt integer NOT NULL, document text NOT NULL, UNIQUE(scope, runkey)
);
CREATE INDEX IF NOT EXISTS ix_ds_testbuild ON ds.testrun(scope, buildid, kind, suite, finishedat DESC);
INSERT INTO ds.metadata(scope,kind,itemkey,document) VALUES ('','schema','1','{}') ON CONFLICT DO NOTHING;

-- Serialize alert evaluation per application so retries and concurrent writers share one cooldown.
CREATE OR REPLACE FUNCTION ds.ingest(batch_scope text, events jsonb) RETURNS void
LANGUAGE plpgsql SET search_path = pg_catalog AS $ingest$
DECLARE
    request record;
    rule record;
    route_hash bytea;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended('ReSight.Ingest.' || batch_scope, 0));
    FOR request IN
        WITH inserted AS (
            INSERT INTO ds.telemetry(scope,eventkey,kind,service,peer,operation,traceid,spanid,parentid,
                at,durationms,status,failed,level,details,exceptiontype)
            SELECT batch_scope,e."eventKey",e.kind,e.service,e.peer,e.operation,e."traceId",e."spanId",e."parentId",
                e.at,e."durationMs",e.status,e.failed,e.level,e.details,e."exceptionType"
            FROM jsonb_to_recordset(events) AS e("eventKey" uuid,kind text,service text,peer text,operation text,
                "traceId" text,"spanId" text,"parentId" text,at timestamptz,"durationMs" double precision,
                status int,failed boolean,level text,details text,"exceptionType" text)
            ON CONFLICT (eventkey) DO NOTHING RETURNING *
        )
        SELECT * FROM inserted WHERE kind='Request' AND status BETWEEN 400 AND 599 ORDER BY id
    LOOP
        route_hash := sha256(convert_to(request.service || chr(10) || request.operation,'UTF8'));
        FOR rule IN
            SELECT m.itemkey, r.* FROM ds.metadata m
            CROSS JOIN LATERAL jsonb_to_record(m.document::jsonb) AS r(name text,route text,"statusGroup" text,
                threshold int,minutes int,cooldown int,recipients text,enabled boolean)
            WHERE m.scope=batch_scope AND m.kind='rule' AND r.enabled
              AND (r.route='all' OR r.route=request.operation)
              AND (r."statusGroup"='both' OR left(r."statusGroup",1)=(request.status/100)::text)
        LOOP
            IF rule.threshold > 1 AND rule.threshold > (
                SELECT count(*) FROM ds.telemetry WHERE scope=batch_scope AND service=request.service
                    AND kind='Request' AND operation=request.operation AND id<=request.id
                    AND received > request.received - make_interval(mins => rule.minutes)
                    AND status BETWEEN 400 AND 599 AND (rule."statusGroup"='both' OR left(rule."statusGroup",1)=(status/100)::text)
            ) THEN CONTINUE; END IF;
            INSERT INTO ds.alertstate(scope,rulekey,routekey,lastraised)
            VALUES(batch_scope,rule.itemkey,route_hash,request.received)
            ON CONFLICT(scope,rulekey,routekey) DO UPDATE SET lastraised=EXCLUDED.lastraised
                WHERE ds.alertstate.lastraised + make_interval(mins => rule.cooldown) <= EXCLUDED.lastraised;
            IF FOUND THEN
                INSERT INTO ds.emailoutbox(scope,eventkey,rulekey,recipient,subject,body)
                SELECT batch_scope,request.eventkey,rule.itemkey,trim(address),'ReSight alert - ' || rule.name,
                    format('%s returned HTTP %s for %s. Trace %s.',request.service,request.status,request.operation,request.traceid)
                FROM unnest(string_to_array(rule.recipients,',')) AS address;
            END IF;
        END LOOP;
    END LOOP;
END $ingest$;
COMMIT;
