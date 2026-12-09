-- PostgreSQL 17 / psql. Stop collectors before applying; keep a database backup.
-- Preserve the original module ID, vehicle assignment and accept_data flag.
-- Copy the device passport from an unused duplicate, then remove that duplicate.
-- Preview is the default. Example for the confirmed nav.in.ua pair:
-- psql ... -v expected_db=tracknet -v keep_id=5 -v duplicate_id=64
--   -v expected_serial=404426333 -v expected_vehicle=5 -v apply=false -f repair-legacy-module-duplicate.sql
-- Run the same command with apply=true only after reviewing the preview.
\set ON_ERROR_STOP on
\if :{?apply}
\else
  \set apply false
\endif
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
CREATE TEMP TABLE repair_target ON COMMIT DROP AS
SELECT :'expected_db'::text AS expected_db, :'keep_id'::integer AS keep_id,
       :'duplicate_id'::integer AS duplicate_id, :'expected_serial'::text AS serial,
       :'expected_vehicle'::integer AS vehicle_id, :'apply'::boolean AS apply;
-- Same gate as collector registration; no concurrent passport change during checks.
SELECT pg_advisory_xact_lock(174829, 1);
LOCK TABLE public.module IN SHARE ROW EXCLUSIVE MODE;
LOCK TABLE public.mobile IN SHARE MODE;
LOCK TABLE public.vehicle IN SHARE MODE;

DO $repair$
DECLARE
    target record;
    original public.module%ROWTYPE;
    duplicate public.module%ROWTYPE;
    dependency record;
    used boolean;
    queue_name text;
BEGIN
    SELECT * INTO STRICT target FROM repair_target;
    IF current_database() <> target.expected_db OR target.keep_id = target.duplicate_id THEN
        RAISE EXCEPTION 'Wrong database or identical module IDs';
    END IF;
    SELECT * INTO STRICT original FROM public.module WHERE id=target.keep_id;
    SELECT * INTO STRICT duplicate FROM public.module WHERE id=target.duplicate_id;
    IF original.serial_no IS DISTINCT FROM target.serial
        OR duplicate.serial_no IS DISTINCT FROM target.serial
        OR NULLIF(btrim(original.manufacturer), '') IS NOT NULL
        OR NULLIF(btrim(original.device_name), '') IS NOT NULL
        OR NULLIF(btrim(original.imei), '') IS NOT NULL
        OR NULLIF(btrim(duplicate.manufacturer), '') IS NULL
        OR NULLIF(btrim(duplicate.device_name), '') IS NULL THEN
        RAISE EXCEPTION 'Unexpected passport; inspect both records before repair';
    END IF;
    IF (SELECT count(*) FROM public.module WHERE serial_no=target.serial) <> 2
        OR EXISTS (SELECT 1 FROM public.module WHERE id<>duplicate.id
                   AND NULLIF(btrim(duplicate.imei),'') IS NOT NULL AND imei=duplicate.imei) THEN
        RAISE EXCEPTION 'Other serial or IMEI matches exist; automatic repair refused';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM public.vehicle WHERE id=target.vehicle_id AND module_id=original.id)
        OR (SELECT count(*) FROM public.vehicle WHERE module_id=original.id) <> 1 THEN
        RAISE EXCEPTION 'Original vehicle assignment changed';
    END IF;

    -- Reject all known ID references, including unconstrained module_id columns
    -- (fuel calibration) and foreign keys with a different column name. Never CASCADE.
    FOR dependency IN
        SELECT DISTINCT n.nspname AS schema_name,c.relname AS table_name,a.attname AS column_name
        FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
        JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped
        WHERE c.relkind IN ('r','p') AND n.nspname NOT LIKE 'pg_%'
          AND n.nspname <> 'information_schema'
          AND (a.attname='module_id' OR EXISTS (
              SELECT 1 FROM pg_constraint fk
              CROSS JOIN LATERAL unnest(fk.conkey,fk.confkey) AS k(local_key,remote_key)
              JOIN pg_attribute remote ON remote.attrelid=fk.confrelid AND remote.attnum=k.remote_key
              WHERE fk.contype='f' AND fk.conrelid=c.oid AND fk.confrelid='public.module'::regclass
                AND k.local_key=a.attnum AND remote.attname='id'))
    LOOP
        EXECUTE format('SELECT EXISTS (SELECT 1 FROM %I.%I WHERE %I=$1)',
                       dependency.schema_name,dependency.table_name,dependency.column_name)
            INTO used USING duplicate.id;
        IF used THEN
            RAISE EXCEPTION 'Duplicate referenced by %.%.%; repair refused',
                dependency.schema_name,dependency.table_name,dependency.column_name;
        END IF;
    END LOOP;
    -- Messaging uses textual device keys rather than a foreign key to module.
    FOREACH queue_name IN ARRAY ARRAY['tracknet_device_inbox','tracknet_device_outbox'] LOOP
        IF to_regclass('public.' || queue_name) IS NOT NULL THEN
            EXECUTE format('SELECT EXISTS (SELECT 1 FROM public.%I WHERE device_id LIKE $1)', queue_name)
                INTO used USING '%/module/' || duplicate.id::text;
            IF used THEN
                RAISE EXCEPTION 'Duplicate has messages in %; inspect messages before repair',queue_name;
            END IF;
        END IF;
    END LOOP;
    RAISE NOTICE 'Keep module %, vehicle %, serial %; copy passport from module %; apply=%',
        original.id,target.vehicle_id,target.serial,duplicate.id,target.apply;
    IF target.apply THEN
        UPDATE public.module SET manufacturer=duplicate.manufacturer,device_name=duplicate.device_name,
            imei=duplicate.imei,version=duplicate.version WHERE id=original.id;
        DELETE FROM public.module WHERE id=duplicate.id;
    END IF;
END
$repair$;

SELECT m.id AS module_id,m.serial_no,NULLIF(btrim(m.imei),'') IS NOT NULL AS has_imei,
       m.manufacturer,m.device_name,m.version,m.accept_data,v.id AS vehicle_id,v.name AS vehicle_name
FROM public.module m LEFT JOIN public.vehicle v ON v.module_id=m.id
WHERE m.id IN (SELECT keep_id FROM repair_target UNION ALL SELECT duplicate_id FROM repair_target)
ORDER BY m.id,v.id;
COMMIT;
