-- Credentials are separate from legacy profiles and permissions. IDs stay unchanged.
CREATE TABLE IF NOT EXISTS public.tracknet_identity_user (
    id integer PRIMARY KEY,
    username varchar(256) NOT NULL,
    normalized_username varchar(256) NOT NULL,
    password_hash text,
    security_stamp text NOT NULL,
    concurrency_stamp text NOT NULL,
    access_failed_count integer NOT NULL DEFAULT 0,
    lockout_end timestamptz,
    keycloak_id text
);
CREATE UNIQUE INDEX IF NOT EXISTS tracknet_identity_username ON public.tracknet_identity_user(normalized_username);
CREATE UNIQUE INDEX IF NOT EXISTS tracknet_identity_keycloak ON public.tracknet_identity_user(keycloak_id) WHERE keycloak_id IS NOT NULL;
