using System.Text;
using System.Text.Json;
using LineAIAssistant.Models;
using LineAIAssistant.Services;
using Microsoft.AspNetCore.Mvc;

namespace LineAIAssistant.Controllers;

[ApiController]
[Route("api/webhook")]
public sealed class WebhookController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SignatureValidator _signatureValidator;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WebhookController> _logger;

    public WebhookController(
        SignatureValidator signatureValidator,
        IServiceScopeFactory scopeFactory,
        ILogger<WebhookController> logger)
    {
        _signatureValidator = signatureValidator;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    [HttpPost]
    public async Task<IActionResult> Post(CancellationToken cancellationToken)
    {
        Request.EnableBuffering();

        using var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true);
        var payload = await reader.ReadToEndAsync(cancellationToken);
        Request.Body.Position = 0;

        if (!_signatureValidator.IsValid(payload, Request.Headers["X-Line-Signature"]))
        {
            _logger.LogWarning(
                "Rejected LINE webhook due to invalid signature. Verify that LineMessaging:ChannelSecret is the Messaging API channel secret, not the channel ID, and that the webhook body reaches the app unchanged.");
            return Unauthorized();
        }

        var webhook = JsonSerializer.Deserialize<LineWebhookRequest>(payload, JsonOptions);
        if (webhook is null || webhook.Events.Count == 0)
        {
            return Ok();
        }

        foreach (var webhookEvent in webhook.Events)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var processor = scope.ServiceProvider.GetRequiredService<LineWebhookProcessor>();
                    await processor.ProcessAsync(webhookEvent, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process LINE webhook event {WebhookEventId}.", webhookEvent.WebhookEventId);
                }
            }, CancellationToken.None);
        }

        return Ok();
    }
}