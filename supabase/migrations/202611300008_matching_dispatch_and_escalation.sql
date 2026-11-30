ALTER TYPE public.notification_status ADD VALUE IF NOT EXISTS 'dead_letter';

ALTER TABLE public.blood_requests
    ADD COLUMN IF NOT EXISTS matching_wave integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS last_wave_at timestamptz;

ALTER TABLE public.notifications_outbox
    ADD COLUMN IF NOT EXISTS next_attempt_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN IF NOT EXISTS last_error text,
    ADD COLUMN IF NOT EXISTS dead_lettered_at timestamptz;

CREATE INDEX IF NOT EXISTS idx_notifications_outbox_pending_due
    ON public.notifications_outbox (status, next_attempt_at)
    WHERE status = 'pending';

CREATE OR REPLACE FUNCTION public.dispatch_matching_wave(
    p_request_id uuid,
    p_wave_size integer DEFAULT 10
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_req public.blood_requests%ROWTYPE;
    v_donor record;
    v_matched_count integer := 0;
    v_new_wave integer;
BEGIN
    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Request not found.', 'matched_count', 0);
    END IF;

    IF v_req.status NOT IN ('approved', 'matching')
       OR v_req.units_fulfilled >= v_req.units_needed
       OR v_req.needed_by <= now() THEN
        RETURN jsonb_build_object('ok', false, 'matched_count', 0);
    END IF;

    FOR v_donor IN
        SELECT * FROM public.find_compatible_donors(p_request_id, p_wave_size)
    LOOP
        INSERT INTO public.donor_matches (request_id, donor_id, status)
        VALUES (p_request_id, v_donor.donor_id, 'notified')
        ON CONFLICT (request_id, donor_id) DO NOTHING;

        IF FOUND THEN
            v_matched_count := v_matched_count + 1;

            INSERT INTO public.notifications_outbox (user_id, channel, payload, status, next_attempt_at)
            VALUES (
                v_donor.donor_id,
                'email',
                jsonb_build_object(
                    'template', 'donor_match_alert',
                    'request_id', p_request_id,
                    'public_ref', v_req.public_ref,
                    'blood_type_needed', v_req.blood_type_needed::text,
                    'component', v_req.component::text,
                    'units_needed', v_req.units_needed,
                    'hospital_name', v_req.hospital_name,
                    'city', v_req.city,
                    'province', v_req.province,
                    'urgency', v_req.urgency::text,
                    'needed_by', v_req.needed_by,
                    'respond_path', '/donor/requests/' || p_request_id::text
                ),
                'pending',
                now()
            );
        END IF;
    END LOOP;

    v_new_wave := v_req.matching_wave + 1;

    UPDATE public.blood_requests
    SET status = CASE WHEN v_matched_count > 0 THEN 'matching'::public.request_status ELSE status END,
        matching_wave = v_new_wave,
        last_wave_at = now()
    WHERE id = p_request_id;

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        auth.uid(),
        'matching_wave_dispatched',
        'blood_requests',
        p_request_id,
        jsonb_build_object(
            'public_ref', v_req.public_ref,
            'wave', v_new_wave,
            'matched_count', v_matched_count
        )
    );

    RETURN jsonb_build_object(
        'ok', true,
        'wave', v_new_wave,
        'matched_count', v_matched_count
    );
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
    v_wave_result jsonb := '{}'::jsonb;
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

    INSERT INTO public.notifications_outbox (user_id, channel, payload, status, next_attempt_at)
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
        'pending',
        now()
    );

    IF p_decision = 'approved' THEN
        v_wave_result := public.dispatch_matching_wave(p_request_id, 10);
    END IF;

    RETURN jsonb_build_object(
        'ok', true,
        'new_status', v_next_status::text,
        'matching', v_wave_result
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.respond_to_donor_match(
    p_request_id uuid,
    p_accept boolean
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_match public.donor_matches%ROWTYPE;
    v_req public.blood_requests%ROWTYPE;
    v_next_match_status public.match_status;
BEGIN
    IF auth.uid() IS NULL THEN
        RAISE EXCEPTION 'Authentication required.';
    END IF;

    SELECT * INTO v_match
    FROM public.donor_matches
    WHERE request_id = p_request_id
      AND donor_id = auth.uid()
    FOR UPDATE;

    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Match record not found for your account.');
    END IF;

    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id;

    IF NOT FOUND OR v_req.status NOT IN ('approved', 'matching') OR v_req.needed_by <= now() THEN
        RETURN jsonb_build_object('ok', false, 'error', 'This blood request is no longer active.');
    END IF;

    v_next_match_status := CASE WHEN p_accept THEN 'accepted'::public.match_status ELSE 'declined'::public.match_status END;

    UPDATE public.donor_matches
    SET status = v_next_match_status,
        responded_at = now()
    WHERE id = v_match.id;

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        auth.uid(),
        CASE WHEN p_accept THEN 'donor_match_accepted' ELSE 'donor_match_declined' END,
        'donor_matches',
        v_match.id,
        jsonb_build_object(
            'request_id', p_request_id,
            'public_ref', v_req.public_ref
        )
    );

    RETURN jsonb_build_object(
        'ok', true,
        'match_status', v_next_match_status::text,
        'public_ref', v_req.public_ref
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.run_matching_escalation_and_expiry(
    p_wave_interval_hours integer DEFAULT 2,
    p_wave_size integer DEFAULT 10
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_expired_count integer := 0;
    v_escalated_count integer := 0;
    v_req record;
    v_wave_res jsonb;
BEGIN
    WITH expired_reqs AS (
        UPDATE public.blood_requests
        SET status = 'expired'::public.request_status,
            claimed_by = NULL,
            claimed_at = NULL,
            claim_expires_at = NULL
        WHERE status IN ('pending_verification', 'approved', 'matching')
          AND needed_by <= now()
        RETURNING id, public_ref
    ),
    expired_matches AS (
        UPDATE public.donor_matches dm
        SET status = 'expired'::public.match_status
        FROM expired_reqs er
        WHERE dm.request_id = er.id
          AND dm.status = 'notified'
    )
    SELECT count(*)::int INTO v_expired_count FROM expired_reqs;

    FOR v_req IN
        SELECT r.id
        FROM public.blood_requests r
        WHERE r.status IN ('approved', 'matching')
          AND r.units_fulfilled < r.units_needed
          AND r.needed_by > now()
          AND (
              SELECT count(*)::int
              FROM public.donor_matches dm
              WHERE dm.request_id = r.id
                AND dm.status IN ('accepted', 'fulfilled')
          ) < r.units_needed
          AND (
              r.last_wave_at IS NULL
              OR (r.urgency = 'critical' AND r.last_wave_at <= now() - interval '30 minutes')
              OR (r.urgency <> 'critical' AND r.last_wave_at <= now() - make_interval(hours => GREATEST(1, p_wave_interval_hours)))
          )
        ORDER BY r.needed_by ASC
        LIMIT 25
    LOOP
        v_wave_res := public.dispatch_matching_wave(v_req.id, p_wave_size);
        IF COALESCE((v_wave_res ->> 'matched_count')::int, 0) > 0 THEN
            v_escalated_count := v_escalated_count + 1;
        END IF;
    END LOOP;

    RETURN jsonb_build_object(
        'expired_count', v_expired_count,
        'escalated_requests', v_escalated_count
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.service_claim_outbox_batch(p_batch_size integer DEFAULT 20)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_rows jsonb;
BEGIN
    WITH due AS (
        SELECT o.id
        FROM public.notifications_outbox o
        WHERE o.status = 'pending'
          AND o.next_attempt_at <= now()
        ORDER BY o.created_at ASC
        LIMIT GREATEST(1, LEAST(p_batch_size, 100))
        FOR UPDATE SKIP LOCKED
    ),
    claimed AS (
        UPDATE public.notifications_outbox o
        SET status = 'processing'::public.notification_status,
            attempts = o.attempts + 1
        FROM due
        WHERE o.id = due.id
        RETURNING o.id, o.user_id, o.channel, o.payload, o.attempts
    )
    SELECT COALESCE(jsonb_agg(jsonb_build_object(
        'id', c.id,
        'user_id', c.user_id,
        'recipient_email', au.email,
        'channel', c.channel::text,
        'payload', c.payload,
        'attempts', c.attempts
    )), '[]'::jsonb)
    INTO v_rows
    FROM claimed c
    LEFT JOIN auth.users au ON au.id = c.user_id;

    RETURN v_rows;
END;
$$;

CREATE OR REPLACE FUNCTION public.service_complete_outbox_item(
    p_id uuid,
    p_sent boolean,
    p_error text DEFAULT NULL,
    p_max_attempts integer DEFAULT 5
)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_attempts integer;
    v_backoff_seconds integer;
BEGIN
    IF p_sent THEN
        UPDATE public.notifications_outbox
        SET status = 'sent'::public.notification_status,
            sent_at = now(),
            last_error = NULL
        WHERE id = p_id;
        RETURN;
    END IF;

    SELECT attempts INTO v_attempts FROM public.notifications_outbox WHERE id = p_id;
    IF NOT FOUND THEN
        RETURN;
    END IF;

    IF v_attempts >= GREATEST(1, p_max_attempts) THEN
        UPDATE public.notifications_outbox
        SET status = 'dead_letter'::public.notification_status,
            dead_lettered_at = now(),
            last_error = left(coalesce(p_error, 'Delivery failed'), 500)
        WHERE id = p_id;
    ELSE
        v_backoff_seconds := 30 * power(2, GREATEST(0, v_attempts - 1))::int;
        UPDATE public.notifications_outbox
        SET status = 'pending'::public.notification_status,
            next_attempt_at = now() + make_interval(secs => v_backoff_seconds),
            last_error = left(coalesce(p_error, 'Delivery failed'), 500)
        WHERE id = p_id;
    END IF;
END;
$$;

REVOKE ALL ON FUNCTION public.dispatch_matching_wave(uuid, integer) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.respond_to_donor_match(uuid, boolean) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.run_matching_escalation_and_expiry(integer, integer) FROM PUBLIC, anon, authenticated;
REVOKE ALL ON FUNCTION public.service_claim_outbox_batch(integer) FROM PUBLIC, anon, authenticated;
REVOKE ALL ON FUNCTION public.service_complete_outbox_item(uuid, boolean, text, integer) FROM PUBLIC, anon, authenticated;

GRANT EXECUTE ON FUNCTION public.dispatch_matching_wave(uuid, integer) TO service_role;
GRANT EXECUTE ON FUNCTION public.respond_to_donor_match(uuid, boolean) TO authenticated;
GRANT EXECUTE ON FUNCTION public.run_matching_escalation_and_expiry(integer, integer) TO service_role;
GRANT EXECUTE ON FUNCTION public.service_claim_outbox_batch(integer) TO service_role;
GRANT EXECUTE ON FUNCTION public.service_complete_outbox_item(uuid, boolean, text, integer) TO service_role;
