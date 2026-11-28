BEGIN;
CREATE TABLE IF NOT EXISTS public.tracknet_fuel_calibration (
    mobile_id integer PRIMARY KEY,
    module_id integer,
    version uuid NOT NULL,
    curves jsonb NOT NULL CHECK (jsonb_typeof(curves) = 'array')
);
COMMIT;
