namespace BloodMatch.Web.Models;

/// <summary>
/// Pure C# blood component compatibility rules mirroring public.blood_compatibility in Postgres.
/// </summary>
public static class BloodCompatibility
{
    public static readonly string[] ValidBloodTypes = ["O-", "O+", "A-", "A+", "B-", "B+", "AB-", "AB+"];

    public static bool CanDonate(string? donorBloodType, string? recipientBloodType, string? component)
    {
        if (!TryParseBloodType(donorBloodType, out var donorAbo, out var donorRh)
            || !TryParseBloodType(recipientBloodType, out var recAbo, out var recRh))
        {
            return false;
        }

        var normalizedComponent = component?.Trim().ToLowerInvariant();
        return normalizedComponent switch
        {
            "whole_blood" or "rbc" =>
                (donorAbo == "O" || recAbo == "AB" || recAbo == donorAbo)
                && (recRh == '+' || donorRh == '-'),

            // Plasma ABO compatibility is reversed (AB is universal plasma donor, O receives any ABO); Rh is not restricted.
            "plasma" =>
                donorAbo == "AB" || recAbo == "O" || recAbo == donorAbo,

            // Platelets follow reversed ABO compatibility with Rh-negative protection for Rh- recipients.
            "platelets" =>
                (donorAbo == "AB" || recAbo == "O" || recAbo == donorAbo)
                && (recRh == '+' || donorRh == '-'),

            _ => false
        };
    }

    public static IReadOnlyList<string> GetCompatibleDonorTypes(string? recipientBloodType, string? component) =>
        ValidBloodTypes.Where(d => CanDonate(d, recipientBloodType, component)).ToArray();

    private static bool TryParseBloodType(string? raw, out string aboGroup, out char rh)
    {
        aboGroup = string.Empty;
        rh = '+';
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim().ToUpperInvariant();
        if (trimmed.Length < 2)
        {
            return false;
        }

        var sign = trimmed[^1];
        if (sign is not ('+' or '-'))
        {
            return false;
        }

        var abo = trimmed[..^1];
        if (abo is not ("O" or "A" or "B" or "AB"))
        {
            return false;
        }

        aboGroup = abo;
        rh = sign;
        return true;
    }
}
