using System.ComponentModel.DataAnnotations;

namespace LineAIAssistant.Options;

public sealed class CopilotAssistantOptions : IValidatableObject
{
    public const string SectionName = "CopilotAssistant";

    public string? CliPath { get; init; }

    public string? CliUrl { get; init; }

    public string LogLevel { get; init; } = "info";

    [Required]
    public string Model { get; init; } = "gpt-5";

    public Dictionary<string, CopilotMcpServerOptions>? McpServers { get; init; }

    [Range(5, 300)]
    public int RequestTimeoutSeconds { get; init; } = 45;

    public string? WorkingDirectory { get; init; }

    public bool UseStreaming { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (McpServers is null)
        {
            yield break;
        }

        foreach (var (serverName, serverOptions) in McpServers)
        {
            if (string.IsNullOrWhiteSpace(serverName))
            {
                yield return new ValidationResult("CopilotAssistant:McpServers contains an empty server name.", [nameof(McpServers)]);
                continue;
            }

            if (serverOptions is null)
            {
                yield return new ValidationResult($"CopilotAssistant:McpServers:{serverName} cannot be null.", [nameof(McpServers)]);
                continue;
            }

            foreach (var validationResult in serverOptions.Validate(serverName))
            {
                yield return validationResult;
            }
        }
    }
}