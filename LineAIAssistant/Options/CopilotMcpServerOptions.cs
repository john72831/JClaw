using System.ComponentModel.DataAnnotations;

namespace LineAIAssistant.Options;

public sealed class CopilotMcpServerOptions
{
    [Required]
    public string Type { get; init; } = "local";

    public string? Command { get; init; }

    public List<string> Args { get; init; } = [];

    public Dictionary<string, string>? Env { get; init; }

    public string? Cwd { get; init; }

    public string? Url { get; init; }

    public Dictionary<string, string>? Headers { get; init; }

    public List<string> Tools { get; init; } = ["*"];

    [Range(1, 300000)]
    public int? TimeoutMilliseconds { get; init; }

    public IEnumerable<ValidationResult> Validate(string serverName)
    {
        var normalizedType = NormalizeType(Type);
        if (normalizedType is null)
        {
            yield return new ValidationResult(
                $"CopilotAssistant:McpServers:{serverName}:Type must be one of local, stdio, http, or sse.",
                [nameof(Type)]);
            yield break;
        }

        if (normalizedType is "local" or "stdio" && string.IsNullOrWhiteSpace(Command))
        {
            yield return new ValidationResult(
                $"CopilotAssistant:McpServers:{serverName} requires Command when Type is local or stdio.",
                [nameof(Command)]);
        }

        if (normalizedType is "http" or "sse" && string.IsNullOrWhiteSpace(Url))
        {
            yield return new ValidationResult(
                $"CopilotAssistant:McpServers:{serverName} requires Url when Type is http or sse.",
                [nameof(Url)]);
        }

        if (TimeoutMilliseconds is <= 0)
        {
            yield return new ValidationResult(
                $"CopilotAssistant:McpServers:{serverName}:TimeoutMilliseconds must be greater than zero when specified.",
                [nameof(TimeoutMilliseconds)]);
        }
    }

    private static string? NormalizeType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();
        return normalized is "local" or "stdio" or "http" or "sse" ? normalized : null;
    }
}