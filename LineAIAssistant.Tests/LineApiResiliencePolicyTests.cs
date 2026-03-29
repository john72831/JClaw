using System.Net;
using LineAIAssistant.Options;
using LineAIAssistant.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace LineAIAssistant.Tests;

public sealed class LineApiResiliencePolicyTests
{
    [Fact]
    public async Task ExecuteAsync_OpensCircuitAfterConfiguredTransientFailures()
    {
        var policy = new LineApiResiliencePolicy(
            Microsoft.Extensions.Options.Options.Create(new LineApiResilienceOptions
            {
                Enabled = true,
                MaxRetryAttempts = 0,
                BaseDelayMilliseconds = 50,
                MaxDelayMilliseconds = 50,
                ConsecutiveFailureThreshold = 2,
                CircuitBreakSeconds = 1
            }),
            NullLogger<LineApiResiliencePolicy>.Instance);

        var invocationCount = 0;

        using (await policy.ExecuteAsync(
                   "line-messaging-api",
                   "push message",
                   allowTransientRetries: false,
                   _ =>
                   {
                       invocationCount++;
                       return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                   }))
        {
        }

        using (await policy.ExecuteAsync(
                   "line-messaging-api",
                   "push message",
                   allowTransientRetries: false,
                   _ =>
                   {
                       invocationCount++;
                       return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                   }))
        {
        }

        await Assert.ThrowsAsync<LineApiCircuitOpenException>(() =>
            policy.ExecuteAsync(
                "line-messaging-api",
                "push message",
                allowTransientRetries: false,
                _ =>
                {
                    invocationCount++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                }));

        Assert.Equal(2, invocationCount);
    }
}