CREATE TABLE IF NOT EXISTS public.tracknet_integration_key (
    id uuid PRIMARY KEY,
    actor_id integer GENERATED ALWAYS AS IDENTITY (START WITH -1 INCREMENT BY -1 MAXVALUE -1) UNIQUE,
    rights text NOT NULL,
    vehicle_group_ids integer[] NOT NULL DEFAULT '{}',
    revision integer NOT NULL DEFAULT 1,
    name varchar(100) NOT NULL,
    key_hash bytea NOT NULL UNIQUE CHECK (octet_length(key_hash) = 32),
    read_only boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    last_used_at timestamptz,
    revoked_at timestamptz,
    CHECK (expires_at > created_at)
);
-- Report ownership and edit tokens use integer actor IDs. Reserve negatives for integrations.
DO $$ BEGIN
    IF to_regclass('public.principal') IS NOT NULL THEN
        ALTER TABLE public.principal ADD CONSTRAINT tracknet_principal_nonnegative CHECK (id >= 0);
    END IF;
END $$;
