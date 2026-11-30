GRANT SELECT ON public.consent_documents TO anon, authenticated;
GRANT SELECT, INSERT ON public.consent_records TO authenticated;

CREATE UNIQUE INDEX IF NOT EXISTS idx_consent_records_user_type_version
    ON public.consent_records (user_id, consent_type, version);

INSERT INTO public.consent_documents (consent_type, version, title, summary, body_markdown, is_active) VALUES
    (
        'data_processing',
        '1.0',
        'Data Privacy Consent (RA 10173)',
        'Consent under the Philippine Data Privacy Act of 2012 (RA 10173). [Legal Placeholder]',
        E'[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n1. Purpose of Processing\nIn accordance with the Philippine Data Privacy Act of 2012 (Republic Act No. 10173) and its Implementing Rules and Regulations, BloodMatch collects and processes your personal information (full name, contact details, city/province, and role-specific blood matching records) solely to coordinate voluntary, non-commercial blood donations.\n\n2. Separation of Patient Data\nFor requesters, patient identifying details (patient name, ward/room, and direct contact number) are stored separately from public request summaries and are restricted to your account and verified moderators reviewing the hospital slip.\n\n3. Donor Privacy\nFor donors, your personal contact information is never sold or shared with third-party marketers. Compatible match notifications are generated solely to connect you with verified hospital needs.\n\n4. Data Subject Rights\nYou retain the right to be informed, access, rectify, or request erasure of your personal data, subject to statutory audit and safety record retention obligations.',
        true
    ),
    (
        'terms_of_service',
        '1.0',
        'Non-Commercial & No-Sale Acknowledgement (RA 7719)',
        'Compliance with the National Blood Services Act of 1994 (RA 7719). [Legal Placeholder]',
        E'[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n1. Strictly Voluntary & Non-Commercial\nPursuant to the National Blood Services Act of 1994 (Republic Act No. 7719), human blood is not a commodity for sale. BloodMatch operates strictly as a zero-fee community coordination intermediary.\n\n2. Prohibited Conduct\nOffering, soliciting, demanding, or accepting money, fees, gifts, or commercial compensation in exchange for blood units, blood components, or donor referrals is strictly prohibited and grounds for immediate account termination and reporting.\n\n3. Hospital Blood Bank Authority\nAll blood collection, screening, crossmatching, and transfusion procedures occur exclusively at licensed hospitals and Department of Health / Philippine Red Cross authorized blood service facilities.',
        true
    ),
    (
        'requester_declaration',
        '1.0',
        'Requester Truthfulness Declaration & Penalty Notice',
        'Declaration of genuine need and consequences for falsified requests. [Legal Placeholder]',
        E'[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n1. Authenticity of Blood Request\nI solemnly declare that any blood request I submit on BloodMatch is genuine, accurately reflects a real patient''s medical need, and is supported by an authentic, unaltered hospital blood request slip.\n\n2. Non-Solicitation\nI confirm that no blood obtained through volunteer donors matched on this platform will be sold, traded, or diverted for commercial gain.\n\n3. Penalties for Fraudulent Requests\nI understand that submitting fabricated documents, impersonating a patient or family member, or abusing donor contact privileges will result in immediate account suspension, permanent ban, audit logging, and possible referral to hospital authorities or law enforcement under applicable Philippine laws.',
        true
    ),
    (
        'donor_eligibility_declaration',
        '1.0',
        'Volunteer Donor & Medical-Screening Acknowledgement',
        'Voluntary donation and hospital screening acknowledgement. [Legal Placeholder]',
        E'[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n1. Voluntary Participation\nI acknowledge that my participation as a blood donor on BloodMatch is 100% voluntary, uncompensated, and given freely without expectation of financial reward.\n\n2. Accuracy of Self-Reported Eligibility\nI agree to provide truthful information regarding my blood type, donation history, general health declaration, and location so compatible requests can be matched safely.\n\n3. Final Hospital Medical Screening\nI understand that receiving a match notification on BloodMatch does not guarantee eligibility to donate. Licensed blood bank physicians and medical technologists at the receiving hospital conduct the final physical exam, hemoglobin check, and infectious-disease screening before any donation is accepted.',
        true
    )
ON CONFLICT (consent_type, version) DO UPDATE SET
    title = EXCLUDED.title,
    summary = EXCLUDED.summary,
    body_markdown = EXCLUDED.body_markdown,
    is_active = EXCLUDED.is_active;

CREATE OR REPLACE FUNCTION public.handle_new_user()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_requested_role text;
    v_role public.user_role;
    v_consents jsonb;
    v_item jsonb;
    v_consent_type text;
    v_version text;
BEGIN
    v_requested_role := lower(coalesce(NEW.raw_user_meta_data ->> 'role', 'requester'));

    v_role := CASE
        WHEN v_requested_role = 'donor' THEN 'donor'::public.user_role
        ELSE 'requester'::public.user_role
    END;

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
