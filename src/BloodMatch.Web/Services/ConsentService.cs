using System.Security.Cryptography;
using System.Text.Json;
using BloodMatch.Web.Models;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using static Supabase.Postgrest.Constants;

namespace BloodMatch.Web.Services;

public sealed class ConsentService(
    Supabase.Client supabase,
    ProtectedLocalStorage localStorage,
    ILogger<ConsentService> logger)
{
    private const string StorageKey = "bloodmatch.onboarding.consent";

    private PendingOnboardingConsent? _inMemoryPending;

    public static IReadOnlyList<string> GetRequiredTypesForRole(UserRole role) => role switch
    {
        UserRole.Donor => ["data_processing", "terms_of_service", "donor_eligibility_declaration"],
        UserRole.Requester => ["data_processing", "terms_of_service", "requester_declaration"],
        _ => []
    };

    public async Task<IReadOnlyList<ConsentClause>> GetClausesForRoleAsync(UserRole role)
    {
        var requiredTypes = GetRequiredTypesForRole(role);
        if (requiredTypes.Count == 0)
        {
            return [];
        }

        Dictionary<string, ConsentDocumentModel> byType = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            var response = await supabase
                .From<ConsentDocumentModel>()
                .Filter("is_active", Operator.Equals, "true")
                .Get();

            foreach (var doc in response.Models)
            {
                if (!string.IsNullOrWhiteSpace(doc.ConsentType))
                {
                    byType[doc.ConsentType] = doc;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load consent_documents from Supabase; falling back to built-in placeholders.");
        }

        var result = new List<ConsentClause>(requiredTypes.Count);
        foreach (var type in requiredTypes)
        {
            var fallback = GetFallbackClause(type);
            if (byType.TryGetValue(type, out var doc) && !string.IsNullOrWhiteSpace(doc.BodyMarkdown))
            {
                result.Add(new ConsentClause(
                    ConsentType: doc.ConsentType,
                    Version: string.IsNullOrWhiteSpace(doc.Version) ? fallback.Version : doc.Version,
                    Title: string.IsNullOrWhiteSpace(doc.Title) ? fallback.Title : doc.Title,
                    Summary: string.IsNullOrWhiteSpace(doc.Summary) ? fallback.Summary : doc.Summary,
                    BodyText: doc.BodyMarkdown,
                    CheckboxLabel: fallback.CheckboxLabel));
            }
            else
            {
                result.Add(fallback);
            }
        }

        return result;
    }

    public async Task SaveAcceptedConsentsAsync(UserRole role, IReadOnlyList<ConsentClause> clauses)
    {
        var now = DateTimeOffset.UtcNow;
        var items = clauses
            .Select(c => new AcceptedConsentEntry(c.ConsentType, c.Version, now))
            .ToArray();

        var pending = new PendingOnboardingConsent(role, now, items);
        _inMemoryPending = pending;

        try
        {
            await localStorage.SetAsync(StorageKey, pending);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async Task<PendingOnboardingConsent?> GetPendingConsentAsync()
    {
        if (_inMemoryPending is not null)
        {
            return _inMemoryPending;
        }

        try
        {
            var result = await localStorage.GetAsync<PendingOnboardingConsent>(StorageKey);
            if (result.Success && result.Value is not null)
            {
                _inMemoryPending = result.Value;
            }
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (CryptographicException)
        {
            await ClearPendingConsentAsync();
            return null;
        }

        return _inMemoryPending;
    }

    public async Task<bool> HasAcceptedRequiredConsentsAsync(UserRole role)
    {
        var required = GetRequiredTypesForRole(role);
        if (required.Count == 0)
        {
            return false;
        }

        var pending = await GetPendingConsentAsync();
        if (pending is null || pending.Role != role)
        {
            return false;
        }

        var acceptedTypes = pending.Items
            .Select(i => i.ConsentType)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return required.All(acceptedTypes.Contains);
    }

    public async Task<string> GetSerializedConsentsForSignupAsync(UserRole role)
    {
        var pending = await GetPendingConsentAsync();
        if (pending is null || pending.Role != role)
        {
            return "[]";
        }

        return JsonSerializer.Serialize(pending.Items);
    }

    public async Task RecordPendingConsentsForCurrentUserAsync()
    {
        var user = supabase.Auth.CurrentUser;
        if (user is null || string.IsNullOrWhiteSpace(user.Id))
        {
            return;
        }

        var pending = await GetPendingConsentAsync();
        if (pending is null || pending.Items.Count == 0)
        {
            return;
        }

        try
        {
            var existingResp = await supabase
                .From<ConsentRecordModel>()
                .Filter("user_id", Operator.Equals, user.Id)
                .Get();

            var existingKeys = existingResp.Models
                .Select(m => $"{m.ConsentType}:{m.Version}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missing = pending.Items
                .Where(item => !existingKeys.Contains($"{item.ConsentType}:{item.Version}"))
                .Select(item => new ConsentRecordModel
                {
                    UserId = user.Id,
                    ConsentType = item.ConsentType,
                    Version = item.Version,
                    AcceptedAt = item.AcceptedAtUtc
                })
                .ToList();

            if (missing.Count > 0)
            {
                await supabase.From<ConsentRecordModel>().Insert(missing);
            }

            await ClearPendingConsentAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to write consent_records for user {UserId}.", user.Id);
        }
    }

    public async Task ClearPendingConsentAsync()
    {
        _inMemoryPending = null;
        try
        {
            await localStorage.DeleteAsync(StorageKey);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static ConsentClause GetFallbackClause(string consentType) => consentType switch
    {
        "data_processing" => new(
            ConsentType: "data_processing",
            Version: "1.0",
            Title: "Data Privacy Consent (RA 10173)",
            Summary: "Consent under the Philippine Data Privacy Act of 2012 (RA 10173).",
            BodyText: "[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n" +
                      "1. Purpose of Processing\n" +
                      "In accordance with the Philippine Data Privacy Act of 2012 (Republic Act No. 10173) and its Implementing Rules and Regulations, BloodMatch collects and processes your personal information (full name, contact details, city/province, and role-specific blood matching records) solely to coordinate voluntary, non-commercial blood donations.\n\n" +
                      "2. Separation of Patient Data\n" +
                      "For requesters, patient identifying details (patient name, ward/room, and direct contact number) are stored separately from public request summaries and are restricted to your account and verified moderators reviewing the hospital slip.\n\n" +
                      "3. Donor Privacy\n" +
                      "Your contact details are never sold or shared with third-party marketers. Match notifications are sent solely to coordinate verified hospital needs.\n\n" +
                      "4. Data Subject Rights\n" +
                      "You retain the right to be informed, access, rectify, or request deletion of your personal data, subject to statutory audit and safety record retention requirements.",
            CheckboxLabel: "I have read and consent to the collection and processing of my data under RA 10173."),

        "terms_of_service" => new(
            ConsentType: "terms_of_service",
            Version: "1.0",
            Title: "Non-Commercial & No-Sale Acknowledgement (RA 7719)",
            Summary: "Compliance with the National Blood Services Act of 1994 (RA 7719).",
            BodyText: "[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n" +
                      "1. Strictly Voluntary & Non-Commercial\n" +
                      "Pursuant to the National Blood Services Act of 1994 (Republic Act No. 7719), human blood is not a commodity for sale. BloodMatch operates strictly as a zero-fee community coordination intermediary.\n\n" +
                      "2. Prohibited Conduct\n" +
                      "Offering, soliciting, demanding, or accepting money, fees, gifts, or commercial compensation in exchange for blood units, blood components, or donor referrals is strictly prohibited and grounds for immediate account termination.\n\n" +
                      "3. Hospital Blood Bank Authority\n" +
                      "All blood collection, screening, crossmatching, and transfusion procedures occur exclusively at licensed hospitals and authorized blood service facilities.",
            CheckboxLabel: "I acknowledge that BloodMatch is strictly non-commercial and blood cannot be bought or sold (RA 7719)."),

        "requester_declaration" => new(
            ConsentType: "requester_declaration",
            Version: "1.0",
            Title: "Requester Truthfulness Declaration & Penalty Notice",
            Summary: "Declaration of genuine medical need and consequences for fake requests.",
            BodyText: "[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n" +
                      "1. Authenticity of Blood Request\n" +
                      "I solemnly declare that any blood request I submit on BloodMatch is genuine, accurately reflects a real patient's medical need, and is supported by an authentic, unaltered hospital blood request slip.\n\n" +
                      "2. Non-Solicitation\n" +
                      "I confirm that no blood obtained through volunteer donors matched on this platform will be sold, traded, or diverted for commercial gain.\n\n" +
                      "3. Penalties for Fraudulent Requests\n" +
                      "I understand that submitting fabricated documents, impersonating a patient or family member, or abusing donor contact privileges will result in immediate account suspension, permanent ban, audit logging, and possible referral to hospital authorities or law enforcement.",
            CheckboxLabel: "I declare that all requests I submit will be truthful and I understand the penalties for fake requests."),

        "donor_eligibility_declaration" => new(
            ConsentType: "donor_eligibility_declaration",
            Version: "1.0",
            Title: "Volunteer Donor & Medical-Screening Acknowledgement",
            Summary: "Voluntary donation and hospital blood bank screening acknowledgement.",
            BodyText: "[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]\n\n" +
                      "1. Voluntary Participation\n" +
                      "I acknowledge that my participation as a blood donor on BloodMatch is 100% voluntary, uncompensated, and given freely without expectation of financial reward.\n\n" +
                      "2. Accuracy of Self-Reported Eligibility\n" +
                      "I agree to provide truthful information regarding my blood type, donation history, general health declaration, and location so compatible requests can be matched safely.\n\n" +
                      "3. Final Hospital Medical Screening\n" +
                      "I understand that receiving a match notification on BloodMatch does not guarantee eligibility to donate. Licensed blood bank physicians and medical technologists at the receiving hospital conduct the final physical exam, hemoglobin check, and screening prior to any donation.",
            CheckboxLabel: "I confirm my participation is voluntary and understand final medical screening is performed by the hospital."),

        _ => new(consentType, "1.0", consentType, string.Empty, "[LEGAL PLACEHOLDER — PENDING LAWYER REVIEW]", "I accept this agreement.")
    };
}
