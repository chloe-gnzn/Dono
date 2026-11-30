-- Phase 8 (Commit 27): Admin audit log RPC, data retention purge RPC,
-- and RA 10173 Data Privacy Act personal data export & account deletion RPCs.

ALTER TABLE public.blood_requests
    ADD COLUMN IF NOT EXISTS sensitive_purged_at timestamptz;

CREATE INDEX IF NOT EXISTS idx_blood_requests_retention_due
    ON public.blood_requests (status, updated_at)
    WHERE sensitive_purged_at IS NULL
      AND status IN ('fulfilled', 'denied', 'expired', 'cancelled');

CREATE INDEX IF NOT EXISTS idx_audit_log_created_action
    ON public.audit_log (created_at DESC, action, entity);

-- 1) Admin-only audit log viewer RPC
CREATE OR REPLACE FUNCTION public.admin_get_audit_log(
    p_action text DEFAULT NULL,
    p_entity text DEFAULT NULL,
    p_limit integer DEFAULT 100,
    p_offset integer DEFAULT 0
)
RETURNS jsonb
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_limit integer := GREATEST(1, LEAST(COALESCE(p_limit, 100), 250));
    v_offset integer := GREATEST(0, COALESCE(p_offset, 0));
    v_action text := NULLIF(trim(COALESCE(p_action, '')), '');
    v_entity text := NULLIF(trim(COALESCE(p_entity, '')), '');
    v_total integer := 0;
    v_items jsonb := '[]'::jsonb;
BEGIN
    IF NOT public.is_admin() THEN
        RAISE EXCEPTION 'Admin role required to inspect the audit log.';
    END IF;

    SELECT count(*)::int
    INTO v_total
    FROM public.audit_log al
    WHERE (v_action IS NULL OR al.action ILIKE '%' || v_action || '%')
      AND (v_entity IS NULL OR al.entity = v_entity);

    SELECT COALESCE(
        jsonb_agg(
            jsonb_build_object(
                'id', row_data.id,
                'actor_id', row_data.actor_id,
                'actor_name', row_data.actor_name,
                'actor_role', row_data.actor_role,
                'action', row_data.action,
                'entity', row_data.entity,
                'entity_id', row_data.entity_id,
                'metadata', row_data.metadata,
                'created_at', row_data.created_at
            )
            ORDER BY row_data.created_at DESC
        ),
        '[]'::jsonb
    )
    INTO v_items
    FROM (
        SELECT
            al.id,
            al.actor_id,
            p.full_name AS actor_name,
            p.role::text AS actor_role,
            al.action,
            al.entity,
            al.entity_id,
            al.metadata,
            al.created_at
        FROM public.audit_log al
        LEFT JOIN public.profiles p ON p.id = al.actor_id
        WHERE (v_action IS NULL OR al.action ILIKE '%' || v_action || '%')
          AND (v_entity IS NULL OR al.entity = v_entity)
        ORDER BY al.created_at DESC
        LIMIT v_limit
        OFFSET v_offset
    ) row_data;

    RETURN jsonb_build_object(
        'total_count', v_total,
        'items', v_items
    );
END;
$$;

-- 2) Data retention job RPC: purges form documents and private patient records
-- N days after request closure (fulfilled, denied, expired, cancelled).
CREATE OR REPLACE FUNCTION public.purge_expired_request_sensitive_data(
    p_retention_days integer DEFAULT 30
)
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_days integer := GREATEST(1, COALESCE(p_retention_days, 30));
    v_cutoff timestamptz := now() - make_interval(days => v_days);
    v_target_ids uuid[];
    v_storage_paths text[];
    v_purged_count integer := 0;
BEGIN
    IF auth.role() <> 'service_role' AND NOT public.is_admin() THEN
        RAISE EXCEPTION 'Service role or admin required to execute data retention purge.';
    END IF;

    SELECT array_agg(br.id)
    INTO v_target_ids
    FROM public.blood_requests br
    WHERE br.sensitive_purged_at IS NULL
      AND br.status IN ('fulfilled', 'denied', 'expired', 'cancelled')
      AND COALESCE(br.updated_at, br.created_at) < v_cutoff;

    IF v_target_ids IS NULL OR array_length(v_target_ids, 1) IS NULL THEN
        RETURN jsonb_build_object(
            'ok', true,
            'purged_requests_count', 0,
            'deleted_storage_paths', '[]'::jsonb
        );
    END IF;

    SELECT COALESCE(array_agg(rd.storage_path), ARRAY[]::text[])
    INTO v_storage_paths
    FROM public.request_documents rd
    WHERE rd.request_id = ANY(v_target_ids);

    DELETE FROM public.request_private
    WHERE request_id = ANY(v_target_ids);

    DELETE FROM public.request_documents
    WHERE request_id = ANY(v_target_ids);

    PERFORM set_config('bloodmatch.internal_rpc', 'on', true);

    UPDATE public.blood_requests
    SET sensitive_purged_at = now()
    WHERE id = ANY(v_target_ids);

    v_purged_count := array_length(v_target_ids, 1);

    INSERT INTO public.audit_log (actor_id, action, entity, metadata)
    VALUES (
        auth.uid(),
        'retention_purge_completed',
        'blood_requests',
        jsonb_build_object(
            'retention_days', v_days,
            'purged_requests_count', v_purged_count,
            'deleted_documents_count', COALESCE(array_length(v_storage_paths, 1), 0)
        )
    );

    RETURN jsonb_build_object(
        'ok', true,
        'purged_requests_count', v_purged_count,
        'deleted_storage_paths', to_jsonb(COALESCE(v_storage_paths, ARRAY[]::text[]))
    );
END;
$$;

-- 3) RA 10173 Data Privacy Act: export personal data
CREATE OR REPLACE FUNCTION public.export_my_personal_data()
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_uid uuid := auth.uid();
    v_profile jsonb;
    v_donor_profile jsonb;
    v_consents jsonb;
    v_requests jsonb;
    v_matches jsonb;
    v_reports jsonb;
BEGIN
    IF v_uid IS NULL THEN
        RAISE EXCEPTION 'Authentication required.';
    END IF;

    SELECT to_jsonb(p.*)
    INTO v_profile
    FROM public.profiles p
    WHERE p.id = v_uid;

    SELECT to_jsonb(dp.*)
    INTO v_donor_profile
    FROM public.donor_profiles dp
    WHERE dp.user_id = v_uid;

    SELECT COALESCE(jsonb_agg(to_jsonb(cr.*) ORDER BY cr.accepted_at DESC), '[]'::jsonb)
    INTO v_consents
    FROM public.consent_records cr
    WHERE cr.user_id = v_uid;

    SELECT COALESCE(
        jsonb_agg(
            jsonb_build_object(
                'request', to_jsonb(br.*),
                'private_info', to_jsonb(rp.*),
                'documents', COALESCE(
                    (
                        SELECT jsonb_agg(to_jsonb(rd.*))
                        FROM public.request_documents rd
                        WHERE rd.request_id = br.id
                    ),
                    '[]'::jsonb
                )
            )
            ORDER BY br.created_at DESC
        ),
        '[]'::jsonb
    )
    INTO v_requests
    FROM public.blood_requests br
    LEFT JOIN public.request_private rp ON rp.request_id = br.id
    WHERE br.requester_id = v_uid;

    SELECT COALESCE(
        jsonb_agg(
            jsonb_build_object(
                'match_id', dm.id,
                'public_ref', br.public_ref,
                'blood_type_needed', br.blood_type_needed::text,
                'component', br.component::text,
                'hospital_name', br.hospital_name,
                'city', br.city,
                'status', dm.status::text,
                'notified_at', dm.notified_at,
                'responded_at', dm.responded_at,
                'donor_marked_donated_at', dm.donor_marked_donated_at,
                'confirmed_at', dm.confirmed_at
            )
            ORDER BY dm.notified_at DESC
        ),
        '[]'::jsonb
    )
    INTO v_matches
    FROM public.donor_matches dm
    INNER JOIN public.blood_requests br ON br.id = dm.request_id
    WHERE dm.donor_id = v_uid;

    SELECT COALESCE(jsonb_agg(to_jsonb(ar.*) ORDER BY ar.created_at DESC), '[]'::jsonb)
    INTO v_reports
    FROM public.abuse_reports ar
    WHERE ar.reporter_id = v_uid;

    INSERT INTO public.audit_log (actor_id, action, entity, entity_id, metadata)
    VALUES (
        v_uid,
        'personal_data_exported',
        'profiles',
        v_uid,
        jsonb_build_object('exported_at', now())
    );

    RETURN jsonb_build_object(
        'exported_at', now(),
        'user_id', v_uid,
        'profile', v_profile,
        'donor_profile', v_donor_profile,
        'consent_records', v_consents,
        'blood_requests', v_requests,
        'donor_matches', v_matches,
        'abuse_reports', v_reports
    );
END;
$$;

-- 4) RA 10173 Data Privacy Act: account data deletion
CREATE OR REPLACE FUNCTION public.delete_my_account_data()
RETURNS jsonb
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_uid uuid := auth.uid();
    v_role public.user_role;
    v_other_admins integer := 0;
    v_storage_paths text[];
    v_user_hash text;
BEGIN
    IF v_uid IS NULL THEN
        RETURN jsonb_build_object('ok', false, 'error', 'Authentication required.');
    END IF;

    SELECT role INTO v_role FROM public.profiles WHERE id = v_uid;

    IF v_role = 'admin' THEN
        SELECT count(*)::int INTO v_other_admins
        FROM public.profiles
        WHERE role = 'admin' AND id <> v_uid;

        IF v_other_admins = 0 THEN
            RETURN jsonb_build_object(
                'ok', false,
                'error', 'Promote another administrator before deleting the sole admin account.'
            );
        END IF;
    END IF;

    SELECT COALESCE(array_agg(rd.storage_path), ARRAY[]::text[])
    INTO v_storage_paths
    FROM public.request_documents rd
    INNER JOIN public.blood_requests br ON br.id = rd.request_id
    WHERE br.requester_id = v_uid;

    PERFORM set_config('bloodmatch.internal_rpc', 'on', true);

    DELETE FROM public.abuse_reports WHERE reporter_id = v_uid;
    DELETE FROM public.notifications_outbox WHERE user_id = v_uid;
    DELETE FROM public.donor_matches WHERE donor_id = v_uid;
    DELETE FROM public.donor_profiles WHERE user_id = v_uid;
    DELETE FROM public.consent_records WHERE user_id = v_uid;
    DELETE FROM public.blood_requests WHERE requester_id = v_uid;
    DELETE FROM public.profiles WHERE id = v_uid;

    v_user_hash := encode(digest(v_uid::text, 'sha256'), 'hex');

    INSERT INTO public.audit_log (actor_id, action, entity, metadata)
    VALUES (
        NULL,
        'account_deleted_by_user',
        'profiles',
        jsonb_build_object(
            'user_id_sha256', v_user_hash,
            'deleted_documents_count', COALESCE(array_length(v_storage_paths, 1), 0)
        )
    );

    RETURN jsonb_build_object(
        'ok', true,
        'user_id', v_uid,
        'deleted_storage_paths', to_jsonb(COALESCE(v_storage_paths, ARRAY[]::text[]))
    );
END;
$$;

REVOKE ALL ON FUNCTION public.admin_get_audit_log(text, text, integer, integer) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.admin_get_audit_log(text, text, integer, integer) TO authenticated;

REVOKE ALL ON FUNCTION public.purge_expired_request_sensitive_data(integer) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.purge_expired_request_sensitive_data(integer) TO authenticated, service_role;

REVOKE ALL ON FUNCTION public.export_my_personal_data() FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.export_my_personal_data() TO authenticated;

REVOKE ALL ON FUNCTION public.delete_my_account_data() FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.delete_my_account_data() TO authenticated;
