using LineAIAssistant.Options;
using LineAIAssistant.Repositories;
using LineAIAssistant.Services;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddControllers();
builder.Services.AddMemoryCache();

builder.Services
    .AddOptions<LineMessagingOptions>()
    .Bind(builder.Configuration.GetSection(LineMessagingOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<CopilotAssistantOptions>()
    .Bind(builder.Configuration.GetSection(CopilotAssistantOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<TaskStorageOptions>()
    .Bind(builder.Configuration.GetSection(TaskStorageOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<TaskReminderOptions>()
    .Bind(builder.Configuration.GetSection(TaskReminderOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<LineApiResilienceOptions>()
    .Bind(builder.Configuration.GetSection(LineApiResilienceOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddHttpClient(LineAccessTokenProvider.HttpClientName, client => client.BaseAddress = new Uri("https://api.line.me/"));
builder.Services.AddHttpClient<LineMessagingService>(client => client.BaseAddress = new Uri("https://api.line.me/"));
builder.Services.AddHttpClient<LineMemberDirectoryService>(client => client.BaseAddress = new Uri("https://api.line.me/"));
builder.Services.AddSingleton<LineApiResiliencePolicy>();
builder.Services.AddSingleton<ILineAccessTokenProvider, LineAccessTokenProvider>();
builder.Services.AddSingleton<SignatureValidator>();
builder.Services.AddSingleton<WebhookEventDeduplicator>();
builder.Services.AddSingleton<TaskRepository>();
builder.Services.AddSingleton<CopilotAssistantService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CopilotAssistantService>());
builder.Services.AddHostedService<TaskReminderService>();
builder.Services.AddScoped<LineWebhookProcessor>();

var app = builder.Build();

var lineMessagingOptions = app.Services.GetRequiredService<IOptions<LineMessagingOptions>>().Value;
var copilotAssistantOptions = app.Services.GetRequiredService<IOptions<CopilotAssistantOptions>>().Value;
if (LooksLikeChannelId(lineMessagingOptions.ChannelSecret))
{
    app.Logger.LogWarning(
        "LINE Messaging 設定看起來有誤。LineMessaging:ChannelSecret 應填 Messaging API 的 channel secret，不是數字型 channel ID。");
}

if (lineMessagingOptions.AutoRefreshAccessToken)
{
    app.Logger.LogInformation("LINE channel access token auto-refresh is enabled.");
}
else if (LooksLikeChannelId(lineMessagingOptions.ChannelAccessToken) || LooksLikeChannelSecret(lineMessagingOptions.ChannelAccessToken))
{
    app.Logger.LogWarning(
        "LINE Messaging 設定看起來有誤。LineMessaging:ChannelAccessToken 應填可用於 Bearer 驗證的 channel access token，不是數字型 channel ID，也不是 32 碼 channel secret。");
}

if (copilotAssistantOptions.McpServers is { Count: > 0 })
{
    app.Logger.LogInformation("Copilot MCP servers enabled: {ServerNames}", string.Join(", ", copilotAssistantOptions.McpServers.Keys));
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapControllers();

await app.Services.GetRequiredService<TaskRepository>().InitializeAsync();

app.Run();

static bool LooksLikeChannelId(string value)
{
    return !string.IsNullOrWhiteSpace(value) && value.All(char.IsDigit);
}

static bool LooksLikeChannelSecret(string value)
{
    return value.Length == 32 && value.All(Uri.IsHexDigit);
}
