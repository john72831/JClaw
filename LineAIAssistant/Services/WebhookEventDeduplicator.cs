using LineAIAssistant.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace LineAIAssistant.Services;

public sealed class WebhookEventDeduplicator
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(24);
    private readonly IMemoryCache _memoryCache;
    private readonly TaskRepository _taskRepository;

    public WebhookEventDeduplicator(IMemoryCache memoryCache, TaskRepository taskRepository)
    {
        _memoryCache = memoryCache;
        _taskRepository = taskRepository;
    }

    public async Task<bool> TryBeginAsync(string? webhookEventId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(webhookEventId))
        {
            return true;
        }

        if (_memoryCache.TryGetValue(webhookEventId, out _))
        {
            return false;
        }

        var registered = await _taskRepository.TryRegisterWebhookEventAsync(webhookEventId, cancellationToken);
        _memoryCache.Set(webhookEventId, true, CacheDuration);
        return registered;
    }
}