CREATE TABLE IF NOT EXISTS public.tracknet_device_outbox (
    id uuid PRIMARY KEY,
    device_id text NOT NULL,
    payload jsonb NOT NULL,
    state text NOT NULL CHECK (state IN ('Queued','Sending','Completed','Failed','Unknown','Expired')),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    expires_at timestamptz NOT NULL,
    attempts integer NOT NULL DEFAULT 0,
    lease_token uuid,
    lease_until timestamptz,
    error_code text,
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IF NOT EXISTS tracknet_device_outbox_pending
    ON public.tracknet_device_outbox(device_id, created_at, id) WHERE state IN ('Queued','Sending');
CREATE TABLE IF NOT EXISTS public.tracknet_device_inbox (
    id uuid PRIMARY KEY,
    device_id text NOT NULL,
    payload jsonb NOT NULL,
    received_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    processed_at timestamptz,
    lease_token uuid,
    lease_until timestamptz
);
CREATE INDEX IF NOT EXISTS tracknet_device_inbox_pending
    ON public.tracknet_device_inbox(received_at, id) WHERE processed_at IS NULL;
CREATE INDEX IF NOT EXISTS tracknet_device_inbox_vehicle
    ON public.tracknet_device_inbox((payload->'messages'->0->'data'->>'vehicleId'))
    WHERE payload->'messages'->0->>'code' = 'gps.position';
