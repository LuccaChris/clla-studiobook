BEGIN;
CREATE TABLE IF NOT EXISTS public.customer_account (
  id uuid PRIMARY KEY,
  username text NOT NULL UNIQUE CHECK (username ~ '^[a-z0-9][a-z0-9_.-]{2,39}$'),
  password_hash text NOT NULL,
  recovery_hash bytea NOT NULL,
  session_version bigint NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS public.customer_favorite (
  account_id uuid REFERENCES public.customer_account(id) ON DELETE CASCADE,
  salon_id text REFERENCES public."BarberShop"(id) ON DELETE CASCADE,
  created_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (account_id,salon_id)
);
ALTER TABLE public.booking ADD COLUMN IF NOT EXISTS customer_account_id uuid REFERENCES public.customer_account(id) ON DELETE SET NULL;
CREATE INDEX IF NOT EXISTS booking_customer_account_history ON public.booking(customer_account_id,starts_at DESC,id DESC)
  WHERE customer_account_id IS NOT NULL;
ALTER TABLE public.customer_account ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.customer_favorite ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON public.customer_account,public.customer_favorite FROM PUBLIC;
DO $customer_permissions$
DECLARE api_role text;
BEGIN
  FOREACH api_role IN ARRAY ARRAY['anon', 'authenticated'] LOOP
    IF EXISTS (SELECT FROM pg_roles WHERE rolname=api_role) THEN
      EXECUTE format('REVOKE ALL ON public.customer_account,public.customer_favorite FROM %I',api_role);
    END IF;
  END LOOP;
END $customer_permissions$;
COMMIT;
