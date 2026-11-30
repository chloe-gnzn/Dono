BEGIN;

DO $$
DECLARE
    v_req_user uuid := '00000000-0000-0000-0000-00000000a001';
    v_req_user_2 uuid := '00000000-0000-0000-0000-00000000a002';
    v_donor_o_neg uuid := '00000000-0000-0000-0000-00000000b001';
    v_donor_o_pos uuid := '00000000-0000-0000-0000-00000000b002';
    v_donor_ab_neg uuid := '00000000-0000-0000-0000-00000000b003';
    v_donor_ab_pos uuid := '00000000-0000-0000-0000-00000000b004';
    v_donor_cooldown uuid := '00000000-0000-0000-0000-00000000b005';
    v_donor_unavail uuid := '00000000-0000-0000-0000-00000000b006';
    v_donor_prov uuid := '00000000-0000-0000-0000-00000000b007';

    v_req_oneg_rbc uuid := '00000000-0000-0000-0000-00000000c001';
    v_req_apos_rbc uuid := '00000000-0000-0000-0000-00000000c002';
    v_req_oneg_plasma uuid := '00000000-0000-0000-0000-00000000c003';
    v_req_abpos_plasma uuid := '00000000-0000-0000-0000-00000000c004';
    v_req_oneg_platelets uuid := '00000000-0000-0000-0000-00000000c005';

    v_matched uuid[];
BEGIN
    INSERT INTO auth.users (id, email)
    VALUES
        (v_req_user, 'test-req@bloodmatch.local'),
        (v_req_user_2, 'test-req2@bloodmatch.local'),
        (v_donor_o_neg, 'test-oneg@bloodmatch.local'),
        (v_donor_o_pos, 'test-opos@bloodmatch.local'),
        (v_donor_ab_neg, 'test-abneg@bloodmatch.local'),
        (v_donor_ab_pos, 'test-abpos@bloodmatch.local'),
        (v_donor_cooldown, 'test-cool@bloodmatch.local'),
        (v_donor_unavail, 'test-unavail@bloodmatch.local'),
        (v_donor_prov, 'test-prov@bloodmatch.local')
    ON CONFLICT (id) DO NOTHING;

    INSERT INTO public.profiles (id, role, full_name, city, province)
    VALUES
        (v_req_user, 'requester', 'Test Requester', 'Manila', 'Metro Manila'),
        (v_req_user_2, 'requester', 'Test Requester 2', 'Manila', 'Metro Manila'),
        (v_donor_o_neg, 'donor', 'Donor O-', 'Manila', 'Metro Manila'),
        (v_donor_o_pos, 'donor', 'Donor O+', 'Manila', 'Metro Manila'),
        (v_donor_ab_neg, 'donor', 'Donor AB-', 'Manila', 'Metro Manila'),
        (v_donor_ab_pos, 'donor', 'Donor AB+', 'Manila', 'Metro Manila'),
        (v_donor_cooldown, 'donor', 'Donor Cooldown', 'Manila', 'Metro Manila'),
        (v_donor_unavail, 'donor', 'Donor Unavailable', 'Manila', 'Metro Manila'),
        (v_donor_prov, 'donor', 'Donor Province', 'Quezon City', 'Metro Manila')
    ON CONFLICT (id) DO NOTHING;

    INSERT INTO public.donor_profiles
        (user_id, blood_type, rh, last_donation_date, is_available, date_of_birth, weight_ok, medical_declaration, preferred_city, preferred_province)
    VALUES
        (v_donor_o_neg, 'O-', '-', CURRENT_DATE - 90, true, CURRENT_DATE - interval '25 years', true, true, 'Manila', 'Metro Manila'),
        (v_donor_o_pos, 'O+', '+', NULL, true, CURRENT_DATE - interval '28 years', true, true, 'Manila', 'Metro Manila'),
        (v_donor_ab_neg, 'AB-', '-', NULL, true, CURRENT_DATE - interval '30 years', true, true, 'Manila', 'Metro Manila'),
        (v_donor_ab_pos, 'AB+', '+', NULL, true, CURRENT_DATE - interval '32 years', true, true, 'Manila', 'Metro Manila'),
        (v_donor_cooldown, 'O-', '-', CURRENT_DATE - 20, true, CURRENT_DATE - interval '26 years', true, true, 'Manila', 'Metro Manila'),
        (v_donor_unavail, 'O-', '-', NULL, false, CURRENT_DATE - interval '29 years', true, true, 'Manila', 'Metro Manila'),
        (v_donor_prov, 'O-', '-', NULL, true, CURRENT_DATE - interval '27 years', true, true, 'Quezon City', 'Metro Manila')
    ON CONFLICT (user_id) DO NOTHING;

    INSERT INTO public.blood_requests
        (id, public_ref, requester_id, blood_type_needed, component, units_needed, hospital_name, city, province, urgency, needed_by, status)
    VALUES
        (v_req_oneg_rbc, 'BR-TEST-0001', v_req_user, 'O-', 'rbc', 1, 'PGH', 'Manila', 'Metro Manila', 'critical', now() + interval '1 day', 'approved'),
        (v_req_apos_rbc, 'BR-TEST-0002', v_req_user, 'A+', 'rbc', 1, 'PGH', 'Manila', 'Metro Manila', 'urgent', now() + interval '1 day', 'approved'),
        (v_req_oneg_plasma, 'BR-TEST-0003', v_req_user, 'O-', 'plasma', 1, 'PGH', 'Manila', 'Metro Manila', 'urgent', now() + interval '1 day', 'approved'),
        (v_req_abpos_plasma, 'BR-TEST-0004', v_req_user_2, 'AB+', 'plasma', 1, 'PGH', 'Manila', 'Metro Manila', 'urgent', now() + interval '1 day', 'approved'),
        (v_req_oneg_platelets, 'BR-TEST-0005', v_req_user_2, 'O-', 'platelets', 1, 'PGH', 'Manila', 'Metro Manila', 'urgent', now() + interval '1 day', 'approved');

    -- Test 1: O- RBC recipient accepts ONLY eligible O- donors; excludes O+, cooldown (<56d), and unavailable.
    -- Also verifies same-city donor ranks before province-only donor.
    SELECT array_agg(donor_id ORDER BY proximity_rank ASC)
    INTO v_matched
    FROM public.find_compatible_donors(v_req_oneg_rbc, 10);

    IF v_matched IS DISTINCT FROM ARRAY[v_donor_o_neg, v_donor_prov] THEN
        RAISE EXCEPTION 'Test 1 failed (O- RBC edge case): got %', v_matched;
    END IF;

    -- Test 2: A+ RBC recipient accepts O- and O+ (universal/Rh+ compatible) and excludes AB-/AB+.
    SELECT array_agg(donor_id) INTO v_matched
    FROM public.find_compatible_donors(v_req_apos_rbc, 10);

    IF NOT (v_donor_o_neg = ANY(v_matched) AND v_donor_o_pos = ANY(v_matched))
       OR (v_donor_ab_neg = ANY(v_matched) OR v_donor_ab_pos = ANY(v_matched)) THEN
        RAISE EXCEPTION 'Test 2 failed (A+ RBC compatibility): got %', v_matched;
    END IF;

    -- Test 3: Plasma inversion — O- recipient accepts plasma from ALL ABO/Rh types (including AB+ and AB-).
    SELECT array_agg(donor_id) INTO v_matched
    FROM public.find_compatible_donors(v_req_oneg_plasma, 10);

    IF NOT (v_donor_ab_pos = ANY(v_matched) AND v_donor_ab_neg = ANY(v_matched) AND v_donor_o_pos = ANY(v_matched) AND v_donor_o_neg = ANY(v_matched)) THEN
        RAISE EXCEPTION 'Test 3 failed (O- plasma universal recipient): got %', v_matched;
    END IF;

    -- Test 4: Plasma inversion — AB+ recipient accepts ONLY AB+ and AB- plasma (NOT O- or O+).
    SELECT array_agg(donor_id) INTO v_matched
    FROM public.find_compatible_donors(v_req_abpos_plasma, 10);

    IF NOT (v_donor_ab_pos = ANY(v_matched) AND v_donor_ab_neg = ANY(v_matched))
       OR (v_donor_o_neg = ANY(v_matched) OR v_donor_o_pos = ANY(v_matched)) THEN
        RAISE EXCEPTION 'Test 4 failed (AB+ plasma reversed compatibility): got %', v_matched;
    END IF;

    -- Test 5: Platelets for O- recipient — reversed ABO + Rh- protection (AB- & O- allowed; AB+ & O+ excluded).
    SELECT array_agg(donor_id) INTO v_matched
    FROM public.find_compatible_donors(v_req_oneg_platelets, 10);

    IF NOT (v_donor_ab_neg = ANY(v_matched) AND v_donor_o_neg = ANY(v_matched))
       OR (v_donor_ab_pos = ANY(v_matched) OR v_donor_o_pos = ANY(v_matched)) THEN
        RAISE EXCEPTION 'Test 5 failed (O- platelets Rh protection): got %', v_matched;
    END IF;

    -- Test 6: Wave cap & exclusion of already-matched/declined donors.
    INSERT INTO public.donor_matches (request_id, donor_id, status)
    VALUES (v_req_oneg_rbc, v_donor_o_neg, 'declined');

    SELECT array_agg(donor_id) INTO v_matched
    FROM public.find_compatible_donors(v_req_oneg_rbc, 1);

    IF v_matched IS DISTINCT FROM ARRAY[v_donor_prov] THEN
        RAISE EXCEPTION 'Test 6 failed (declined donor exclusion + wave cap): got %', v_matched;
    END IF;

    RAISE NOTICE 'ALL PHASE 6 MATCHING SQL UNIT TESTS PASSED.';
END;
$$;

ROLLBACK;
