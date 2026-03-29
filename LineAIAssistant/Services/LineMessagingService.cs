using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LineAIAssistant.Services;

public sealed class LineMessagingService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly ILineAccessTokenProvider _accessTokenProvider;
    private readonly LineApiResiliencePolicy _resiliencePolicy;
    private readonly ILogger<LineMessagingService> _logger;

    public LineMessagingService(
        HttpClient httpClient,
        ILineAccessTokenProvider accessTokenProvider,
        LineApiResiliencePolicy resiliencePolicy,
        ILogger<LineMessagingService> logger)
    {
        _httpClient = httpClient;
        _httpClient.BaseAddress = new Uri("https://api.line.me/");
        _accessTokenProvider = accessTokenProvider;
        _resiliencePolicy = resiliencePolicy;
        _logger = logger;
    }

    public Task ReplyTextAsync(string replyToken, string text, CancellationToken cancellationToken = default)
        => PostAsync("v2/bot/message/reply", "reply message", allowTransientRetries: false, includeRetryKey: false, new
        {
            replyToken,
            messages = BuildTextMessages(text)
        }, cancellationToken);

    public Task PushTextAsync(string chatId, string text, CancellationToken cancellationToken = default)
        => PostAsync("v2/bot/message/push", "push message", allowTransientRetries: true, includeRetryKey: true, new
        {
            to = chatId,
            messages = BuildTextMessages(text)
        }, cancellationToken);

    public Task ShowLoadingAsync(string userId, int seconds = 5, CancellationToken cancellationToken = default)
        => PostAsync("v2/bot/chat/loading/start", "loading animation", allowTransientRetries: true, includeRetryKey: false, new
        {
            chatId = userId,
            loadingSeconds = seconds
        }, cancellationToken);

    private async Task PostAsync(
        string path,
        string operationName,
        bool allowTransientRetries,
        bool includeRetryKey,
        object payload,
        CancellationToken cancellationToken)
    {
        var retryKey = includeRetryKey ? Guid.NewGuid().ToString() : null;
        var accessToken = await _accessTokenProvider.GetAccessTokenAsync(cancellationToken);
        var response = await _resiliencePolicy.ExecuteAsync(
            "line-messaging-api",
            operationName,
            allowTransientRetries,
            ct => SendAsync(path, payload, accessToken, retryKey, ct),
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized && _accessTokenProvider.AutoRefreshEnabled)
        {
            response.Dispose();
            _logger.LogWarning(
                "LINE Messaging API returned 401 for {Path}. Refreshing channel access token and retrying once.",
                path);

            var refreshedToken = await _accessTokenProvider.ForceRefreshAsync(cancellationToken);
            response = await _resiliencePolicy.ExecuteAsync(
                "line-messaging-api",
                operationName,
                allowTransientRetries,
                ct => SendAsync(path, payload, refreshedToken, retryKey, ct),
                cancellationToken);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"LINE Messaging API request to '{path}' failed with status {(int)response.StatusCode} ({response.ReasonPhrase}). Response: {responseBody}");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        string path,
        object payload,
        string accessToken,
        string? retryKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (!string.IsNullOrWhiteSpace(retryKey))
        {
            request.Headers.Add("X-Line-Retry-Key", retryKey);
        }

        return await _httpClient.SendAsync(request, cancellationToken);
    }

    private static IReadOnlyList<LineTextMessage> BuildTextMessages(string text)
    {
        const int maxLength = 5000;
        const int maxMessages = 5;
        const string truncatedSuffix = "\n\n[訊息過長，後續內容已截斷]";

        var sanitizedText = string.IsNullOrWhiteSpace(text) ? " " : text;
        var messages = new List<LineTextMessage>();
        var index = 0;

        while (index < sanitizedText.Length && messages.Count < maxMessages)
        {
            var remainingLength = sanitizedText.Length - index;
            if (messages.Count == maxMessages - 1 && remainingLength > maxLength)
            {
                var takeLength = maxLength - truncatedSuffix.Length;
                messages.Add(new LineTextMessage("text", sanitizedText.Substring(index, takeLength) + truncatedSuffix));
                return messages;
            }

            var chunkLength = Math.Min(maxLength, remainingLength);
            messages.Add(new LineTextMessage("text", sanitizedText.Substring(index, chunkLength)));
            index += chunkLength;
        }

        if (messages.Count == 0)
        {
            messages.Add(new LineTextMessage("text", " "));
        }

        return messages;
    }

    private sealed record LineTextMessage(string Type, string Text);
}