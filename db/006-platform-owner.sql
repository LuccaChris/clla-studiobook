BEGIN;
ALTER TABLE public."BarberShop"
    ADD COLUMN IF NOT EXISTS platform_active boolean NOT NULL DEFAULT true,
    ADD COLUMN IF NOT EXISTS platform_client_name text NOT NULL DEFAULT '';
ALTER TABLE public.salon_admin
    ADD COLUMN IF NOT EXISTS access_level text NOT NULL DEFAULT 'full'
        CHECK (access_level IN ('full','agenda_read')),
    ADD COLUMN IF NOT EXISTS account_enabled boolean NOT NULL DEFAULT true,
    ADD COLUMN IF NOT EXISTS session_version bigint NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS temporary_until timestamptz;
COMMIT;
