using System.ComponentModel.DataAnnotations;
using GitHub.Copilot.SDK;
using LineAIAssistant.Options;
using LineAIAssistant.Services;

namespace LineAIAssistant.Tests;

public sealed class CopilotAssistantOptionsTests
{
    [Fact]
    public void Validate_AllowsMcpServerConfiguration_AndMapsToSdkTypes()
    {
        var options = new CopilotAssistantOptions
        {
            Model = "gpt-5",
            McpServers = new Dictionary<string, CopilotMcpServerOptions>
            {
                ["web-search"] = new CopilotMcpServerOptions
                {
                    Type = "http",
                    Url = "http://localhost:7331/mcp",
                    Tools = ["search_web", "fetch_url"],
                    Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer token" }
                },
                ["filesystem"] = new CopilotMcpServerOptions
                {
                    Type = "local",
                    Command = "node",
                    Args = ["./mcp-server.js"],
                    Tools = ["*"],
                    Cwd = "/tmp"
                }
            }
        };

        var validationResults = Validate(options);

        Assert.Empty(validationResults);

        var servers = CopilotMcpServerConfigFactory.Create(options);

        Assert.NotNull(servers);
        Assert.Equal(2, servers!.Count);

        var remote = Assert.IsType<McpRemoteServerConfig>(servers["web-search"]);
        Assert.Equal("http", remote.Type);
        Assert.Equal("http://localhost:7331/mcp", remote.Url);
        Assert.Equal(["search_web", "fetch_url"], remote.Tools);
        Assert.Equal("Bearer token", remote.Headers!["Authorization"]);

        var local = Assert.IsType<McpLocalServerConfig>(servers["filesystem"]);
        Assert.Equal("local", local.Type);
        Assert.Equal("node", local.Command);
        Assert.Equal(["./mcp-server.js"], local.Args);
        Assert.Equal("/tmp", local.Cwd);
        Assert.Equal(["*"], local.Tools);
    }

    [Fact]
    public void Validate_RejectsLocalMcpServerWithoutCommand()
    {
        var options = new CopilotAssistantOptions
        {
            Model = "gpt-5",
            McpServers = new Dictionary<string, CopilotMcpServerOptions>
            {
                ["web-search"] = new CopilotMcpServerOptions
                {
                    Type = "local",
                    Tools = ["*"]
                }
            }
        };

        var validationResults = Validate(options);

        Assert.Contains(validationResults, result => result.ErrorMessage is not null && result.ErrorMessage.Contains("requires Command", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsRemoteMcpServerWithoutUrl()
    {
        var options = new CopilotAssistantOptions
        {
            Model = "gpt-5",
            McpServers = new Dictionary<string, CopilotMcpServerOptions>
            {
                ["web-search"] = new CopilotMcpServerOptions
                {
                    Type = "http",
                    Tools = ["*"]
                }
            }
        };

        var validationResults = Validate(options);

        Assert.Contains(validationResults, result => result.ErrorMessage is not null && result.ErrorMessage.Contains("requires Url", StringComparison.Ordinal));
    }

    private static List<ValidationResult> Validate(CopilotAssistantOptions options)
    {
        var validationResults = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), validationResults, validateAllProperties: true);
        return validationResults;
    }
}