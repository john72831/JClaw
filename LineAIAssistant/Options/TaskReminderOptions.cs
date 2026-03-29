using System.ComponentModel.DataAnnotations;

namespace LineAIAssistant.Options;

public sealed class TaskReminderOptions
{
    public const string SectionName = "TaskReminders";

    public bool Enabled { get; init; } = true;

    [Range(10, 3600)]
    public int PollingIntervalSeconds { get; init; } = 60;

    [Range(1, 10080)]
    public int ReminderLeadMinutes { get; init; } = 30;
}