-- Integration test for Row Level Security (RLS) policies in Supabase SQL Editor.
-- Verifies that donors and non-owners cannot access private patient data (request_private),
-- hospital documents (request_documents), audit logs, or admin/moderation RPCs.
-- Runs cleanly inside a transaction that rolls back at the end.

BEGIN;

DO $$
DECLARE
    v_req_user_1 uuid := gen_random_uuid();
    v_req_user_2 uuid := gen_random_uuid();
    v_donor_user uuid := gen_random_uuid();
    v_mod_user   uuid := gen_random_uuid();
    v_request_id uuid := gen_random_uuid();
    v_count integer;
    v_blocked boolean;
BEGIN
    -- Bypass open-request limit just in case
    INSERT INTO auth.users (id, email, raw_user_meta_data, aud, role)
    VALUES
        (v_req_user_1, 'rls_req1_' || v_req_user_1 || '@bloodmatch.test', '{"role":"requester","full_name":"Req One"}', 'authenticated', 'authenticated'),
        (v_req_user_2, 'rls_req2_' || v_req_user_2 || '@bloodmatch.test', '{"role":"requester","full_name":"Req Two"}', 'authenticated', 'authenticated'),
        (v_donor_user, 'rls_donor_' || v_donor_user || '@bloodmatch.test', '{"role":"donor","full_name":"Test Donor"}', 'authenticated', 'authenticated'),
        (v_mod_user,   'rls_mod_'   || v_mod_user   || '@bloodmatch.test', '{"role":"moderator","full_name":"Test Mod"}', 'authenticated', 'authenticated');

    UPDATE public.profiles SET role = 'moderator' WHERE id = v_mod_user;

    INSERT INTO public.blood_requests
        (id, public_ref, requester_id, blood_type_needed, component, units_needed, hospital_name, city, province, urgency, needed_by, status)
    VALUES
        (v_request_id, 'BR-RLS-TEST1', v_req_user_1, 'O+', 'rbc', 1, 'PGH', 'Manila', 'Metro Manila', 'urgent', now() + interval '1 day', 'matching');

    INSERT INTO public.request_private
        (request_id, patient_name, patient_relationship, ward_room, contact_number, notes)
    VALUES
        (v_request_id, 'Confidential Patient', 'Sibling', 'Ward 4B', '+639171234567', 'Sensitive clinical note');

    INSERT INTO public.request_documents (request_id, storage_path)
    VALUES (v_request_id, v_req_user_1::text || '/' || v_request_id::text || '/slip.jpg');

    INSERT INTO public.donor_matches (request_id, donor_id, status)
    VALUES (v_request_id, v_donor_user, 'notified');

    -- -----------------------------------------------------------------------
    -- Test 1: Impersonate the matched DONOR
    -- -----------------------------------------------------------------------
    SET LOCAL ROLE authenticated;
    PERFORM set_config('request.jwt.claims', json_build_object('sub', v_donor_user::text, 'role', 'authenticated')::text, true);

    -- 1a) Donor MUST NOT see request_private rows
    SELECT count(*) INTO v_count
    FROM public.request_private
    WHERE request_id = v_request_id;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'RLS FAILURE: Donor was able to read request_private (% rows).', v_count;
    END IF;

    -- 1b) Donor MUST NOT see request_documents rows
    SELECT count(*) INTO v_count
    FROM public.request_documents
    WHERE request_id = v_request_id;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'RLS FAILURE: Donor was able to read request_documents (% rows).', v_count;
    END IF;

    -- 1c) Donor MUST NOT see audit_log rows directly
    SELECT count(*) INTO v_count
    FROM public.audit_log;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'RLS FAILURE: Donor was able to read audit_log (% rows).', v_count;
    END IF;

    -- 1d) Donor MUST BE ABLE to read anonymized match via donor_matched_requests_view
    SELECT count(*) INTO v_count
    FROM public.donor_matched_requests_view
    WHERE request_id = v_request_id AND public_ref = 'BR-RLS-TEST1';
    IF v_count <> 1 THEN
        RAISE EXCEPTION 'RLS FAILURE: Matched donor expected 1 row in donor_matched_requests_view, got %.', v_count;
    END IF;

    -- 1e) Donor MUST NOT be allowed to call admin_get_audit_log
    v_blocked := false;
    BEGIN
        PERFORM public.admin_get_audit_log();
    EXCEPTION WHEN OTHERS THEN
        v_blocked := true;
    END;
    IF NOT v_blocked THEN
        RAISE EXCEPTION 'RLS FAILURE: Donor was able to call admin_get_audit_log().';
    END IF;

    -- -----------------------------------------------------------------------
    -- Test 2: Impersonate ANOTHER REQUESTER (v_req_user_2)
    -- -----------------------------------------------------------------------
    PERFORM set_config('request.jwt.claims', json_build_object('sub', v_req_user_2::text, 'role', 'authenticated')::text, true);

    SELECT count(*) INTO v_count
    FROM public.request_private
    WHERE request_id = v_request_id;
    IF v_count <> 0 THEN
        RAISE EXCEPTION 'RLS FAILURE: Other requester read someone else''s request_private.';
    END IF;

    -- -----------------------------------------------------------------------
    -- Test 3: Impersonate MODERATOR
    -- -----------------------------------------------------------------------
    PERFORM set_config('request.jwt.claims', json_build_object('sub', v_mod_user::text, 'role', 'authenticated')::text, true);

    SELECT count(*) INTO v_count
    FROM public.request_private
    WHERE request_id = v_request_id;
    IF v_count <> 1 THEN
        RAISE EXCEPTION 'RLS FAILURE: Moderator could not read request_private (got % rows).', v_count;
    END IF;

    RESET ROLE;
    RAISE NOTICE 'ALL RLS SECURITY TESTS PASSED: donor and cross-requester isolation verified.';
END $$;

ROLLBACK;
