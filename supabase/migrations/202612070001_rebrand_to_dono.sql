-- Idempotent rebrand of stored consent documents from BloodMatch to Dono
-- for databases where earlier migrations (202611260003 / 202611260005) were already applied.

UPDATE public.consent_documents
SET
    title = replace(title, 'BloodMatch', 'Dono'),
    summary = replace(summary, 'BloodMatch', 'Dono'),
    body_markdown = replace(body_markdown, 'BloodMatch', 'Dono')
WHERE
    title LIKE '%BloodMatch%'
    OR summary LIKE '%BloodMatch%'
    OR body_markdown LIKE '%BloodMatch%';
