INSERT INTO storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
VALUES (
    'request-documents',
    'request-documents',
    false,
    5242880,
    ARRAY['image/jpeg', 'image/png', 'image/webp', 'application/pdf']
)
ON CONFLICT (id) DO UPDATE SET
    public = EXCLUDED.public,
    file_size_limit = EXCLUDED.file_size_limit,
    allowed_mime_types = EXCLUDED.allowed_mime_types;

GRANT SELECT, INSERT, DELETE ON public.request_documents TO authenticated;

DROP POLICY IF EXISTS "request_documents_bucket_insert_own" ON storage.objects;
CREATE POLICY "request_documents_bucket_insert_own"
    ON storage.objects FOR INSERT
    TO authenticated
    WITH CHECK (
        bucket_id = 'request-documents'
        AND (storage.foldername(name))[1] = auth.uid()::text
    );

DROP POLICY IF EXISTS "request_documents_bucket_select_owner_or_mod" ON storage.objects;
CREATE POLICY "request_documents_bucket_select_owner_or_mod"
    ON storage.objects FOR SELECT
    TO authenticated
    USING (
        bucket_id = 'request-documents'
        AND (
            (storage.foldername(name))[1] = auth.uid()::text
            OR public.is_moderator_or_admin()
        )
    );

DROP POLICY IF EXISTS "request_documents_bucket_delete_own" ON storage.objects;
CREATE POLICY "request_documents_bucket_delete_own"
    ON storage.objects FOR DELETE
    TO authenticated
    USING (
        bucket_id = 'request-documents'
        AND (storage.foldername(name))[1] = auth.uid()::text
    );
