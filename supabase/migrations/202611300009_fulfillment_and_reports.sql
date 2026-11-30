-- Phase 7: Fulfillment tracking, donor/requester/moderator confirmation,
-- moderator overrides, and no-show / fake request reporting.

ALTER TABLE public.donor_matches
    ADD COLUMN IF NOT EXISTS donor_marked_donated_at timestamptz,
    ADD COLUMN IF NOT EXISTS confirmed_by uuid REFERENCES public.profiles(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS confirmed_at timestamptz,
    ADD COLUMN IF NOT EXISTS units_credited integer NOT NULL DEFAULT 1 CHECK (units_credited > 0),
    ADD COLUMN IF NOT EXISTS report_flag text,
    ADD COLUMN IF NOT EXISTS report_reason text,
    ADD COLUMN IF NOT EXISTS reported_by uuid REFERENCES public.profiles(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS reported_at timestamptz;

CREATE TABLE IF NOT EXISTS public.abuse_reports (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    request_id uuid NOT NULL REFERENCES public.blood_requests(id) ON DELETE CASCADE,
    match_id uuid REFERENCES public.donor_matches(id) ON DELETE SET NULL,
    reporter_id uuid NOT NULL REFERENCES public.profiles(id) ON DELETE CASCADE,
    reporter_role public.user_role NOT NULL,
    report_type text NOT NULL CHECK (report_type IN ('no_show', 'fake_request', 'other')),
    reason text NOT NULL,
    status text NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'reviewed', 'dismissed')),
    resolved_by uuid REFERENCES public.profiles(id) ON DELETE SET NULL,
    resolved_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS idx_abuse_reports_request_status
    ON public.abuse_reports (request_id, status, created_at DESC);

ALTER TABLE public.abuse_reports ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS abuse_reports_select_own_or_mod ON public.abuse_reports;
CREATE POLICY abuse_reports_select_own_or_mod
    ON public.abuse_reports
    FOR SELECT
    TO authenticated
    USING (reporter_id = auth.uid() OR public.is_moderator_or_admin());

DROP POLICY IF EXISTS abuse_reports_insert_own ON public.abuse_reports;
CREATE POLICY abuse_reports_insert_own
    ON public.abuse_reports
    FOR INSERT
    TO authenticated
    WITH CHECK (reporter_id = auth.uid());

DROP POLICY IF EXISTS abuse_reports_update_mod ON public.abuse_reports;
CREATE POLICY abuse_reports_update_mod
    ON public.abuse_reports
    FOR UPDATE
    TO authenticated
    USING (public.is_moderator_or_admin())
    WITH CHECK (public.is_moderator_or_admin());

GRANT SELECT, INSERT, UPDATE ON public.abuse_reports TO authenticated;

-- Extend donor_matched_requests_view preserving existing columns in order
CREATE OR REPLACE VIEW public.donor_matched_requests_view
WITH (security_invoker = false)
AS
SELECT
    dm.id AS match_id,
    dm.request_id,
    dm.donor_id,
    dm.status AS match_status,
    dm.notified_at,
    dm.responded_at,
    br.public_ref,
    br.blood_type_needed,
    br.component,
    br.units_needed,
    br.units_fulfilled,
    br.hospital_name,
    br.city,
    br.province,
    br.urgency,
    br.needed_by,
    br.status AS request_status,
    br.created_at AS request_created_at,
    dm.donor_marked_donated_at,
    dm.confirmed_at,
    dm.units_credited,
    dm.report_flag
FROM public.donor_matches dm
INNER JOIN public.blood_requests br
    ON br.id = dm.request_id
WHERE dm.donor_id = auth.uid();

REVOKE ALL ON public.donor_matched_requests_view FROM PUBLIC, anon;
GRANT SELECT ON public.donor_matched_requests_view TO authenticated;

-- Allow SECURITY DEFINER fulfillment RPCs to bypass requester-only transition restrictions safely
CREATE OR REPLACE FUNCTION public.guard_requester_status_transition()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
BEGIN
    IF auth.role() = 'service_role'
       OR public.is_moderator_or_admin()
       OR current_setting('bloodmatch.internal_rpc', true) = 'on' THEN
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

-- Include pending confirmation count in requester stats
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
    v_pending_confirm integer := 0;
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
        count(*) FILTER (WHERE dm.status IN ('accepted', 'fulfilled'))::int,
        count(*) FILTER (WHERE dm.status = 'accepted' AND dm.donor_marked_donated_at IS NOT NULL)::int
    INTO v_notified, v_accepted, v_pending_confirm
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
        'pending_confirmation_count', COALESCE(v_pending_confirm, 0),
        'latest_decision', v_decision,
        'latest_reason', v_reason,
        'latest_reviewed_at', v_reviewed_at
    );
END;
$$;

-- 1) Donor marks "I donated" on an accepted match
CREATE OR REPLACE FUNCTION public.donor_mark_donated(p_request_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_donor_id uuid := auth.uid();
    v_match public.donor_matches%ROWTYPE;
    v_req public.blood_requests%ROWTYPE;
BEGIN
    IF v_donor_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Authentication required.');
    END IF;

    SELECT * INTO v_match
    FROM public.donor_matches dm
    WHERE dm.request_id = p_request_id
      AND dm.donor_id = v_donor_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'No match record found for your account.');
    END IF;

    IF v_match.status = 'fulfilled' THEN
        RETURN jsonb_build_object('ok', true, 'already_confirmed', true);
    END IF;

    IF v_match.status <> 'accepted' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Accept the match before marking that you have donated.');
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests br
    WHERE br.id = p_request_id;

    IF NOT FOUND OR v_req.status NOT IN ('approved', 'matching', 'fulfilled') THEN
        RETURN jsonb_build_object('ok', false, 'error', 'This blood request is no longer active.');
    END IF;

    IF v_match.donor_marked_donated_at IS NOT NULL THEN
        RETURN jsonb_build_object('ok', true, 'donor_marked_donated_at', v_match.donor_marked_donated_at);
    END IF;

    UPDATE public.donor_matches
    SET donor_marked_donated_at = now()
    WHERE id = v_match.id;

    INSERT INTO public.notifications_outbox (user_id, channel, payload, status, next_attempt_at)
    VALUES (
        v_req.requester_id,
        'email',
        jsonb_build_object(
            'template', 'donor_marked_donated',
            'request_id', v_req.id,
            'public_ref', v_req.public_ref,
            'hospital_name', v_req.hospital_name,
            'blood_type_needed', v_req.blood_type_needed::text,
            'component', v_req.component::text
        ),
        'pending',
        now()
    );

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        v_donor_id,
        'donor_marked_donated',
        'donor_matches',
        v_match.id,
        jsonb_build_object('request_id', p_request_id, 'public_ref', v_req.public_ref)
    );

    RETURN jsonb_build_object('ok', true, 'donor_marked_donated_at', now());
END;
$$;

-- 2) Requester or Moderator confirms a donation
CREATE OR REPLACE FUNCTION public.confirm_donor_fulfillment(
    p_match_id uuid,
    p_units integer DEFAULT 1
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_actor uuid := auth.uid();
    v_is_mod boolean := public.is_moderator_or_admin();
    v_match public.donor_matches%ROWTYPE;
    v_req public.blood_requests%ROWTYPE;
    v_new_fulfilled integer;
    v_new_status public.request_status;
    v_units integer := GREATEST(1, LEAST(COALESCE(p_units, 1), 5));
BEGIN
    IF v_actor IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Authentication required.');
    END IF;

    SELECT * INTO v_match
    FROM public.donor_matches dm
    WHERE dm.id = p_match_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Match record not found.');
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests br
    WHERE br.id = v_match.request_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Blood request not found.');
    END IF;

    IF NOT (v_req.requester_id = v_actor OR v_is_mod) THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Only the requester or a moderator can confirm donations.');
    END IF;

    IF v_match.status = 'fulfilled' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'This donation has already been confirmed.');
    END IF;

    IF v_match.status <> 'accepted' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Only accepted donor matches can be confirmed as donated.');
    END IF;

    IF NOT v_is_mod AND v_req.status NOT IN ('approved', 'matching') THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Only approved or matching requests can receive requester confirmations.');
    END IF;

    PERFORM set_config('bloodmatch.internal_rpc', 'on', true);

    UPDATE public.donor_matches
    SET status = 'fulfilled',
        donor_marked_donated_at = COALESCE(donor_marked_donated_at, now()),
        confirmed_by = v_actor,
        confirmed_at = now(),
        units_credited = v_units
    WHERE id = p_match_id;

    v_new_fulfilled := LEAST(v_req.units_needed, v_req.units_fulfilled + v_units);
    v_new_status := CASE
        WHEN v_new_fulfilled >= v_req.units_needed THEN 'fulfilled'::public.request_status
        ELSE v_req.status
    END;

    UPDATE public.blood_requests
    SET units_fulfilled = v_new_fulfilled,
        status = v_new_status
    WHERE id = v_req.id;

    UPDATE public.donor_profiles
    SET last_donation_date = CURRENT_DATE
    WHERE user_id = v_match.donor_id
      AND (last_donation_date IS NULL OR last_donation_date < CURRENT_DATE);

    INSERT INTO public.notifications_outbox (user_id, channel, payload, status, next_attempt_at)
    VALUES (
        v_match.donor_id,
        'email',
        jsonb_build_object(
            'template', 'donation_confirmed',
            'request_id', v_req.id,
            'public_ref', v_req.public_ref,
            'hospital_name', v_req.hospital_name,
            'units_credited', v_units,
            'next_eligible_date', (CURRENT_DATE + 56)::text
        ),
        'pending',
        now()
    );

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        v_actor,
        'donation_confirmed',
        'donor_matches',
        p_match_id,
        jsonb_build_object(
            'request_id', v_req.id,
            'public_ref', v_req.public_ref,
            'units_credited', v_units,
            'units_fulfilled', v_new_fulfilled,
            'units_needed', v_req.units_needed,
            'new_request_status', v_new_status::text,
            'confirmed_by_moderator', v_is_mod
        )
    );

    RETURN jsonb_build_object(
        'ok', true,
        'match_id', p_match_id,
        'request_id', v_req.id,
        'units_fulfilled', v_new_fulfilled,
        'units_needed', v_req.units_needed,
        'request_status', v_new_status::text
    );
END;
$$;

-- 3) Anonymized fulfillment claims list for requester; detailed donor label for moderators
CREATE OR REPLACE FUNCTION public.get_request_fulfillment_claims(p_request_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_actor uuid := auth.uid();
    v_is_mod boolean := public.is_moderator_or_admin();
    v_is_owner boolean := false;
    v_items jsonb;
BEGIN
    IF v_actor IS NULL THEN
        RAISE EXCEPTION 'Authentication required.';
    END IF;

    SELECT EXISTS (
        SELECT 1 FROM public.blood_requests r
        WHERE r.id = p_request_id AND r.requester_id = v_actor
    )
    INTO v_is_owner;

    IF NOT (v_is_owner OR v_is_mod) THEN
        RAISE EXCEPTION 'Access denied for fulfillment claims.';
    END IF;

    SELECT COALESCE(
        jsonb_agg(
            jsonb_build_object(
                'match_id', dm.id,
                'status', dm.status::text,
                'donor_label', CASE
                    WHEN v_is_mod THEN COALESCE(NULLIF(p.full_name, ''), 'Donor') || ' (' || COALESCE(dp.blood_type::text, '?') || ')'
                    ELSE 'Matched Donor #' || dm.seq_num::text
                END,
                'donor_id', CASE WHEN v_is_mod THEN dm.donor_id ELSE NULL END,
                'notified_at', dm.notified_at,
                'responded_at', dm.responded_at,
                'donor_marked_donated_at', dm.donor_marked_donated_at,
                'confirmed_at', dm.confirmed_at,
                'units_credited', dm.units_credited,
                'report_flag', dm.report_flag,
                'report_reason', CASE WHEN v_is_mod OR dm.reported_by = v_actor THEN dm.report_reason ELSE NULL END
            )
            ORDER BY
                (dm.status = 'accepted' AND dm.donor_marked_donated_at IS NOT NULL) DESC,
                (dm.status = 'accepted') DESC,
                COALESCE(dm.donor_marked_donated_at, dm.responded_at, dm.notified_at) DESC
        ),
        '[]'::jsonb
    )
    INTO v_items
    FROM (
        SELECT m.*, row_number() OVER (ORDER BY m.notified_at ASC, m.id ASC) AS seq_num
        FROM public.donor_matches m
        WHERE m.request_id = p_request_id
          AND (m.status IN ('accepted', 'fulfilled') OR m.report_flag IS NOT NULL)
    ) dm
    LEFT JOIN public.profiles p ON p.id = dm.donor_id
    LEFT JOIN public.donor_profiles dp ON dp.user_id = dm.donor_id;

    RETURN v_items;
END;
$$;

-- 4) Moderator fulfillment override
CREATE OR REPLACE FUNCTION public.moderator_override_fulfillment(
    p_request_id uuid,
    p_units_fulfilled integer,
    p_new_status public.request_status,
    p_reason text
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_actor uuid := auth.uid();
    v_req public.blood_requests%ROWTYPE;
    v_clean_reason text := trim(COALESCE(p_reason, ''));
    v_units integer;
BEGIN
    IF NOT public.is_moderator_or_admin() THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Moderator or admin role required.');
    END IF;

    IF v_clean_reason = '' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'A reason is required for a moderator override.');
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Request not found.');
    END IF;

    v_units := GREATEST(0, LEAST(COALESCE(p_units_fulfilled, v_req.units_fulfilled), v_req.units_needed));

    IF p_new_status = 'fulfilled' AND v_units < v_req.units_needed THEN
        v_units := v_req.units_needed;
    END IF;

    PERFORM set_config('bloodmatch.internal_rpc', 'on', true);

    UPDATE public.blood_requests
    SET units_fulfilled = v_units,
        status = p_new_status
    WHERE id = p_request_id;

    INSERT INTO public.notifications_outbox (user_id, channel, payload, status, next_attempt_at)
    VALUES (
        v_req.requester_id,
        'email',
        jsonb_build_object(
            'template', 'request_override_update',
            'request_id', v_req.id,
            'public_ref', v_req.public_ref,
            'new_status', p_new_status::text,
            'units_fulfilled', v_units,
            'units_needed', v_req.units_needed,
            'reason', v_clean_reason
        ),
        'pending',
        now()
    );

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        v_actor,
        'moderator_fulfillment_override',
        'blood_requests',
        p_request_id,
        jsonb_build_object(
            'public_ref', v_req.public_ref,
            'old_status', v_req.status::text,
            'new_status', p_new_status::text,
            'old_units_fulfilled', v_req.units_fulfilled,
            'new_units_fulfilled', v_units,
            'reason', v_clean_reason
        )
    );

    RETURN jsonb_build_object(
        'ok', true,
        'units_fulfilled', v_units,
        'request_status', p_new_status::text
    );
END;
$$;

-- 5) Report no-show or fake request
CREATE OR REPLACE FUNCTION public.report_match_issue(
    p_request_id uuid,
    p_match_id uuid DEFAULT NULL,
    p_report_type text DEFAULT 'no_show',
    p_reason text DEFAULT ''
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_actor uuid := auth.uid();
    v_is_mod boolean := public.is_moderator_or_admin();
    v_type text := lower(trim(COALESCE(p_report_type, '')));
    v_reason text := trim(COALESCE(p_reason, ''));
    v_req public.blood_requests%ROWTYPE;
    v_match public.donor_matches%ROWTYPE;
    v_actor_role public.user_role;
    v_is_matched_donor boolean := false;
    v_report_id uuid;
BEGIN
    IF v_actor IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Authentication required.');
    END IF;

    IF v_type NOT IN ('no_show', 'fake_request', 'other') THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Invalid report type.');
    END IF;

    IF char_length(v_reason) < 5 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Please describe the issue (at least 5 characters).');
    END IF;

    SELECT * INTO v_req FROM public.blood_requests WHERE id = p_request_id;
    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Blood request not found.');
    END IF;

    SELECT role INTO v_actor_role FROM public.profiles WHERE id = v_actor;
    v_actor_role := COALESCE(v_actor_role, 'requester'::public.user_role);

    IF p_match_id IS NOT NULL THEN
        SELECT * INTO v_match
        FROM public.donor_matches
        WHERE id = p_match_id AND request_id = p_request_id
        FOR UPDATE;

        IF NOT FOUND THEN
            RETURN jsonb_build_object('ok', false, 'error', 'Match record not found for this request.');
        END IF;
    END IF;

    SELECT EXISTS (
        SELECT 1 FROM public.donor_matches dm
        WHERE dm.request_id = p_request_id AND dm.donor_id = v_actor
    )
    INTO v_is_matched_donor;

    IF NOT (v_is_mod OR v_req.requester_id = v_actor OR v_is_matched_donor) THEN
        RETURN jsonb_build_object('ok', false, 'error', 'You are not authorized to report on this request.');
    END IF;

    IF v_type = 'no_show' AND p_match_id IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Select a donor match to report a no-show.');
    END IF;

    INSERT INTO public.abuse_reports (
        request_id, match_id, reporter_id, reporter_role, report_type, reason
    )
    VALUES (
        p_request_id, p_match_id, v_actor, v_actor_role, v_type, v_reason
    )
    RETURNING id INTO v_report_id;

    IF p_match_id IS NOT NULL THEN
        UPDATE public.donor_matches
        SET report_flag = v_type,
            report_reason = v_reason,
            reported_by = v_actor,
            reported_at = now(),
            status = CASE
                WHEN v_type = 'no_show' AND status IN ('notified', 'accepted') THEN 'declined'::public.match_status
                ELSE status
            END
        WHERE id = p_match_id;
    END IF;

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        v_actor,
        'abuse_report_submitted',
        CASE WHEN p_match_id IS NOT NULL THEN 'donor_matches' ELSE 'blood_requests' END,
        COALESCE(p_match_id, p_request_id),
        jsonb_build_object(
            'report_id', v_report_id,
            'request_id', p_request_id,
            'public_ref', v_req.public_ref,
            'match_id', p_match_id,
            'report_type', v_type,
            'reason', v_reason
        )
    );

    RETURN jsonb_build_object('ok', true, 'report_id', v_report_id);
END;
$$;

REVOKE ALL ON FUNCTION public.donor_mark_donated(uuid) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.donor_mark_donated(uuid) TO authenticated;

REVOKE ALL ON FUNCTION public.confirm_donor_fulfillment(uuid, integer) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.confirm_donor_fulfillment(uuid, integer) TO authenticated;

REVOKE ALL ON FUNCTION public.get_request_fulfillment_claims(uuid) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.get_request_fulfillment_claims(uuid) TO authenticated;

REVOKE ALL ON FUNCTION public.moderator_override_fulfillment(uuid, integer, public.request_status, text) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.moderator_override_fulfillment(uuid, integer, public.request_status, text) TO authenticated;

REVOKE ALL ON FUNCTION public.report_match_issue(uuid, uuid, text, text) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.report_match_issue(uuid, uuid, text, text) TO authenticated;
