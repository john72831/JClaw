using System.Text.Json.Serialization;

namespace LineAIAssistant.Models;

public sealed class LineWebhookRequest
{
    [JsonPropertyName("destination")]
    public string? Destination { get; init; }

    [JsonPropertyName("events")]
    public List<LineWebhookEvent> Events { get; init; } = [];
}

public sealed class LineWebhookEvent
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("replyToken")]
    public string? ReplyToken { get; init; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; init; }

    [JsonPropertyName("webhookEventId")]
    public string? WebhookEventId { get; init; }

    [JsonPropertyName("source")]
    public LineWebhookSource? Source { get; init; }

    [JsonPropertyName("message")]
    public LineWebhookMessage? Message { get; init; }
}

public sealed class LineWebhookSource
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("userId")]
    public string? UserId { get; init; }

    [JsonPropertyName("groupId")]
    public string? GroupId { get; init; }

    [JsonPropertyName("roomId")]
    public string? RoomId { get; init; }
}

public sealed class LineWebhookMessage
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("text")]
    public string? Text { get; init; }
}