using LineAIAssistant.Models;

namespace LineAIAssistant.Services;

public sealed class LineWebhookProcessor
{
    private readonly CopilotAssistantService _assistantService;
    private readonly LineMemberDirectoryService _memberDirectoryService;
    private readonly LineMessagingService _lineMessagingService;
    private readonly WebhookEventDeduplicator _deduplicator;
    private readonly ILogger<LineWebhookProcessor> _logger;

    public LineWebhookProcessor(
        CopilotAssistantService assistantService,
        LineMemberDirectoryService memberDirectoryService,
        LineMessagingService lineMessagingService,
        WebhookEventDeduplicator deduplicator,
        ILogger<LineWebhookProcessor> logger)
    {
        _assistantService = assistantService;
        _memberDirectoryService = memberDirectoryService;
        _lineMessagingService = lineMessagingService;
        _deduplicator = deduplicator;
        _logger = logger;
    }

    public async Task ProcessAsync(LineWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        if (!await _deduplicator.TryBeginAsync(webhookEvent.WebhookEventId, cancellationToken))
        {
            _logger.LogInformation("Skipped duplicate LINE webhook event {WebhookEventId}.", webhookEvent.WebhookEventId);
            return;
        }

        switch (webhookEvent.Type)
        {
            case "follow":
                await HandleFollowAsync(webhookEvent, cancellationToken);
                return;

            case "join":
                await HandleJoinAsync(webhookEvent, cancellationToken);
                return;

            case "message" when webhookEvent.Message?.Type == "text":
                await HandleTextMessageAsync(webhookEvent, cancellationToken);
                return;

            default:
                return;
        }
    }

    private async Task HandleFollowAsync(LineWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(webhookEvent.ReplyToken))
        {
            return;
        }

        const string welcomeMessage = "歡迎使用 AI 私人助理。你可以直接用自然語言交代任務，例如：\n- 幫我新增明天下午三點交報告\n- 列出我所有待辦\n- 把 3 號任務改到週五上午\n- 完成 2 號任務\n\n現在也支援群組與多人聊天室共用待辦清單。";
        await _lineMessagingService.ReplyTextAsync(webhookEvent.ReplyToken, welcomeMessage, cancellationToken);
    }

    private async Task HandleJoinAsync(LineWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(webhookEvent.ReplyToken))
        {
            return;
        }

        const string welcomeMessage = "AI 助理已加入這個聊天空間。從現在開始，這裡的待辦會以群組或多人聊天室為單位共用，例如：\n- 幫大家新增週三下午三點交報告\n- 列出這個群組還沒完成的待辦\n- 完成 2 號任務";
        await _lineMessagingService.ReplyTextAsync(webhookEvent.ReplyToken, welcomeMessage, cancellationToken);
    }

    private async Task HandleTextMessageAsync(LineWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        var replyToken = webhookEvent.ReplyToken;
        var conversation = LineConversationContext.Create(webhookEvent.Source);
        var text = webhookEvent.Message?.Text?.Trim();

        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(replyToken))
        {
            return;
        }

        if (conversation is null)
        {
            await _lineMessagingService.ReplyTextAsync(replyToken, "目前無法判斷這則訊息所屬的聊天空間，請稍後再試。", cancellationToken);
            return;
        }

        try
        {
            await _memberDirectoryService.SyncActorAsync(conversation, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to sync LINE member profile for conversation {ConversationKey}.", conversation.SessionKey);
        }

        if (conversation.SupportsLoadingAnimation)
        {
            try
            {
                await _lineMessagingService.ShowLoadingAsync(conversation.ConversationId, 5, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to show LINE loading animation for conversation {ConversationKey}.", conversation.SessionKey);
            }
        }

        try
        {
            var response = await _assistantService.ProcessUserMessageAsync(conversation, text, cancellationToken);
            await _lineMessagingService.PushTextAsync(conversation.ConversationId, response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process LINE message for conversation {ConversationKey}.", conversation.SessionKey);
            await _lineMessagingService.ReplyTextAsync(replyToken, "目前系統暫時無法處理你的訊息，請稍後再試。", cancellationToken);
        }
    }
}