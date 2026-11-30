CREATE OR REPLACE FUNCTION public.get_requester_request_stats(p_request_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_is_owner boolean;
    v_notified integer := 0;
    v_accepted integer := 0;
    v_decision text;
    v_reason text;
    v_reviewed_at timestamptz;
BEGIN
    SELECT EXISTS (
        SELECT 1
        FROM public.blood_requests r
        WHERE r.id = p_request_id
          AND r.requester_id = auth.uid()
    )
    INTO v_is_owner;

    IF NOT COALESCE(v_is_owner, false) THEN
        RAISE EXCEPTION 'Access denied for request stats.';
    END IF;

    SELECT
        count(*)::int,
        count(*) FILTER (WHERE dm.status IN ('accepted', 'fulfilled'))::int
    INTO v_notified, v_accepted
    FROM public.donor_matches dm
    WHERE dm.request_id = p_request_id;

    SELECT
        mr.decision::text,
        mr.reason,
        mr.reviewed_at
    INTO v_decision, v_reason, v_reviewed_at
    FROM public.moderation_reviews mr
    WHERE mr.request_id = p_request_id
    ORDER BY mr.reviewed_at DESC
    LIMIT 1;

    RETURN jsonb_build_object(
        'donors_notified_count', COALESCE(v_notified, 0),
        'donors_accepted_count', COALESCE(v_accepted, 0),
        'latest_decision', v_decision,
        'latest_reason', v_reason,
        'latest_reviewed_at', v_reviewed_at
    );
END;
$$;

REVOKE ALL ON FUNCTION public.get_requester_request_stats(uuid) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.get_requester_request_stats(uuid) TO authenticated;

CREATE OR REPLACE FUNCTION public.guard_requester_status_transition()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
BEGIN
    IF auth.role() = 'service_role' OR public.is_moderator_or_admin() THEN
        RETURN NEW;
    END IF;

    IF NEW.requester_id IS DISTINCT FROM OLD.requester_id THEN
        RAISE EXCEPTION 'Cannot change request owner.';
    END IF;

    IF NEW.status IS DISTINCT FROM OLD.status THEN
        IF OLD.status = 'draft' AND NEW.status IN ('pending_verification', 'cancelled') THEN
            RETURN NEW;
        ELSIF OLD.status = 'pending_verification' AND NEW.status = 'cancelled' THEN
            RETURN NEW;
        ELSIF OLD.status IN ('approved', 'matching') AND NEW.status = 'fulfilled' THEN
            RETURN NEW;
        ELSIF OLD.status = 'fulfilled' AND NEW.status = 'matching' AND NEW.units_needed > OLD.units_needed THEN
            RETURN NEW;
        ELSE
            RAISE EXCEPTION 'Invalid status transition from % to %.', OLD.status, NEW.status;
        END IF;
    END IF;

    IF OLD.status NOT IN ('draft', 'pending_verification') THEN
        IF NEW.blood_type_needed IS DISTINCT FROM OLD.blood_type_needed
           OR NEW.component IS DISTINCT FROM OLD.component
           OR NEW.hospital_name IS DISTINCT FROM OLD.hospital_name
           OR NEW.city IS DISTINCT FROM OLD.city
           OR NEW.province IS DISTINCT FROM OLD.province
           OR NEW.urgency IS DISTINCT FROM OLD.urgency
           OR NEW.needed_by IS DISTINCT FROM OLD.needed_by THEN
            RAISE EXCEPTION 'Core request details can only be edited while draft or pending verification.';
        END IF;
    END IF;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_blood_requests_requester_guard ON public.blood_requests;

CREATE TRIGGER trg_blood_requests_requester_guard
    BEFORE UPDATE ON public.blood_requests
    FOR EACH ROW
    EXECUTE FUNCTION public.guard_requester_status_transition();
