namespace LineAIAssistant.Services;

public interface ILineAccessTokenProvider
{
    bool AutoRefreshEnabled { get; }

    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    Task<string> ForceRefreshAsync(CancellationToken cancellationToken = default);
}