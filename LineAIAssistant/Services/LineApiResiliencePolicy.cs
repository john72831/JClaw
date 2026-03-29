using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using LineAIAssistant.Options;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Services;

public sealed class LineApiResiliencePolicy
{
    private readonly LineApiResilienceOptions _options;
    private readonly ILogger<LineApiResiliencePolicy> _logger;
    private readonly ConcurrentDictionary<string, CircuitState> _circuits = new();

    public LineApiResiliencePolicy(
        IOptions<LineApiResilienceOptions> options,
        ILogger<LineApiResiliencePolicy> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<HttpResponseMessage> ExecuteAsync(
        string circuitKey,
        string operationName,
        bool allowTransientRetries,
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return await send(cancellationToken);
        }

        var state = _circuits.GetOrAdd(circuitKey, _ => new CircuitState());
        ThrowIfCircuitOpen(state, circuitKey);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var response = await send(cancellationToken);
                if (ShouldRetryResponse(response, allowTransientRetries, attempt, out var responseDelay))
                {
                    _logger.LogWarning(
                        "Transient LINE API response for {OperationName}. Status {StatusCode}. Retrying attempt {Attempt}/{MaxRetries} after {DelayMs} ms.",
                        operationName,
                        (int)response.StatusCode,
                        attempt + 1,
                        _options.MaxRetryAttempts,
                        (int)responseDelay.TotalMilliseconds);

                    response.Dispose();
                    await Task.Delay(responseDelay, cancellationToken);
                    continue;
                }

                if (IsTransientStatusCode(response.StatusCode))
                {
                    RecordFailure(state, circuitKey, operationName, $"HTTP {(int)response.StatusCode}");
                }
                else
                {
                    RecordSuccess(state, circuitKey);
                }

                return response;
            }
            catch (Exception ex) when (IsTransientException(ex, cancellationToken))
            {
                if (allowTransientRetries && attempt < _options.MaxRetryAttempts)
                {
                    var exceptionDelay = ComputeDelay(attempt, retryAfter: null);
                    _logger.LogWarning(
                        ex,
                        "Transient LINE API exception for {OperationName}. Retrying attempt {Attempt}/{MaxRetries} after {DelayMs} ms.",
                        operationName,
                        attempt + 1,
                        _options.MaxRetryAttempts,
                        (int)exceptionDelay.TotalMilliseconds);

                    await Task.Delay(exceptionDelay, cancellationToken);
                    continue;
                }

                RecordFailure(state, circuitKey, operationName, ex.GetType().Name);
                throw;
            }
        }
    }

    public IReadOnlyList<LineApiCircuitSnapshot> GetCircuitSnapshots()
    {
        var now = DateTimeOffset.UtcNow;
        return _circuits
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry =>
            {
                lock (entry.Value.SyncRoot)
                {
                    var isOpen = entry.Value.OpenUntilUtc is { } openUntil && openUntil > now;
                    return new LineApiCircuitSnapshot(
                        entry.Key,
                        isOpen ? "open" : "closed",
                        isOpen ? entry.Value.OpenUntilUtc : null,
                        isOpen ? null : entry.Value.ConsecutiveFailures);
                }
            })
            .ToArray();
    }

    private void ThrowIfCircuitOpen(CircuitState state, string circuitKey)
    {
        lock (state.SyncRoot)
        {
            if (state.OpenUntilUtc is null)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (state.OpenUntilUtc > now)
            {
                throw new LineApiCircuitOpenException(circuitKey, state.OpenUntilUtc.Value);
            }

            state.OpenUntilUtc = null;
            state.ConsecutiveFailures = 0;
            _logger.LogInformation("Closed LINE API circuit {CircuitKey} after break period elapsed.", circuitKey);
        }
    }

    private void RecordSuccess(CircuitState state, string circuitKey)
    {
        lock (state.SyncRoot)
        {
            if (state.ConsecutiveFailures == 0 && state.OpenUntilUtc is null)
            {
                return;
            }

            state.ConsecutiveFailures = 0;
            state.OpenUntilUtc = null;
            _logger.LogInformation("Reset LINE API circuit {CircuitKey} after successful response.", circuitKey);
        }
    }

    private void RecordFailure(CircuitState state, string circuitKey, string operationName, string failureReason)
    {
        lock (state.SyncRoot)
        {
            state.ConsecutiveFailures++;
            if (state.ConsecutiveFailures < _options.ConsecutiveFailureThreshold)
            {
                _logger.LogWarning(
                    "Recorded transient LINE API failure for {OperationName}. Circuit {CircuitKey} has {FailureCount}/{Threshold} consecutive failures. Reason: {FailureReason}",
                    operationName,
                    circuitKey,
                    state.ConsecutiveFailures,
                    _options.ConsecutiveFailureThreshold,
                    failureReason);
                return;
            }

            state.ConsecutiveFailures = 0;
            state.OpenUntilUtc = DateTimeOffset.UtcNow.AddSeconds(_options.CircuitBreakSeconds);
            _logger.LogError(
                "Opened LINE API circuit {CircuitKey} for {BreakSeconds} seconds after transient failures in {OperationName}. Reason: {FailureReason}",
                circuitKey,
                _options.CircuitBreakSeconds,
                operationName,
                failureReason);
        }
    }

    private bool ShouldRetryResponse(
        HttpResponseMessage response,
        bool allowTransientRetries,
        int attempt,
        out TimeSpan delay)
    {
        delay = TimeSpan.Zero;
        if (!allowTransientRetries || attempt >= _options.MaxRetryAttempts || !IsTransientStatusCode(response.StatusCode))
        {
            return false;
        }

        delay = ComputeDelay(attempt, response.Headers.RetryAfter);
        return true;
    }

    private TimeSpan ComputeDelay(int attempt, RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return ClampDelay(delta);
        }

        if (retryAfter?.Date is { } retryDate)
        {
            var computed = retryDate - DateTimeOffset.UtcNow;
            if (computed > TimeSpan.Zero)
            {
                return ClampDelay(computed);
            }
        }

        var delayMs = _options.BaseDelayMilliseconds * Math.Pow(2, attempt);
        return ClampDelay(TimeSpan.FromMilliseconds(delayMs));
    }

    private TimeSpan ClampDelay(TimeSpan delay)
    {
        var min = TimeSpan.FromMilliseconds(_options.BaseDelayMilliseconds);
        var max = TimeSpan.FromMilliseconds(_options.MaxDelayMilliseconds);
        if (delay < min)
        {
            return min;
        }

        return delay > max ? max : delay;
    }

    private static bool IsTransientException(Exception exception, CancellationToken cancellationToken)
        => exception is HttpRequestException
            || exception is TaskCanceledException && !cancellationToken.IsCancellationRequested;

    private static bool IsTransientStatusCode(HttpStatusCode statusCode)
        => statusCode == HttpStatusCode.RequestTimeout
            || (int)statusCode == 429
            || (int)statusCode >= 500;

    private sealed class CircuitState
    {
        public object SyncRoot { get; } = new();

        public int ConsecutiveFailures { get; set; }

        public DateTimeOffset? OpenUntilUtc { get; set; }
    }
}

public sealed record LineApiCircuitSnapshot(
    string CircuitKey,
    string State,
    DateTimeOffset? OpenUntilUtc,
    int? ConsecutiveFailures);