namespace LineAIAssistant.Models;

public sealed class TaskItem
{
    public long Id { get; init; }

    public string ChatType { get; init; } = string.Empty;

    public string ChatId { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string? Description { get; init; }

    public DateTimeOffset? DueDate { get; init; }

    public string? AssignedToUserId { get; init; }

    public string? AssignedToDisplayName { get; init; }

    public string? CreatedByUserId { get; init; }

    public string? CreatedByDisplayName { get; init; }

    public bool IsCompleted { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public DateTimeOffset? UpcomingReminderSentAt { get; init; }

    public DateTimeOffset? OverdueReminderSentAt { get; init; }
}