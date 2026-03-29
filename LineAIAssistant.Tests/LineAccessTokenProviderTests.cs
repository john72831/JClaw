using System.Net;
using System.Text;
using LineAIAssistant.Options;
using LineAIAssistant.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineAIAssistant.Tests;

public sealed class LineAccessTokenProviderTests
{
    [Fact]
    public async Task GetAccessTokenAsync_IssuesAndCachesToken_WhenAutoRefreshEnabled()
    {
        var handler = new QueueHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"access_token\":\"token-1\",\"expires_in\":3600}", Encoding.UTF8, "application/json")
            });

        var provider = CreateProvider(handler, new LineMessagingOptions
        {
            ChannelId = "2009632677",
            ChannelSecret = "test-secret",
            AutoRefreshAccessToken = true,
            AccessTokenRefreshSkewSeconds = 300
        });

        var first = await provider.GetAccessTokenAsync();
        var second = await provider.GetAccessTokenAsync();

        Assert.Equal("token-1", first);
        Assert.Equal(first, second);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task ForceRefreshAsync_IssuesNewToken_WhenCalled()
    {
        var responses = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>();
        responses.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"access_token\":\"token-1\",\"expires_in\":3600}", Encoding.UTF8, "application/json")
        });
        responses.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"access_token\":\"token-2\",\"expires_in\":3600}", Encoding.UTF8, "application/json")
        });

        var handler = new QueueHttpMessageHandler(_ => responses.Dequeue().Invoke(_));
        var provider = CreateProvider(handler, new LineMessagingOptions
        {
            ChannelId = "2009632677",
            ChannelSecret = "test-secret",
            AutoRefreshAccessToken = true,
            AccessTokenRefreshSkewSeconds = 300
        });

        var first = await provider.GetAccessTokenAsync();
        var second = await provider.ForceRefreshAsync();

        Assert.Equal("token-1", first);
        Assert.Equal("token-2", second);
        Assert.Equal(2, handler.RequestCount);
    }

    private static LineAccessTokenProvider CreateProvider(HttpMessageHandler handler, LineMessagingOptions options)
    {
        return new LineAccessTokenProvider(
            new StubHttpClientFactory(new HttpClient(handler) { BaseAddress = new Uri("https://api.line.me/") }),
            Microsoft.Extensions.Options.Options.Create(options),
            new LineApiResiliencePolicy(
                Microsoft.Extensions.Options.Options.Create(new LineApiResilienceOptions()),
                NullLogger<LineApiResiliencePolicy>.Instance),
            NullLogger<LineAccessTokenProvider>.Instance);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _httpClient;

        public StubHttpClientFactory(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public HttpClient CreateClient(string name) => _httpClient;
    }

    private sealed class QueueHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory;

        public QueueHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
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