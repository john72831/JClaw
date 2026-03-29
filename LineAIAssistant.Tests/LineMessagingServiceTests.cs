using System.Net;
using System.Text;
using LineAIAssistant.Options;
using LineAIAssistant.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineAIAssistant.Tests;

public sealed class LineMessagingServiceTests
{
    [Fact]
    public async Task ReplyTextAsync_RetriesOnceAfterUnauthorized_WhenAutoRefreshEnabled()
    {
        var provider = new FakeLineAccessTokenProvider("stale-token", "fresh-token");
        var handler = new SequenceHttpMessageHandler(request =>
        {
            var token = request.Headers.Authorization?.Parameter;
            if (token == "stale-token")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("{\"message\":\"invalid token\"}", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var service = new LineMessagingService(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.line.me/") },
            provider,
            CreatePolicy(),
            NullLogger<LineMessagingService>.Instance);

        await service.ReplyTextAsync("reply-token", "hello");

        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(1, provider.ForceRefreshCallCount);
    }

    [Fact]
    public async Task PushTextAsync_RetriesTransientFailure_AndReusesRetryKey()
    {
        var provider = new FakeLineAccessTokenProvider("token-1", "token-2");
        string? firstRetryKey = null;
        var handler = new SequenceHttpMessageHandler(request =>
        {
            var retryKey = request.Headers.TryGetValues("X-Line-Retry-Key", out var values)
                ? values.Single()
                : null;

            Assert.False(string.IsNullOrWhiteSpace(retryKey));

            if (firstRetryKey is null)
            {
                firstRetryKey = retryKey;
                return new HttpResponseMessage((HttpStatusCode)429)
                {
                    Content = new StringContent("{\"message\":\"rate limit\"}", Encoding.UTF8, "application/json")
                };
            }

            Assert.Equal(firstRetryKey, retryKey);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var service = new LineMessagingService(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.line.me/") },
            provider,
            CreatePolicy(maxRetryAttempts: 1),
            NullLogger<LineMessagingService>.Instance);

        await service.PushTextAsync("group-1", "hello");

        Assert.Equal(2, handler.RequestCount);
    }

    private static LineApiResiliencePolicy CreatePolicy(int maxRetryAttempts = 0)
    {
        return new LineApiResiliencePolicy(
            Microsoft.Extensions.Options.Options.Create(new LineApiResilienceOptions
            {
                Enabled = true,
                MaxRetryAttempts = maxRetryAttempts,
                BaseDelayMilliseconds = 50,
                MaxDelayMilliseconds = 50,
                ConsecutiveFailureThreshold = 5,
                CircuitBreakSeconds = 1
            }),
            NullLogger<LineApiResiliencePolicy>.Instance);
    }

    private sealed class FakeLineAccessTokenProvider : ILineAccessTokenProvider
    {
        private readonly string _initialToken;
        private readonly string _refreshedToken;

        public FakeLineAccessTokenProvider(string initialToken, string refreshedToken)
        {
            _initialToken = initialToken;
            _refreshedToken = refreshedToken;
        }

        public bool AutoRefreshEnabled => true;

        public int ForceRefreshCallCount { get; private set; }

        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_initialToken);

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken = default)
        {
            ForceRefreshCallCount++;
            return Task.FromResult(_refreshedToken);
        }
    }

    private sealed class SequenceHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory;

        public SequenceHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        {
            _responseFactory = responseFactory;
        }

        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(_responseFactory(request));
        }
    }
}