ALTER TABLE public.blood_requests
    ADD COLUMN IF NOT EXISTS claimed_by uuid REFERENCES public.profiles(id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS claimed_at timestamptz,
    ADD COLUMN IF NOT EXISTS claim_expires_at timestamptz;

CREATE INDEX IF NOT EXISTS idx_blood_requests_claimed_by
    ON public.blood_requests (claimed_by, claim_expires_at);

CREATE OR REPLACE FUNCTION public.get_moderation_queue(
    p_blood_type text DEFAULT NULL,
    p_city text DEFAULT NULL,
    p_urgency text DEFAULT NULL,
    p_scope text DEFAULT 'pending'
)
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_items jsonb;
    v_counts jsonb;
BEGIN
    IF NOT public.is_moderator_or_admin() THEN
        RAISE EXCEPTION 'Moderator or administrator access required.';
    END IF;

    SELECT jsonb_build_object(
        'pending', count(*) FILTER (WHERE status = 'pending_verification'),
        'critical_pending', count(*) FILTER (WHERE status = 'pending_verification' AND urgency = 'critical'),
        'claimed_by_me', count(*) FILTER (
            WHERE status = 'pending_verification'
              AND claimed_by = auth.uid()
              AND claim_expires_at > now()
        ),
        'approved_or_matching', count(*) FILTER (WHERE status IN ('approved', 'matching'))
    )
    INTO v_counts
    FROM public.blood_requests;

    SELECT COALESCE(jsonb_agg(row_obj), '[]'::jsonb)
    INTO v_items
    FROM (
        SELECT jsonb_build_object(
            'id', r.id,
            'public_ref', r.public_ref,
            'blood_type_needed', r.blood_type_needed::text,
            'component', r.component::text,
            'units_needed', r.units_needed,
            'units_fulfilled', r.units_fulfilled,
            'hospital_name', r.hospital_name,
            'city', r.city,
            'province', r.province,
            'urgency', r.urgency::text,
            'needed_by', r.needed_by,
            'status', r.status::text,
            'created_at', r.created_at,
            'requester_name', coalesce(nullif(p.full_name, ''), 'Requester'),
            'claimed_by', r.claimed_by,
            'claimed_by_name', cp.full_name,
            'claim_expires_at', r.claim_expires_at
        ) AS row_obj
        FROM public.blood_requests r
        LEFT JOIN public.profiles p ON p.id = r.requester_id
        LEFT JOIN public.profiles cp ON cp.id = r.claimed_by
        WHERE (
            (p_scope = 'pending' AND r.status = 'pending_verification')
            OR (p_scope = 'mine' AND r.status = 'pending_verification' AND r.claimed_by = auth.uid() AND r.claim_expires_at > now())
            OR (p_scope = 'active' AND r.status IN ('pending_verification', 'approved', 'matching'))
        )
        AND (p_blood_type IS NULL OR p_blood_type = '' OR r.blood_type_needed::text = p_blood_type)
        AND (p_city IS NULL OR p_city = '' OR lower(r.city) = lower(p_city))
        AND (p_urgency IS NULL OR p_urgency = '' OR r.urgency::text = p_urgency)
        ORDER BY
            CASE r.urgency
                WHEN 'critical' THEN 1
                WHEN 'urgent' THEN 2
                ELSE 3
            END ASC,
            r.created_at ASC
    ) q;

    RETURN jsonb_build_object(
        'counts', COALESCE(v_counts, '{}'::jsonb),
        'items', v_items
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.find_potential_duplicate_requests(p_request_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_req public.blood_requests%ROWTYPE;
    v_priv public.request_private%ROWTYPE;
    v_result jsonb;
BEGIN
    IF NOT public.is_moderator_or_admin() THEN
        RAISE EXCEPTION 'Moderator or administrator access required.';
    END IF;

    SELECT * INTO v_req FROM public.blood_requests WHERE id = p_request_id;
    IF NOT FOUND THEN
        RETURN '[]'::jsonb;
    END IF;

    SELECT * INTO v_priv FROM public.request_private WHERE request_id = p_request_id;

    SELECT COALESCE(jsonb_agg(dup_row), '[]'::jsonb)
    INTO v_result
    FROM (
        SELECT jsonb_build_object(
            'id', r.id,
            'public_ref', r.public_ref,
            'blood_type_needed', r.blood_type_needed::text,
            'component', r.component::text,
            'hospital_name', r.hospital_name,
            'city', r.city,
            'status', r.status::text,
            'created_at', r.created_at,
            'match_reason', CASE
                WHEN v_priv.patient_name IS NOT NULL
                     AND rp.patient_name IS NOT NULL
                     AND lower(trim(rp.patient_name)) = lower(trim(v_priv.patient_name))
                     AND lower(trim(r.hospital_name)) = lower(trim(v_req.hospital_name))
                    THEN 'Same patient name and hospital'
                WHEN v_priv.patient_name IS NOT NULL
                     AND rp.patient_name IS NOT NULL
                     AND lower(trim(rp.patient_name)) = lower(trim(v_priv.patient_name))
                    THEN 'Same patient name'
                WHEN lower(trim(r.hospital_name)) = lower(trim(v_req.hospital_name))
                     AND r.blood_type_needed = v_req.blood_type_needed
                    THEN 'Same hospital and blood type'
                ELSE 'Same blood type and city within 14 days'
            END
        ) AS dup_row
        FROM public.blood_requests r
        LEFT JOIN public.request_private rp ON rp.request_id = r.id
        WHERE r.id <> p_request_id
          AND r.status NOT IN ('cancelled', 'denied')
          AND r.created_at >= (v_req.created_at - interval '14 days')
          AND (
              (
                  r.blood_type_needed = v_req.blood_type_needed
                  AND lower(trim(r.city)) = lower(trim(v_req.city))
              )
              OR (
                  lower(trim(r.hospital_name)) = lower(trim(v_req.hospital_name))
                  AND r.blood_type_needed = v_req.blood_type_needed
              )
              OR (
                  v_priv.patient_name IS NOT NULL
                  AND rp.patient_name IS NOT NULL
                  AND lower(trim(rp.patient_name)) = lower(trim(v_priv.patient_name))
              )
          )
        ORDER BY r.created_at DESC
        LIMIT 10
    ) d;

    RETURN v_result;
END;
$$;

CREATE OR REPLACE FUNCTION public.claim_request_for_review(
    p_request_id uuid,
    p_lease_minutes integer DEFAULT 15
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_req public.blood_requests%ROWTYPE;
    v_claimer_name text;
    v_expires timestamptz;
BEGIN
    IF NOT public.is_moderator_or_admin() THEN
        RAISE EXCEPTION 'Moderator or administrator access required.';
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Request not found.');
    END IF;

    IF v_req.status <> 'pending_verification' THEN
        RETURN jsonb_build_object(
            'ok', false,
            'error', 'Only requests pending verification can be claimed.',
            'status', v_req.status::text
        );
    END IF;

    IF v_req.claimed_by IS NOT NULL
       AND v_req.claimed_by <> auth.uid()
       AND v_req.claim_expires_at > now() THEN
        SELECT full_name INTO v_claimer_name FROM public.profiles WHERE id = v_req.claimed_by;
        RETURN jsonb_build_object(
            'ok', false,
            'locked_by_other', true,
            'claimed_by_name', COALESCE(nullif(v_claimer_name, ''), 'Another moderator'),
            'claim_expires_at', v_req.claim_expires_at,
            'error', format(
                'Currently locked for review by %s until %s.',
                COALESCE(nullif(v_claimer_name, ''), 'another moderator'),
                to_char(v_req.claim_expires_at AT TIME ZONE 'UTC', 'HH24:MI "UTC"')
            )
        );
    END IF;

    v_expires := now() + make_interval(mins => GREATEST(5, LEAST(p_lease_minutes, 60)));

    UPDATE public.blood_requests
    SET claimed_by = auth.uid(),
        claimed_at = now(),
        claim_expires_at = v_expires
    WHERE id = p_request_id;

    RETURN jsonb_build_object(
        'ok', true,
        'claimed_by', auth.uid(),
        'claim_expires_at', v_expires
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.release_request_claim(p_request_id uuid)
RETURNS boolean
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_req public.blood_requests%ROWTYPE;
BEGIN
    IF NOT public.is_moderator_or_admin() THEN
        RAISE EXCEPTION 'Moderator or administrator access required.';
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN false;
    END IF;

    IF v_req.claimed_by = auth.uid() OR public.is_admin() THEN
        UPDATE public.blood_requests
        SET claimed_by = NULL,
            claimed_at = NULL,
            claim_expires_at = NULL
        WHERE id = p_request_id;
        RETURN true;
    END IF;

    RETURN false;
END;
$$;

CREATE OR REPLACE FUNCTION public.submit_moderation_decision(
    p_request_id uuid,
    p_decision public.review_decision,
    p_reason text DEFAULT NULL,
    p_checklist jsonb DEFAULT '{}'::jsonb
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_req public.blood_requests%ROWTYPE;
    v_next_status public.request_status;
    v_clean_reason text;
    v_claimer_name text;
BEGIN
    IF NOT public.is_moderator_or_admin() THEN
        RAISE EXCEPTION 'Moderator or administrator access required.';
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Blood request not found.');
    END IF;

    IF v_req.status <> 'pending_verification' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'This request is no longer pending verification.');
    END IF;

    IF v_req.claimed_by IS NOT NULL
       AND v_req.claimed_by <> auth.uid()
       AND v_req.claim_expires_at > now() THEN
        SELECT full_name INTO v_claimer_name FROM public.profiles WHERE id = v_req.claimed_by;
        RETURN jsonb_build_object(
            'ok', false,
            'error', format('Locked by %s. Cannot submit a competing decision.', COALESCE(nullif(v_claimer_name, ''), 'another moderator'))
        );
    END IF;

    v_clean_reason := nullif(trim(coalesce(p_reason, '')), '');
    IF p_decision IN ('denied', 'info_requested') AND v_clean_reason IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'A reason is required when denying or requesting clarification.');
    END IF;

    v_next_status := CASE p_decision
        WHEN 'approved' THEN 'approved'::public.request_status
        WHEN 'denied' THEN 'denied'::public.request_status
        WHEN 'info_requested' THEN 'draft'::public.request_status
    END;

    UPDATE public.blood_requests
    SET status = v_next_status,
        claimed_by = NULL,
        claimed_at = NULL,
        claim_expires_at = NULL
    WHERE id = p_request_id;

    INSERT INTO public.moderation_reviews (request_id, moderator_id, decision, reason)
    VALUES (p_request_id, auth.uid(), p_decision, v_clean_reason);

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        auth.uid(),
        'moderation_' || p_decision::text,
        'blood_requests',
        p_request_id,
        jsonb_build_object(
            'public_ref', v_req.public_ref,
            'previous_status', v_req.status::text,
            'new_status', v_next_status::text,
            'reason', v_clean_reason,
            'checklist', COALESCE(p_checklist, '{}'::jsonb)
        )
    );

    INSERT INTO public.notifications_outbox (user_id, channel, payload, status)
    VALUES (
        v_req.requester_id,
        'email',
        jsonb_build_object(
            'template', 'moderation_' || p_decision::text,
            'request_id', p_request_id,
            'public_ref', v_req.public_ref,
            'decision', p_decision::text,
            'new_status', v_next_status::text,
            'reason', v_clean_reason,
            'hospital_name', v_req.hospital_name,
            'blood_type_needed', v_req.blood_type_needed::text
        ),
        'pending'
    );

    RETURN jsonb_build_object(
        'ok', true,
        'new_status', v_next_status::text
    );
END;
$$;

REVOKE ALL ON FUNCTION public.get_moderation_queue(text, text, text, text) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.find_potential_duplicate_requests(uuid) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.claim_request_for_review(uuid, integer) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.release_request_claim(uuid) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.submit_moderation_decision(uuid, public.review_decision, text, jsonb) FROM PUBLIC, anon;

GRANT EXECUTE ON FUNCTION public.get_moderation_queue(text, text, text, text) TO authenticated;
GRANT EXECUTE ON FUNCTION public.find_potential_duplicate_requests(uuid) TO authenticated;
GRANT EXECUTE ON FUNCTION public.claim_request_for_review(uuid, integer) TO authenticated;
GRANT EXECUTE ON FUNCTION public.release_request_claim(uuid) TO authenticated;
GRANT EXECUTE ON FUNCTION public.submit_moderation_decision(uuid, public.review_decision, text, jsonb) TO authenticated;
