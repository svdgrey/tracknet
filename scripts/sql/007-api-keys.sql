CREATE TABLE IF NOT EXISTS public.tracknet_api_key (
    id uuid PRIMARY KEY,
    user_id integer NOT NULL REFERENCES public.tracknet_identity_user(id) ON DELETE CASCADE,
    name varchar(100) NOT NULL,
    key_hash bytea NOT NULL UNIQUE CHECK (octet_length(key_hash) = 32),
    read_only boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    last_used_at timestamptz,
    revoked_at timestamptz,
    CHECK (expires_at > created_at)
);
CREATE INDEX IF NOT EXISTS tracknet_api_key_user ON public.tracknet_api_key(user_id, created_at DESC);
