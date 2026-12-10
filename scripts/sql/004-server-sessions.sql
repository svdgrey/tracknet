CREATE TABLE IF NOT EXISTS public.tracknet_auth_session (
    key_hash text PRIMARY KEY,
    ticket bytea NOT NULL,
    expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IF NOT EXISTS tracknet_auth_session_expiry
    ON public.tracknet_auth_session(expires_at);
CREATE TABLE IF NOT EXISTS public.tracknet_data_protection_key (
    id bigserial PRIMARY KEY,
    friendly_name text NOT NULL,
    xml text NOT NULL
);
