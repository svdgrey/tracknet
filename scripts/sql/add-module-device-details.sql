-- Additive migration: apply before deploying module manufacturer/device editing.
BEGIN;
ALTER TABLE public.module ADD COLUMN IF NOT EXISTS manufacturer varchar(200);
ALTER TABLE public.module ADD COLUMN IF NOT EXISTS device_name varchar(200);
COMMIT;
