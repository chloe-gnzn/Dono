CREATE OR REPLACE FUNCTION public.generate_blood_request_ref()
RETURNS text
LANGUAGE plpgsql
AS $$
DECLARE
    v_chars constant text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
    v_code text := '';
    v_i integer;
BEGIN
    FOR v_i IN 1..4 LOOP
        v_code := v_code || substr(v_chars, 1 + floor(random() * length(v_chars))::int, 1);
    END LOOP;

    RETURN 'BR-' || extract(year from now())::int::text || '-' || v_code;
END;
$$;

ALTER TABLE public.blood_requests
    ALTER COLUMN public_ref SET DEFAULT public.generate_blood_request_ref();

CREATE OR REPLACE FUNCTION public.enforce_open_request_limit()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_open_count integer;
    v_max_open constant integer := 3;
BEGIN
    IF NEW.status NOT IN ('draft', 'pending_verification', 'approved', 'matching') THEN
        RETURN NEW;
    END IF;

    IF TG_OP = 'UPDATE' AND OLD.status IN ('draft', 'pending_verification', 'approved', 'matching') THEN
        RETURN NEW;
    END IF;

    SELECT count(*)::int
    INTO v_open_count
    FROM public.blood_requests
    WHERE requester_id = NEW.requester_id
      AND id <> NEW.id
      AND status IN ('draft', 'pending_verification', 'approved', 'matching');

    IF v_open_count >= v_max_open THEN
        RAISE EXCEPTION 'Open request limit reached (maximum % active requests per user).', v_max_open;
    END IF;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_blood_requests_open_limit ON public.blood_requests;

CREATE TRIGGER trg_blood_requests_open_limit
    BEFORE INSERT OR UPDATE OF status ON public.blood_requests
    FOR EACH ROW
    EXECUTE FUNCTION public.enforce_open_request_limit();

GRANT SELECT ON public.ph_locations TO anon, authenticated;
GRANT SELECT, INSERT, UPDATE ON public.blood_requests TO authenticated;
GRANT SELECT, INSERT, UPDATE ON public.request_private TO authenticated;
