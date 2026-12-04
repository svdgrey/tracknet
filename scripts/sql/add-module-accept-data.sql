-- Existing modules continue accepting data by default.
BEGIN;
ALTER TABLE public.module ADD COLUMN IF NOT EXISTS accept_data boolean NOT NULL DEFAULT true;
COMMIT;
