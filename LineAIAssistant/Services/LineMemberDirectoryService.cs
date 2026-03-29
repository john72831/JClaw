using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LineAIAssistant.Models;

namespace LineAIAssistant.Services;

public sealed class LineMemberDirectoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly ILineAccessTokenProvider _accessTokenProvider;
    private readonly Repositories.TaskRepository _taskRepository;
    private readonly LineApiResiliencePolicy _resiliencePolicy;
    private readonly ILogger<LineMemberDirectoryService> _logger;

    public LineMemberDirectoryService(
        HttpClient httpClient,
        ILineAccessTokenProvider accessTokenProvider,
        Repositories.TaskRepository taskRepository,
        LineApiResiliencePolicy resiliencePolicy,
        ILogger<LineMemberDirectoryService> logger)
    {
        _httpClient = httpClient;
        _httpClient.BaseAddress = new Uri("https://api.line.me/");
        _accessTokenProvider = accessTokenProvider;
        _taskRepository = taskRepository;
        _resiliencePolicy = resiliencePolicy;
        _logger = logger;
    }

    public async Task<ChatMember?> SyncActorAsync(LineConversationContext conversation, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(conversation.ActorUserId))
        {
            return null;
        }

        var profile = await TryGetProfileAsync(conversation, cancellationToken);
        return await _taskRepository.UpsertChatMemberAsync(
            conversation.SourceType,
            conversation.ConversationId,
            conversation.ActorUserId,
            profile?.DisplayName,
            cancellationToken);
    }

    private async Task<LineMemberProfile?> TryGetProfileAsync(LineConversationContext conversation, CancellationToken cancellationToken)
    {
        var accessToken = await _accessTokenProvider.GetAccessTokenAsync(cancellationToken);
        var path = BuildProfilePath(conversation);
        var response = await _resiliencePolicy.ExecuteAsync(
            "line-profile-api",
            "fetch LINE member profile",
            allowTransientRetries: true,
            ct => SendAsync(path, accessToken, ct),
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized && _accessTokenProvider.AutoRefreshEnabled)
        {
            response.Dispose();
            _logger.LogWarning(
                "LINE profile API returned 401 for {Path}. Refreshing channel access token and retrying once.",
                path);

            var refreshedToken = await _accessTokenProvider.ForceRefreshAsync(cancellationToken);
            response = await _resiliencePolicy.ExecuteAsync(
                "line-profile-api",
                "fetch LINE member profile",
                allowTransientRetries: true,
                ct => SendAsync(path, refreshedToken, ct),
                cancellationToken);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                return JsonSerializer.Deserialize<LineMemberProfile>(responseBody, JsonOptions);
            }

            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            {
                _logger.LogDebug(
                    "Unable to fetch LINE profile for conversation {ConversationKey}. Status {StatusCode}.",
                    conversation.SessionKey,
                    (int)response.StatusCode);
                return null;
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "Failed to fetch LINE profile for conversation {ConversationKey}. Status {StatusCode}. Response: {ResponseBody}",
                conversation.SessionKey,
                (int)response.StatusCode,
                errorBody);
            return null;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await _httpClient.SendAsync(request, cancellationToken);
    }

    private static string BuildProfilePath(LineConversationContext conversation)
    {
        var actorUserId = Uri.EscapeDataString(conversation.ActorUserId!);
        return conversation.SourceType switch
        {
            "group" => $"v2/bot/group/{Uri.EscapeDataString(conversation.ConversationId)}/member/{actorUserId}",
            "room" => $"v2/bot/room/{Uri.EscapeDataString(conversation.ConversationId)}/member/{actorUserId}",
            _ => $"v2/bot/profile/{actorUserId}"
        };
    }

    private sealed record LineMemberProfile(
        [property: JsonPropertyName("userId")] string UserId,
        [property: JsonPropertyName("displayName")] string DisplayName);
}