-- PostgreSQL 9.5+: run using psql, not an application migration.
-- Preview: psql -X -U postgres -d tracknet -v expected_db=tracknet -v apply=false -f cleanup-gps-before-2026.sql
-- Delete:  psql -X -U postgres -d tracknet -v expected_db=tracknet -v apply=true  -f cleanup-gps-before-2026.sql
-- Requires a current backup. Only public.position and its monthly child tables are affected.
-- Sensor IO, report files, vehicle metadata and all other tables remain unchanged.
-- Drops old monthly tables WITH their indexes and their INSERT routing rules.
-- Uses the existing public.drop_period_position_table(date) function.
-- No CASCADE. Unexpected dependencies abort the whole transaction.
-- Stop GPS writers during cleanup. Late old packets may subsequently enter the parent table.
\set ON_ERROR_STOP on
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '5min';
SELECT set_config('tracknet.cleanup_expected_db', :'expected_db', true);
SELECT set_config('tracknet.cleanup_apply', :'apply', true);

DO $cleanup$
DECLARE
    target record;
    routing record;
    command text;
    month_start date;
    routing_count integer;
    latest timestamp;
    apply_changes boolean := current_setting('tracknet.cleanup_apply')::boolean;
    table_count integer := 0;
    total_bytes bigint := 0;
    cutoff constant timestamp := TIMESTAMP '2026-01-01 00:00:00';
BEGIN
    IF current_database() <> current_setting('tracknet.cleanup_expected_db') THEN
        RAISE EXCEPTION 'Wrong database: %', current_database();
    END IF;
    IF to_regprocedure('public.drop_period_position_table(date)') IS NULL THEN
        RAISE EXCEPTION 'Missing public.drop_period_position_table(date). No manual DROP fallback.';
    END IF;

    IF apply_changes THEN
        LOCK TABLE ONLY public.position IN ACCESS EXCLUSIVE MODE;
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_inherits i JOIN pg_class c ON c.oid=i.inhrelid
        WHERE i.inhparent='public.position'::regclass
          AND c.relname !~ '^position_y[0-9]{4}m([1-9]|1[012])$'
    ) THEN
        RAISE EXCEPTION 'Unexpected position child table names. Inspect this database before cleanup.';
    END IF;

    FOR target IN
        SELECT c.oid, n.nspname, c.relname
        FROM pg_inherits i
        JOIN pg_class c ON c.oid=i.inhrelid
        JOIN pg_namespace n ON n.oid=c.relnamespace
        WHERE i.inhparent='public.position'::regclass
          AND substring(c.relname FROM '^position_y([0-9]{4})m')::integer < 2026
        ORDER BY substring(c.relname FROM '^position_y([0-9]{4})m')::integer,
                 substring(c.relname FROM 'm([0-9]+)$')::integer
    LOOP
        IF target.nspname <> 'public' THEN
            RAISE EXCEPTION 'Unexpected schema for %: %',target.relname,target.nspname;
        END IF;
        month_start := make_date(
            substring(target.relname FROM '^position_y([0-9]{4})m')::integer,
            substring(target.relname FROM 'm([0-9]+)$')::integer,1);
        -- ONLY prevents any nested descendant from being cleared implicitly.
        -- The lock protects the boundary check from concurrent inserts.
        IF apply_changes THEN
            EXECUTE format('LOCK TABLE ONLY %I.%I IN ACCESS EXCLUSIVE MODE', target.nspname, target.relname);
        END IF;
        IF EXISTS (SELECT 1 FROM pg_inherits WHERE inhparent=target.oid) THEN
            RAISE EXCEPTION 'Unexpected descendants of %', target.relname;
        END IF;
        IF NOT EXISTS (
            SELECT 1 FROM pg_attribute
            WHERE attrelid=target.oid AND attname='time' AND attnotnull AND NOT attisdropped
        ) THEN
            RAISE EXCEPTION 'Nullable/missing time in %: manual review required', target.relname;
        END IF;
        EXECUTE format('SELECT max(time) FROM ONLY %I.%I', target.nspname, target.relname) INTO latest;
        IF latest >= cutoff THEN
            RAISE EXCEPTION 'Refusing to drop %: contains time % (2026 or later)', target.relname, latest;
        END IF;
        table_count := table_count + 1;
        total_bytes := total_bytes + pg_total_relation_size(target.oid);
        RAISE NOTICE '%: %, size=%, latest=%', CASE WHEN apply_changes THEN 'APPLY' ELSE 'PREVIEW' END,
            target.relname, pg_size_pretty(pg_total_relation_size(target.oid)), latest;
        routing_count := 0;
        FOR routing IN
            SELECT DISTINCT r.oid,r.rulename,r.ev_class,r.ev_type,r.is_instead
            FROM pg_depend d JOIN pg_rewrite r ON r.oid=d.objid
            WHERE d.classid='pg_rewrite'::regclass AND d.refclassid='pg_class'::regclass
              AND d.refobjid=target.oid
        LOOP
            IF routing.ev_class <> 'public.position'::regclass
                OR routing.ev_type <> '3' OR NOT routing.is_instead
                OR routing.rulename <> replace(target.relname,'position_y','position_insert_y')
                OR EXISTS (
                    SELECT 1 FROM pg_depend d
                    WHERE d.classid='pg_rewrite'::regclass AND d.objid=routing.oid
                      AND d.refclassid='pg_class'::regclass
                      AND d.refobjid NOT IN (target.oid,'public.position'::regclass)
                ) THEN
                RAISE EXCEPTION 'Unexpected dependent rule/view % on table %. Manual review required.', routing.rulename, target.relname;
            END IF;
            routing_count := routing_count + 1;
            RAISE NOTICE 'Routing rule: %',routing.rulename;
        END LOOP;
        IF routing_count <> 1 THEN
            RAISE EXCEPTION 'Expected exactly one INSERT routing rule for %, found %',target.relname,routing_count;
        END IF;
        command := format('SELECT public.drop_period_position_table(DATE %L)',to_char(month_start,'YYYY-MM-DD'));
        RAISE NOTICE '%;',command;
        IF apply_changes THEN EXECUTE command; END IF;
    END LOOP;
    IF table_count=0 THEN
        RAISE EXCEPTION 'No old monthly tables found. Check database and schema.';
    END IF;

    RAISE NOTICE 'DELETE FROM ONLY public.position WHERE time < TIMESTAMP ''2026-01-01 00:00:00'';';
    IF apply_changes THEN
        DELETE FROM ONLY public.position WHERE time < cutoff;
    END IF;
    RAISE NOTICE 'Monthly tables: %, original size: %, applied: %', table_count, pg_size_pretty(total_bytes), apply_changes;
END
$cleanup$;
COMMIT;
