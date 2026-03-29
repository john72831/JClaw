using GitHub.Copilot.SDK;
using LineAIAssistant.Options;

namespace LineAIAssistant.Services;

public static class CopilotMcpServerConfigFactory
{
    public static Dictionary<string, object>? Create(CopilotAssistantOptions options)
    {
        if (options.McpServers is null || options.McpServers.Count == 0)
        {
            return null;
        }

        var servers = new Dictionary<string, object>();
        foreach (var (serverName, serverOptions) in options.McpServers)
        {
            servers[serverName] = CreateServerConfig(serverName, serverOptions);
        }

        return servers;
    }

    private static object CreateServerConfig(string serverName, CopilotMcpServerOptions options)
    {
        var normalizedType = NormalizeType(options.Type)
            ?? throw new InvalidOperationException($"CopilotAssistant:McpServers:{serverName} has an unsupported Type value.");

        return normalizedType switch
        {
            "local" or "stdio" => new McpLocalServerConfig
            {
                Type = normalizedType,
                Command = NormalizeRequired(options.Command, $"CopilotAssistant:McpServers:{serverName}:Command"),
                Args = [.. options.Args],
                Env = options.Env is null ? null : new Dictionary<string, string>(options.Env),
                Cwd = NormalizeOptional(options.Cwd),
                Tools = options.Tools.Count > 0 ? [.. options.Tools] : ["*"],
                Timeout = options.TimeoutMilliseconds
            },
            "http" or "sse" => new McpRemoteServerConfig
            {
                Type = normalizedType,
                Url = NormalizeRequired(options.Url, $"CopilotAssistant:McpServers:{serverName}:Url"),
                Headers = options.Headers is null ? null : new Dictionary<string, string>(options.Headers),
                Tools = options.Tools.Count > 0 ? [.. options.Tools] : ["*"],
                Timeout = options.TimeoutMilliseconds
            },
            _ => throw new InvalidOperationException($"CopilotAssistant:McpServers:{serverName} has an unsupported Type value.")
        };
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

    private static string NormalizeRequired(string? value, string optionName)
        => string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"{optionName} is required.")
            : value.Trim();

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}