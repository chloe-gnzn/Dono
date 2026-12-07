using System.Text.Json;
using System.Text.Json.Serialization;

namespace BloodMatch.Web.Models;

public sealed class AuditLogItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("actor_id")]
    public string? ActorId { get; set; }

    [JsonPropertyName("actor_name")]
    public string? ActorName { get; set; }

    [JsonPropertyName("actor_role")]
    public string? ActorRole { get; set; }

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("entity")]
    public string Entity { get; set; } = string.Empty;

    [JsonPropertyName("entity_id")]
    public string? EntityId { get; set; }

    [JsonPropertyName("metadata")]
    public JsonElement Metadata { get; set; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AuditLogResponse
{
    [JsonPropertyName("total_count")]
    public int TotalCount { get; set; }

    [JsonPropertyName("items")]
    public List<AuditLogItem> Items { get; set; } = [];
}

public sealed class RetentionPurgeResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("purged_requests_count")]
    public int PurgedRequestsCount { get; set; }

    [JsonPropertyName("deleted_storage_paths")]
    public List<string> DeletedStoragePaths { get; set; } = [];
}

public sealed class AccountDeleteRpcResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("user_id")]
    public string? UserId { get; set; }

    [JsonPropertyName("deleted_storage_paths")]
    public List<string> DeletedStoragePaths { get; set; } = [];
}
