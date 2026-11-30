CREATE TABLE IF NOT EXISTS public.moderator_credentials (
    user_id uuid PRIMARY KEY REFERENCES public.profiles(id) ON DELETE CASCADE,
    prc_license_no text,
    institution text,
    appointed_by uuid REFERENCES public.profiles(id) ON DELETE SET NULL,
    appointed_at timestamptz NOT NULL DEFAULT now(),
    revoked_at timestamptz
);

CREATE TABLE IF NOT EXISTS public.moderator_invites (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    email text NOT NULL UNIQUE,
    prc_license_no text,
    institution text,
    invited_by uuid REFERENCES public.profiles(id) ON DELETE SET NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    accepted_at timestamptz
);

ALTER TABLE public.moderator_credentials ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.moderator_invites ENABLE ROW LEVEL SECURITY;

GRANT SELECT, INSERT, UPDATE, DELETE ON public.moderator_credentials TO authenticated;
GRANT SELECT, INSERT, UPDATE, DELETE ON public.moderator_invites TO authenticated;

DROP POLICY IF EXISTS "moderator_credentials_admin_all" ON public.moderator_credentials;
CREATE POLICY "moderator_credentials_admin_all"
    ON public.moderator_credentials FOR ALL
    TO authenticated
    USING (public.is_admin())
    WITH CHECK (public.is_admin());

DROP POLICY IF EXISTS "moderator_invites_admin_all" ON public.moderator_invites;
CREATE POLICY "moderator_invites_admin_all"
    ON public.moderator_invites FOR ALL
    TO authenticated
    USING (public.is_admin())
    WITH CHECK (public.is_admin());

CREATE OR REPLACE FUNCTION public.handle_new_user()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_requested_role text;
    v_role public.user_role;
    v_invite public.moderator_invites%ROWTYPE;
    v_consents jsonb;
    v_item jsonb;
    v_consent_type text;
    v_version text;
BEGIN
    SELECT * INTO v_invite
    FROM public.moderator_invites
    WHERE lower(email) = lower(NEW.email)
      AND accepted_at IS NULL
    LIMIT 1;

    IF FOUND THEN
        v_role := 'moderator'::public.user_role;
    ELSE
        v_requested_role := lower(coalesce(NEW.raw_user_meta_data ->> 'role', 'requester'));
        v_role := CASE
            WHEN v_requested_role = 'donor' THEN 'donor'::public.user_role
            ELSE 'requester'::public.user_role
        END;
    END IF;

    INSERT INTO public.profiles (id, role, full_name, phone, city, province)
    VALUES (
        NEW.id,
        v_role,
        coalesce(NEW.raw_user_meta_data ->> 'full_name', ''),
        nullif(NEW.raw_user_meta_data ->> 'phone', ''),
        nullif(NEW.raw_user_meta_data ->> 'city', ''),
        nullif(NEW.raw_user_meta_data ->> 'province', '')
    )
    ON CONFLICT (id) DO NOTHING;

    IF v_invite.id IS NOT NULL THEN
        INSERT INTO public.moderator_credentials (user_id, prc_license_no, institution, appointed_by, appointed_at)
        VALUES (NEW.id, v_invite.prc_license_no, v_invite.institution, v_invite.invited_by, now())
        ON CONFLICT (user_id) DO UPDATE SET
            prc_license_no = COALESCE(EXCLUDED.prc_license_no, moderator_credentials.prc_license_no),
            institution = COALESCE(EXCLUDED.institution, moderator_credentials.institution),
            revoked_at = NULL;

        UPDATE public.moderator_invites
        SET accepted_at = now()
        WHERE id = v_invite.id;
    END IF;

    IF NEW.raw_user_meta_data ? 'consents' THEN
        BEGIN
            v_consents := CASE
                WHEN jsonb_typeof(NEW.raw_user_meta_data -> 'consents') = 'array'
                    THEN NEW.raw_user_meta_data -> 'consents'
                WHEN jsonb_typeof(NEW.raw_user_meta_data -> 'consents') = 'string'
                    THEN (NEW.raw_user_meta_data ->> 'consents')::jsonb
                ELSE '[]'::jsonb
            END;

            IF jsonb_typeof(v_consents) = 'array' THEN
                FOR v_item IN SELECT * FROM jsonb_array_elements(v_consents)
                LOOP
                    v_consent_type := v_item ->> 'consent_type';
                    v_version := coalesce(nullif(v_item ->> 'version', ''), '1.0');

                    IF v_consent_type IN (
                        'terms_of_service',
                        'privacy_policy',
                        'requester_declaration',
                        'donor_eligibility_declaration',
                        'data_processing'
                    ) THEN
                        INSERT INTO public.consent_records (user_id, consent_type, version)
                        VALUES (NEW.id, v_consent_type::public.consent_type, v_version)
                        ON CONFLICT (user_id, consent_type, version) DO NOTHING;
                    END IF;
                END LOOP;
            END IF;
        EXCEPTION WHEN OTHERS THEN
            NULL;
        END;
    END IF;

    RETURN NEW;
END;
$$;

CREATE OR REPLACE FUNCTION public.admin_get_moderation_stats()
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_status_counts jsonb;
    v_avg_minutes numeric;
    v_total_reviews integer;
BEGIN
    IF NOT public.is_admin() THEN
        RAISE EXCEPTION 'Administrator access required.';
    END IF;

    SELECT jsonb_build_object(
        'draft', count(*) FILTER (WHERE status = 'draft'),
        'pending_verification', count(*) FILTER (WHERE status = 'pending_verification'),
        'approved', count(*) FILTER (WHERE status = 'approved'),
        'matching', count(*) FILTER (WHERE status = 'matching'),
        'fulfilled', count(*) FILTER (WHERE status = 'fulfilled'),
        'denied', count(*) FILTER (WHERE status = 'denied'),
        'expired', count(*) FILTER (WHERE status = 'expired'),
        'cancelled', count(*) FILTER (WHERE status = 'cancelled')
    )
    INTO v_status_counts
    FROM public.blood_requests;

    SELECT count(*)::int INTO v_total_reviews FROM public.moderation_reviews;

    SELECT round(avg(extract(epoch FROM (first_review.reviewed_at - r.created_at)) / 60.0)::numeric, 1)
    INTO v_avg_minutes
    FROM public.blood_requests r
    INNER JOIN LATERAL (
        SELECT mr.reviewed_at
        FROM public.moderation_reviews mr
        WHERE mr.request_id = r.id
        ORDER BY mr.reviewed_at ASC
        LIMIT 1
    ) first_review ON true;

    RETURN jsonb_build_object(
        'by_status', COALESCE(v_status_counts, '{}'::jsonb),
        'total_reviews', COALESCE(v_total_reviews, 0),
        'average_review_minutes', v_avg_minutes
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.admin_list_moderators()
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_moderators jsonb;
    v_invites jsonb;
BEGIN
    IF NOT public.is_admin() THEN
        RAISE EXCEPTION 'Administrator access required.';
    END IF;

    SELECT COALESCE(jsonb_agg(m_row), '[]'::jsonb)
    INTO v_moderators
    FROM (
        SELECT jsonb_build_object(
            'user_id', p.id,
            'email', au.email,
            'full_name', coalesce(nullif(p.full_name, ''), au.email),
            'role', p.role::text,
            'city', p.city,
            'prc_license_no', mc.prc_license_no,
            'institution', mc.institution,
            'appointed_at', COALESCE(mc.appointed_at, p.created_at),
            'reviews_count', (
                SELECT count(*)::int
                FROM public.moderation_reviews mr
                WHERE mr.moderator_id = p.id
            )
        ) AS m_row
        FROM public.profiles p
        LEFT JOIN auth.users au ON au.id = p.id
        LEFT JOIN public.moderator_credentials mc ON mc.user_id = p.id
        WHERE p.role IN ('moderator', 'admin')
        ORDER BY (p.role = 'admin') DESC, p.created_at ASC
    ) mods;

    SELECT COALESCE(jsonb_agg(i_row), '[]'::jsonb)
    INTO v_invites
    FROM (
        SELECT jsonb_build_object(
            'id', i.id,
            'email', i.email,
            'prc_license_no', i.prc_license_no,
            'institution', i.institution,
            'created_at', i.created_at
        ) AS i_row
        FROM public.moderator_invites i
        WHERE i.accepted_at IS NULL
        ORDER BY i.created_at DESC
    ) inv;

    RETURN jsonb_build_object(
        'moderators', v_moderators,
        'invites', v_invites
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.admin_promote_or_invite_moderator(
    p_email text,
    p_prc_license_no text DEFAULT NULL,
    p_institution text DEFAULT NULL
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_email text;
    v_license text;
    v_institution text;
    v_user_id uuid;
    v_current_role public.user_role;
BEGIN
    IF NOT public.is_admin() THEN
        RAISE EXCEPTION 'Administrator access required.';
    END IF;

    v_email := lower(trim(coalesce(p_email, '')));
    IF v_email = '' OR position('@' IN v_email) = 0 THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Enter a valid email address.');
    END IF;

    v_license := nullif(trim(coalesce(p_prc_license_no, '')), '');
    v_institution := nullif(trim(coalesce(p_institution, '')), '');

    SELECT id INTO v_user_id
    FROM auth.users
    WHERE lower(email) = v_email
    LIMIT 1;

    IF v_user_id IS NOT NULL THEN
        SELECT role INTO v_current_role FROM public.profiles WHERE id = v_user_id;

        IF v_current_role = 'admin' THEN
            INSERT INTO public.moderator_credentials (user_id, prc_license_no, institution, appointed_by, appointed_at, revoked_at)
            VALUES (v_user_id, v_license, v_institution, auth.uid(), now(), NULL)
            ON CONFLICT (user_id) DO UPDATE SET
                prc_license_no = COALESCE(EXCLUDED.prc_license_no, moderator_credentials.prc_license_no),
                institution = COALESCE(EXCLUDED.institution, moderator_credentials.institution),
                revoked_at = NULL;

            RETURN jsonb_build_object('ok', true, 'outcome', 'updated_admin_credentials');
        END IF;

        UPDATE public.profiles
        SET role = 'moderator'::public.user_role
        WHERE id = v_user_id;

        INSERT INTO public.moderator_credentials (user_id, prc_license_no, institution, appointed_by, appointed_at, revoked_at)
        VALUES (v_user_id, v_license, v_institution, auth.uid(), now(), NULL)
        ON CONFLICT (user_id) DO UPDATE SET
            prc_license_no = COALESCE(EXCLUDED.prc_license_no, moderator_credentials.prc_license_no),
            institution = COALESCE(EXCLUDED.institution, moderator_credentials.institution),
            appointed_by = auth.uid(),
            appointed_at = now(),
            revoked_at = NULL;

        INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
        VALUES (
            auth.uid(),
            'moderator_promoted',
            'profiles',
            v_user_id,
            jsonb_build_object('email', v_email, 'prc_license_no', v_license, 'institution', v_institution)
        );

        RETURN jsonb_build_object('ok', true, 'outcome', 'promoted');
    END IF;

    INSERT INTO public.moderator_invites (email, prc_license_no, institution, invited_by, accepted_at)
    VALUES (v_email, v_license, v_institution, auth.uid(), NULL)
    ON CONFLICT (email) DO UPDATE SET
        prc_license_no = EXCLUDED.prc_license_no,
        institution = EXCLUDED.institution,
        invited_by = auth.uid(),
        created_at = now(),
        accepted_at = NULL;

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        auth.uid(),
        'moderator_invited',
        'moderator_invites',
        NULL,
        jsonb_build_object('email', v_email, 'prc_license_no', v_license, 'institution', v_institution)
    );

    RETURN jsonb_build_object('ok', true, 'outcome', 'invited');
END;
$$;

CREATE OR REPLACE FUNCTION public.admin_revoke_moderator(p_user_id uuid)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_role public.user_role;
BEGIN
    IF NOT public.is_admin() THEN
        RAISE EXCEPTION 'Administrator access required.';
    END IF;

    IF p_user_id = auth.uid() THEN
        RETURN jsonb_build_object('ok', false, 'error', 'You cannot revoke your own administrator/moderator access.');
    END IF;

    SELECT role INTO v_role FROM public.profiles WHERE id = p_user_id;
    IF NOT FOUND THEN
        RETURN jsonb_build_object('ok', false, 'error', 'User profile not found.');
    END IF;

    IF v_role = 'admin' THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Cannot revoke an administrator account.');
    END IF;

    UPDATE public.profiles
    SET role = 'requester'::public.user_role
    WHERE id = p_user_id;

    UPDATE public.moderator_credentials
    SET revoked_at = now()
    WHERE user_id = p_user_id;

    UPDATE public.blood_requests
    SET claimed_by = NULL,
        claimed_at = NULL,
        claim_expires_at = NULL
    WHERE claimed_by = p_user_id;

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (auth.uid(), 'moderator_revoked', 'profiles', p_user_id, '{}'::jsonb);

    RETURN jsonb_build_object('ok', true);
END;
$$;

CREATE OR REPLACE FUNCTION public.admin_cancel_moderator_invite(p_invite_id uuid)
RETURNS boolean
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
BEGIN
    IF NOT public.is_admin() THEN
        RAISE EXCEPTION 'Administrator access required.';
    END IF;

    DELETE FROM public.moderator_invites WHERE id = p_invite_id AND accepted_at IS NULL;
    RETURN FOUND;
END;
$$;

REVOKE ALL ON FUNCTION public.admin_get_moderation_stats() FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.admin_list_moderators() FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.admin_promote_or_invite_moderator(text, text, text) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.admin_revoke_moderator(uuid) FROM PUBLIC, anon;
REVOKE ALL ON FUNCTION public.admin_cancel_moderator_invite(uuid) FROM PUBLIC, anon;

GRANT EXECUTE ON FUNCTION public.admin_get_moderation_stats() TO authenticated;
GRANT EXECUTE ON FUNCTION public.admin_list_moderators() TO authenticated;
GRANT EXECUTE ON FUNCTION public.admin_promote_or_invite_moderator(text, text, text) TO authenticated;
GRANT EXECUTE ON FUNCTION public.admin_revoke_moderator(uuid) TO authenticated;
GRANT EXECUTE ON FUNCTION public.admin_cancel_moderator_invite(uuid) TO authenticated;
