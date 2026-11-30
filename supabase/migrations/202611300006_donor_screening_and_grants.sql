ALTER TABLE public.donor_profiles
    ADD COLUMN IF NOT EXISTS screening_answers jsonb NOT NULL DEFAULT '{}'::jsonb,
    ADD COLUMN IF NOT EXISTS screening_updated_at timestamptz;

GRANT SELECT, INSERT, UPDATE ON public.donor_profiles TO authenticated;
GRANT SELECT ON public.donor_matched_requests_view TO authenticated;
