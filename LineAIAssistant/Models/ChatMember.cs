namespace LineAIAssistant.Models;

public sealed class ChatMember
{
    public string ChatType { get; init; } = string.Empty;

    public string ChatId { get; init; } = string.Empty;

    public string UserId { get; init; } = string.Empty;

    public string? DisplayName { get; init; }

    public string Role { get; init; } = string.Empty;

    public DateTimeOffset JoinedAt { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }
}