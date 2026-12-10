CREATE TABLE IF NOT EXISTS public.report_job (
 id uuid PRIMARY KEY, owner_id integer NOT NULL, request jsonb NOT NULL, fingerprint text NOT NULL,
 status text NOT NULL DEFAULT 'queued' CHECK (status IN ('queued','running','ready','cancelled','failed')),
 created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 completed integer NOT NULL DEFAULT 0, total integer NOT NULL, stage text NOT NULL DEFAULT 'queued',
 error text, worker uuid, lease_until timestamptz, file bytea, file_name text,
 CHECK (status <> 'ready' OR file IS NOT NULL)
);
CREATE INDEX IF NOT EXISTS report_job_owner_created ON public.report_job(owner_id,created_at DESC);
CREATE INDEX IF NOT EXISTS report_job_pending ON public.report_job(created_at) WHERE status IN ('queued','running');
CREATE TABLE IF NOT EXISTS public.report_part (
 job_id uuid NOT NULL REFERENCES public.report_job(id) ON DELETE CASCADE,
 vehicle_id integer NOT NULL, data jsonb NOT NULL, PRIMARY KEY(job_id,vehicle_id)
);
