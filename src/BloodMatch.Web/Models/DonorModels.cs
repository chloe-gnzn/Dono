using System.ComponentModel.DataAnnotations;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace BloodMatch.Web.Models;

[Table("donor_profiles")]
public sealed class DonorProfileModel : BaseModel
{
    [PrimaryKey("user_id", true)]
    public string UserId { get; set; } = string.Empty;

    [Column("blood_type")]
    public string BloodType { get; set; } = "O+";

    [Column("rh")]
    public string Rh { get; set; } = "+";

    [Column("last_donation_date")]
    public DateOnly? LastDonationDate { get; set; }

    [Column("is_available")]
    public bool IsAvailable { get; set; } = true;

    [Column("date_of_birth")]
    public DateOnly DateOfBirth { get; set; }

    [Column("weight_ok")]
    public bool WeightOk { get; set; }

    [Column("medical_declaration")]
    public bool MedicalDeclaration { get; set; }

    [Column("preferred_city")]
    public string PreferredCity { get; set; } = string.Empty;

    [Column("preferred_province")]
    public string PreferredProvince { get; set; } = string.Empty;

    [Column("search_radius_km")]
    public int SearchRadiusKm { get; set; } = 25;

    [Column("screening_answers")]
    public Dictionary<string, bool>? ScreeningAnswers { get; set; }

    [Column("screening_updated_at")]
    public DateTimeOffset? ScreeningUpdatedAt { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }
}

[Table("donor_matched_requests_view")]
public sealed class DonorMatchedRequestViewModel : BaseModel
{
    [PrimaryKey("match_id", false)]
    public string MatchId { get; set; } = string.Empty;

    [Column("request_id")]
    public string RequestId { get; set; } = string.Empty;

    [Column("donor_id")]
    public string DonorId { get; set; } = string.Empty;

    [Column("match_status")]
    public string MatchStatus { get; set; } = "notified";

    [Column("notified_at")]
    public DateTimeOffset NotifiedAt { get; set; }

    [Column("responded_at")]
    public DateTimeOffset? RespondedAt { get; set; }

    [Column("public_ref")]
    public string PublicRef { get; set; } = string.Empty;

    [Column("blood_type_needed")]
    public string BloodTypeNeeded { get; set; } = string.Empty;

    [Column("component")]
    public string Component { get; set; } = string.Empty;

    [Column("units_needed")]
    public int UnitsNeeded { get; set; }

    [Column("units_fulfilled")]
    public int UnitsFulfilled { get; set; }

    [Column("hospital_name")]
    public string HospitalName { get; set; } = string.Empty;

    [Column("city")]
    public string City { get; set; } = string.Empty;

    [Column("province")]
    public string Province { get; set; } = string.Empty;

    [Column("urgency")]
    public string Urgency { get; set; } = string.Empty;

    [Column("needed_by")]
    public DateTimeOffset NeededBy { get; set; }

    [Column("request_status")]
    public string RequestStatus { get; set; } = string.Empty;

    [Column("request_created_at")]
    public DateTimeOffset RequestCreatedAt { get; set; }

    [Column("donor_marked_donated_at")]
    public DateTimeOffset? DonorMarkedDonatedAt { get; set; }

    [Column("confirmed_at")]
    public DateTimeOffset? ConfirmedAt { get; set; }

    [Column("units_credited")]
    public int UnitsCredited { get; set; } = 1;

    [Column("report_flag")]
    public string? ReportFlag { get; set; }
}

public sealed class DonorProfileFormInput
{
    [Required(ErrorMessage = "Blood type is required.")]
    public string BloodType { get; set; } = "O+";

    [Required(ErrorMessage = "Date of birth is required.")]
    public DateTime DateOfBirthLocal { get; set; } = DateTime.Today.AddYears(-24);

    public DateTime? LastDonationDateLocal { get; set; }

    public bool WeightOk { get; set; }

    public bool IsAvailable { get; set; } = true;

    [Required(ErrorMessage = "Preferred province is required.")]
    public string PreferredProvince { get; set; } = string.Empty;

    [Required(ErrorMessage = "Preferred city is required.")]
    public string PreferredCity { get; set; } = string.Empty;

    [Range(5, 500, ErrorMessage = "Search radius must be between 5 and 500 km.")]
    public int SearchRadiusKm { get; set; } = 25;

    public bool FeelingWellToday { get; set; }
    public bool NoRecentTattooOrSurgery { get; set; }
    public bool NoDisqualifyingCondition { get; set; }
    public bool HospitalDisclaimerAccepted { get; set; }

    public bool PassesScreening =>
        WeightOk
        && FeelingWellToday
        && NoRecentTattooOrSurgery
        && NoDisqualifyingCondition
        && HospitalDisclaimerAccepted;
}

public sealed record DonorEligibilityStatus(
    bool IsAgeEligible,
    int AgeYears,
    bool Is56DayEligible,
    DateOnly? NextEligibleDate,
    int DaysRemaining,
    bool WeightOk,
    bool MedicalDeclaration,
    bool IsAvailable)
{
    public bool ReadyForMatching =>
        IsAgeEligible
        && Is56DayEligible
        && WeightOk
        && MedicalDeclaration
        && IsAvailable;

    public static DonorEligibilityStatus Evaluate(DonorProfileModel profile)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var age = today.Year - profile.DateOfBirth.Year;
        if (profile.DateOfBirth > today.AddYears(-age))
        {
            age--;
        }

        var ageOk = age is >= 16 and <= 65;

        DateOnly? nextDate = profile.LastDonationDate?.AddDays(56);
        var daysRemaining = nextDate is null
            ? 0
            : Math.Max(0, nextDate.Value.DayNumber - today.DayNumber);

        return new DonorEligibilityStatus(
            IsAgeEligible: ageOk,
            AgeYears: age,
            Is56DayEligible: daysRemaining == 0,
            NextEligibleDate: nextDate,
            DaysRemaining: daysRemaining,
            WeightOk: profile.WeightOk,
            MedicalDeclaration: profile.MedicalDeclaration,
            IsAvailable: profile.IsAvailable);
    }
}

public sealed record DonorActionResult(
    bool Succeeded,
    DonorProfileModel? Profile = null,
    string? ErrorMessage = null);
