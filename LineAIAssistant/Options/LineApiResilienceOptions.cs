using System.ComponentModel.DataAnnotations;

namespace LineAIAssistant.Options;

public sealed class LineApiResilienceOptions
{
    public const string SectionName = "LineApiResilience";

    public bool Enabled { get; init; } = true;

    [Range(0, 5)]
    public int MaxRetryAttempts { get; init; } = 2;

    [Range(50, 10000)]
    public int BaseDelayMilliseconds { get; init; } = 200;

    [Range(50, 60000)]
    public int MaxDelayMilliseconds { get; init; } = 2000;

    [Range(1, 20)]
    public int ConsecutiveFailureThreshold { get; init; } = 5;

    [Range(1, 600)]
    public int CircuitBreakSeconds { get; init; } = 30;
}