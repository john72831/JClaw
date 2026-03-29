using System.Net;
using System.Text;
using LineAIAssistant.Models;
using LineAIAssistant.Options;
using LineAIAssistant.Repositories;
using LineAIAssistant.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineAIAssistant.Tests;

public sealed class LineMemberDirectoryServiceTests
{
    [Fact]
    public async Task SyncActorAsync_UsesGroupMemberProfileEndpoint_AndStoresDisplayName()
    {
        await WithServiceAsync(async (service, repository, handler) =>
        {
            handler.ResponseFactory = request =>
            {
                Assert.Equal("/v2/bot/group/group-1/member/user-1", request.RequestUri!.AbsolutePath);
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Assert.Equal("token-1", request.Headers.Authorization?.Parameter);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"userId\":\"user-1\",\"displayName\":\"Alice\"}", Encoding.UTF8, "application/json")
                };
            };

            var conversation = new LineConversationContext
            {
                SourceType = "group",
                ConversationId = "group-1",
                ActorUserId = "user-1"
            };

            var member = await service.SyncActorAsync(conversation);

            Assert.NotNull(member);
            Assert.Equal("Alice", member!.DisplayName);
            Assert.Equal("owner", member.Role);

            var stored = await repository.GetChatMemberAsync("group", "group-1", "user-1");
            Assert.NotNull(stored);
            Assert.Equal("Alice", stored!.DisplayName);
            Assert.Equal(1, handler.RequestCount);
        });
    }

    [Fact]
    public async Task SyncActorAsync_RetriesOnceAfterUnauthorized_WhenAutoRefreshEnabled()
    {
        var provider = new FakeLineAccessTokenProvider("stale-token", "fresh-token", autoRefreshEnabled: true);

        await WithServiceAsync(async (service, repository, handler) =>
        {
            handler.ResponseFactory = request =>
            {
                var token = request.Headers.Authorization?.Parameter;
                if (token == "stale-token")
                {
                    Assert.Equal("/v2/bot/room/room-1/member/user-9", request.RequestUri!.AbsolutePath);
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent("{\"message\":\"invalid token\"}", Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"userId\":\"user-9\",\"displayName\":\"Carol\"}", Encoding.UTF8, "application/json")
                };
            };

            var retryingService = CreateService(repository, handler, provider);
            var conversation = new LineConversationContext
            {
                SourceType = "room",
                ConversationId = "room-1",
                ActorUserId = "user-9"
            };

            var member = await retryingService.SyncActorAsync(conversation);

            Assert.NotNull(member);
            Assert.Equal("Carol", member!.DisplayName);
            Assert.Equal(2, handler.RequestCount);
            Assert.Equal(1, provider.ForceRefreshCallCount);
        }, provider);
    }

    private static async Task WithServiceAsync(
        Func<LineMemberDirectoryService, TaskRepository, CapturingHttpMessageHandler, Task> testAction,
        ILineAccessTokenProvider? accessTokenProvider = null)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"line-ai-assistant-directory-{Guid.NewGuid():N}.db");

        try
        {
            var repository = new TaskRepository(Microsoft.Extensions.Options.Options.Create(new TaskStorageOptions
            {
                ConnectionString = $"Data Source={databasePath}"
            }));
            await repository.InitializeAsync();

            var handler = new CapturingHttpMessageHandler();
            var service = CreateService(repository, handler, accessTokenProvider ?? new FakeLineAccessTokenProvider("token-1", "token-2", autoRefreshEnabled: false));

            await testAction(service, repository, handler);
        }
        finally
        {
            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
            }
        }
    }

    private static LineMemberDirectoryService CreateService(
        TaskRepository repository,
        CapturingHttpMessageHandler handler,
        ILineAccessTokenProvider accessTokenProvider)
    {
        return new LineMemberDirectoryService(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.line.me/") },
            accessTokenProvider,
            repository,
            new LineApiResiliencePolicy(
                Microsoft.Extensions.Options.Options.Create(new LineApiResilienceOptions
                {
                    Enabled = true,
                    MaxRetryAttempts = 1,
                    BaseDelayMilliseconds = 50,
                    MaxDelayMilliseconds = 50,
                    ConsecutiveFailureThreshold = 5,
                    CircuitBreakSeconds = 1
                }),
                NullLogger<LineApiResiliencePolicy>.Instance),
            NullLogger<LineMemberDirectoryService>.Instance);
    }

    private sealed class CapturingHttpMessageHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage>? ResponseFactory { get; set; }

        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            if (ResponseFactory is null)
            {
                throw new InvalidOperationException("ResponseFactory was not configured.");
            }

            return Task.FromResult(ResponseFactory(request));
        }
    }

    private sealed class FakeLineAccessTokenProvider : ILineAccessTokenProvider
    {
        private readonly string _initialToken;
        private readonly string _refreshedToken;

        public FakeLineAccessTokenProvider(string initialToken, string refreshedToken, bool autoRefreshEnabled)
        {
            _initialToken = initialToken;
            _refreshedToken = refreshedToken;
            AutoRefreshEnabled = autoRefreshEnabled;
        }

        public bool AutoRefreshEnabled { get; }

        public int ForceRefreshCallCount { get; private set; }

        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_initialToken);

        public Task<string> ForceRefreshAsync(CancellationToken cancellationToken = default)
        {
            ForceRefreshCallCount++;
            return Task.FromResult(_refreshedToken);
        }
    }
}