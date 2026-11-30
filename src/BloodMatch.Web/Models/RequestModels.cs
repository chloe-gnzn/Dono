using System.ComponentModel.DataAnnotations;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace BloodMatch.Web.Models;

[Table("blood_requests")]
public sealed class BloodRequestModel : BaseModel
{
    [PrimaryKey("id", false)]
    public string? Id { get; set; }

    [Column("public_ref")]
    public string PublicRef { get; set; } = string.Empty;

    [Column("requester_id")]
    public string RequesterId { get; set; } = string.Empty;

    [Column("blood_type_needed")]
    public string BloodTypeNeeded { get; set; } = "O+";

    [Column("component")]
    public string Component { get; set; } = "whole_blood";

    [Column("units_needed")]
    public int UnitsNeeded { get; set; } = 1;

    [Column("units_fulfilled")]
    public int UnitsFulfilled { get; set; }

    [Column("hospital_name")]
    public string HospitalName { get; set; } = string.Empty;

    [Column("city")]
    public string City { get; set; } = string.Empty;

    [Column("province")]
    public string Province { get; set; } = string.Empty;

    [Column("urgency")]
    public string Urgency { get; set; } = "urgent";

    [Column("needed_by")]
    public DateTimeOffset NeededBy { get; set; }

    [Column("status")]
    public string Status { get; set; } = "pending_verification";

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }

    public RequestStatus ToRequestStatus() => BloodRequestLabels.ParseStatus(Status);
}

[Table("request_private")]
public sealed class RequestPrivateModel : BaseModel
{
    [PrimaryKey("request_id", true)]
    public string RequestId { get; set; } = string.Empty;

    [Column("patient_name")]
    public string PatientName { get; set; } = string.Empty;

    [Column("patient_relationship")]
    public string PatientRelationship { get; set; } = string.Empty;

    [Column("ward_room")]
    public string? WardRoom { get; set; }

    [Column("contact_number")]
    public string ContactNumber { get; set; } = string.Empty;

    [Column("notes")]
    public string? Notes { get; set; }
}

[Table("request_documents")]
public sealed class RequestDocumentModel : BaseModel
{
    [PrimaryKey("id", false)]
    public string? Id { get; set; }

    [Column("request_id")]
    public string RequestId { get; set; } = string.Empty;

    [Column("storage_path")]
    public string StoragePath { get; set; } = string.Empty;

    [Column("uploaded_at")]
    public DateTimeOffset UploadedAt { get; set; }
}

[Table("ph_locations")]
public sealed class PhLocationModel : BaseModel
{
    [PrimaryKey("id", false)]
    public int Id { get; set; }

    [Column("region")]
    public string Region { get; set; } = string.Empty;

    [Column("province")]
    public string Province { get; set; } = string.Empty;

    [Column("city")]
    public string City { get; set; } = string.Empty;

    [Column("is_active")]
    public bool IsActive { get; set; } = true;
}

public sealed class BloodRequestFormInput
{
    [Required(ErrorMessage = "Blood type is required.")]
    public string BloodTypeNeeded { get; set; } = "O+";

    [Required(ErrorMessage = "Blood component is required.")]
    public string Component { get; set; } = "whole_blood";

    [Range(1, 20, ErrorMessage = "Units needed must be between 1 and 20.")]
    public int UnitsNeeded { get; set; } = 2;

    [Required(ErrorMessage = "Urgency is required.")]
    public string Urgency { get; set; } = "urgent";

    [Required(ErrorMessage = "Needed-by date is required.")]
    public DateTime NeededByLocal { get; set; } = DateTime.Today.AddDays(2).AddHours(17);

    [Required(ErrorMessage = "Hospital or blood center name is required.")]
    [StringLength(160, MinimumLength = 3, ErrorMessage = "Enter at least 3 characters.")]
    public string HospitalName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Province is required.")]
    [StringLength(80)]
    public string Province { get; set; } = string.Empty;

    [Required(ErrorMessage = "City / municipality is required.")]
    [StringLength(80)]
    public string City { get; set; } = string.Empty;

    [Required(ErrorMessage = "Patient full name is required.")]
    [StringLength(120, MinimumLength = 2, ErrorMessage = "Enter at least 2 characters.")]
    public string PatientName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Relationship to patient is required.")]
    [StringLength(60, MinimumLength = 2, ErrorMessage = "Specify your relationship (e.g. Spouse, Parent, Self).")]
    public string PatientRelationship { get; set; } = string.Empty;

    [StringLength(80)]
    public string? WardRoom { get; set; }

    [Required(ErrorMessage = "Contact number is required for hospital/moderator verification.")]
    [Phone(ErrorMessage = "Enter a valid contact number.")]
    public string ContactNumber { get; set; } = string.Empty;

    [StringLength(600)]
    public string? Notes { get; set; }
}

public sealed record CreateRequestResult(
    bool Succeeded,
    BloodRequestModel? Request = null,
    string? ErrorMessage = null);

public static class BloodRequestLabels
{
    public static readonly string[] BloodTypes =
        ["O+", "O-", "A+", "A-", "B+", "B-", "AB+", "AB-"];

    public static readonly (string Value, string Label)[] Components =
    [
        ("whole_blood", "Whole blood"),
        ("rbc", "Red Blood Cells (RBC)"),
        ("platelets", "Platelets"),
        ("plasma", "Plasma")
    ];

    public static readonly (string Value, string Label)[] Urgencies =
    [
        ("routine", "Routine"),
        ("urgent", "Urgent"),
        ("critical", "Critical")
    ];

    public static readonly (string Province, string City)[] FallbackLocations =
    [
        ("Metro Manila", "Manila"),
        ("Metro Manila", "Quezon City"),
        ("Metro Manila", "Makati"),
        ("Metro Manila", "Taguig"),
        ("Metro Manila", "Pasig"),
        ("Cebu", "Cebu City"),
        ("Davao del Sur", "Davao City"),
        ("Iloilo", "Iloilo City"),
        ("Benguet", "Baguio")
    ];

    public static RequestStatus ParseStatus(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "draft" => RequestStatus.Draft,
        "pending_verification" => RequestStatus.PendingVerification,
        "approved" => RequestStatus.Approved,
        "matching" => RequestStatus.Matching,
        "fulfilled" => RequestStatus.Fulfilled,
        "denied" => RequestStatus.Denied,
        "expired" => RequestStatus.Expired,
        "cancelled" => RequestStatus.Cancelled,
        _ => RequestStatus.Draft
    };

    public static string ToDbStatus(RequestStatus status) => status switch
    {
        RequestStatus.Draft => "draft",
        RequestStatus.PendingVerification => "pending_verification",
        RequestStatus.Approved => "approved",
        RequestStatus.Matching => "matching",
        RequestStatus.Fulfilled => "fulfilled",
        RequestStatus.Denied => "denied",
        RequestStatus.Expired => "expired",
        RequestStatus.Cancelled => "cancelled",
        _ => "draft"
    };

    public static string FormatComponent(string? component) => component?.Trim().ToLowerInvariant() switch
    {
        "whole_blood" => "Whole blood",
        "rbc" => "Red Blood Cells (RBC)",
        "platelets" => "Platelets",
        "plasma" => "Plasma",
        _ => component ?? "Whole blood"
    };

    public static string FormatUrgency(string? urgency) => urgency?.Trim().ToLowerInvariant() switch
    {
        "critical" => "Critical",
        "urgent" => "Urgent",
        "routine" => "Routine",
        _ => urgency ?? "Urgent"
    };

    public static bool IsOpenStatus(RequestStatus status) => status is
        RequestStatus.Draft or
        RequestStatus.PendingVerification or
        RequestStatus.Approved or
        RequestStatus.Matching;
}
