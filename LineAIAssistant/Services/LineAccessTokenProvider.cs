using System.Text.Json;
using System.Text.Json.Serialization;
using LineAIAssistant.Options;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Services;

public sealed class LineAccessTokenProvider : ILineAccessTokenProvider
{
    public const string HttpClientName = "LineAccessTokenProvider";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptions<LineMessagingOptions> _options;
    private readonly LineApiResiliencePolicy _resiliencePolicy;
    private readonly ILogger<LineAccessTokenProvider> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private string? _accessToken;
    private DateTimeOffset _expiresAtUtc = DateTimeOffset.MinValue;

    public LineAccessTokenProvider(
        IHttpClientFactory httpClientFactory,
        IOptions<LineMessagingOptions> options,
        LineApiResiliencePolicy resiliencePolicy,
        ILogger<LineAccessTokenProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _resiliencePolicy = resiliencePolicy;
        _logger = logger;
    }

    public bool AutoRefreshEnabled => _options.Value.AutoRefreshAccessToken;

    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        var options = _options.Value;
        if (!options.AutoRefreshAccessToken)
        {
            return Task.FromResult(options.ChannelAccessToken);
        }

        if (HasUsableToken(options))
        {
            return Task.FromResult(_accessToken!);
        }

        return RefreshAsync(forceRefresh: false, cancellationToken);
    }

    public Task<string> ForceRefreshAsync(CancellationToken cancellationToken = default)
    {
        var options = _options.Value;
        if (!options.AutoRefreshAccessToken)
        {
            return Task.FromResult(options.ChannelAccessToken);
        }

        return RefreshAsync(forceRefresh: true, cancellationToken);
    }

    private bool HasUsableToken(LineMessagingOptions options)
    {
        return !string.IsNullOrWhiteSpace(_accessToken)
            && _expiresAtUtc > DateTimeOffset.UtcNow.AddSeconds(options.AccessTokenRefreshSkewSeconds);
    }

    private async Task<string> RefreshAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var options = _options.Value;

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && HasUsableToken(options))
            {
                return _accessToken!;
            }

            var httpClient = _httpClientFactory.CreateClient(HttpClientName);
            using var requestContent = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = options.ChannelId,
                ["client_secret"] = options.ChannelSecret
            });

            using var response = await _resiliencePolicy.ExecuteAsync(
                "line-token-api",
                "issue channel access token",
                allowTransientRetries: true,
                ct => httpClient.PostAsync("v2/oauth/accessToken", requestContent, ct),
                cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"Failed to issue LINE channel access token. Status {(int)response.StatusCode} ({response.ReasonPhrase}). Response: {responseBody}");
            }

            var tokenResponse = JsonSerializer.Deserialize<LineTokenResponse>(responseBody, JsonOptions);
            if (tokenResponse is null || string.IsNullOrWhiteSpace(tokenResponse.AccessToken) || tokenResponse.ExpiresIn <= 0)
            {
                throw new InvalidOperationException("LINE token issuance response did not contain a usable access token.");
            }

            _accessToken = tokenResponse.AccessToken;
            _expiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(tokenResponse.ExpiresIn);

            _logger.LogInformation("Issued a new LINE channel access token. Expires at {ExpiresAtUtc}.", _expiresAtUtc);

            return _accessToken;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private sealed record LineTokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}