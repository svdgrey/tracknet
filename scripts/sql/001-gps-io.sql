-- Apply explicitly before enabling Teltonika IO ingestion. No changes to legacy tables.
BEGIN;
CREATE TABLE IF NOT EXISTS public.tracknet_gps_io (
    mobile_id integer NOT NULL,
    time timestamp without time zone NOT NULL,
    source varchar(64) NOT NULL,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    PRIMARY KEY (mobile_id, time, source)
);
-- No FK: legacy vehicle inherits mobile and PostgreSQL FKs do not cover inherited rows.
COMMIT;
