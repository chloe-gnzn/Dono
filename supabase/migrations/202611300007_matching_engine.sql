CREATE OR REPLACE FUNCTION public.find_compatible_donors(
    p_request_id uuid,
    p_wave_limit integer DEFAULT 15
)
RETURNS TABLE (
    donor_id uuid,
    blood_type public.blood_type,
    preferred_city text,
    preferred_province text,
    proximity_rank integer,
    last_notified_at timestamptz
)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_req public.blood_requests%ROWTYPE;
BEGIN
    SELECT * INTO v_req
    FROM public.blood_requests
    WHERE id = p_request_id;

    IF NOT FOUND THEN
        RETURN;
    END IF;

    RETURN QUERY
    SELECT
        dp.user_id AS donor_id,
        dp.blood_type,
        dp.preferred_city,
        dp.preferred_province,
        CASE
            WHEN lower(trim(dp.preferred_city)) = lower(trim(v_req.city)) THEN 0
            ELSE 1
        END AS proximity_rank,
        (
            SELECT max(dm_hist.notified_at)
            FROM public.donor_matches dm_hist
            WHERE dm_hist.donor_id = dp.user_id
        ) AS last_notified_at
    FROM public.donor_profiles dp
    INNER JOIN public.blood_compatibility bc
        ON bc.recipient_type = v_req.blood_type_needed
       AND bc.component = v_req.component
       AND bc.donor_type = dp.blood_type
    WHERE dp.user_id <> v_req.requester_id
      AND dp.is_available = true
      AND dp.weight_ok = true
      AND dp.medical_declaration = true
      AND (dp.last_donation_date IS NULL OR dp.last_donation_date <= (CURRENT_DATE - 56))
      AND date_part('year', age(CURRENT_DATE, dp.date_of_birth)) BETWEEN 16 AND 65
      AND (
          lower(trim(dp.preferred_city)) = lower(trim(v_req.city))
          OR lower(trim(dp.preferred_province)) = lower(trim(v_req.province))
      )
      AND NOT EXISTS (
          SELECT 1
          FROM public.donor_matches dm_existing
          WHERE dm_existing.request_id = p_request_id
            AND dm_existing.donor_id = dp.user_id
      )
    ORDER BY
        proximity_rank ASC,
        last_notified_at ASC NULLS FIRST,
        dp.created_at ASC
    LIMIT GREATEST(1, LEAST(p_wave_limit, 50));
END;
$$;

REVOKE ALL ON FUNCTION public.find_compatible_donors(uuid, integer) FROM PUBLIC, anon;
GRANT EXECUTE ON FUNCTION public.find_compatible_donors(uuid, integer) TO service_role;
