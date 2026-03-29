using System.ComponentModel.DataAnnotations;

namespace LineAIAssistant.Options;

public sealed class TaskStorageOptions
{
    public const string SectionName = "TaskStorage";

    [Required]
    public string ConnectionString { get; init; } = "Data Source=data/tasks.db";
}