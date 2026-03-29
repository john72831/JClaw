namespace LineAIAssistant.Models;

public sealed class LineConversationContext
{
    public required string SourceType { get; init; }

    public required string ConversationId { get; init; }

    public string? ActorUserId { get; init; }

    public string SessionKey => $"{SourceType}:{ConversationId}";

    public bool SupportsLoadingAnimation => string.Equals(SourceType, "user", StringComparison.OrdinalIgnoreCase);

    public bool IsSharedChat => !SupportsLoadingAnimation;

    public static LineConversationContext? Create(LineWebhookSource? source)
    {
        if (source is null)
        {
            return null;
        }

        var sourceType = Normalize(source.Type);
        return sourceType switch
        {
            "user" when !string.IsNullOrWhiteSpace(source.UserId) => new LineConversationContext
            {
                SourceType = sourceType,
                ConversationId = source.UserId.Trim(),
                ActorUserId = source.UserId.Trim()
            },
            "group" when !string.IsNullOrWhiteSpace(source.GroupId) => new LineConversationContext
            {
                SourceType = sourceType,
                ConversationId = source.GroupId.Trim(),
                ActorUserId = NormalizeOptional(source.UserId)
            },
            "room" when !string.IsNullOrWhiteSpace(source.RoomId) => new LineConversationContext
            {
                SourceType = sourceType,
                ConversationId = source.RoomId.Trim(),
                ActorUserId = NormalizeOptional(source.UserId)
            },
            _ => null
        };
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}