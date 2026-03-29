using LineAIAssistant.Models;
using LineAIAssistant.Options;
using LineAIAssistant.Repositories;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Services;

public sealed class TaskReminderService : BackgroundService
{
    private readonly TaskReminderOptions _options;
    private readonly TaskRepository _taskRepository;
    private readonly LineMessagingService _lineMessagingService;
    private readonly ILogger<TaskReminderService> _logger;

    public TaskReminderService(
        IOptions<TaskReminderOptions> options,
        TaskRepository taskRepository,
        LineMessagingService lineMessagingService,
        ILogger<TaskReminderService> logger)
    {
        _options = options.Value;
        _taskRepository = taskRepository;
        _lineMessagingService = lineMessagingService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Task reminders are disabled.");
            return;
        }

        await RunCycleAsync(stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.PollingIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunCycleAsync(stoppingToken);
        }
    }

    private async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var leadTime = TimeSpan.FromMinutes(_options.ReminderLeadMinutes);
        var tasks = await _taskRepository.ListPendingTasksWithDueDatesAsync(cancellationToken);

        foreach (var task in tasks)
        {
            try
            {
                await ProcessTaskAsync(task, now, leadTime, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to process reminder for task {TaskId}.", task.Id);
            }
        }
    }

    private async Task ProcessTaskAsync(
        TaskItem task,
        DateTimeOffset now,
        TimeSpan leadTime,
        CancellationToken cancellationToken)
    {
        if (task.DueDate is null || string.IsNullOrWhiteSpace(task.ChatId) || string.IsNullOrWhiteSpace(task.ChatType))
        {
            return;
        }

        var dueDate = task.DueDate.Value;
        if (dueDate <= now)
        {
            if (task.OverdueReminderSentAt is not null)
            {
                return;
            }

            await _lineMessagingService.PushTextAsync(task.ChatId, BuildOverdueReminder(task, now), cancellationToken);
            await _taskRepository.MarkOverdueReminderSentAsync(task.Id, task.ChatType, task.ChatId, now, cancellationToken);
            return;
        }

        if (task.UpcomingReminderSentAt is not null)
        {
            return;
        }

        if (dueDate - now <= leadTime)
        {
            await _lineMessagingService.PushTextAsync(task.ChatId, BuildUpcomingReminder(task, now), cancellationToken);
            await _taskRepository.MarkUpcomingReminderSentAsync(task.Id, task.ChatType, task.ChatId, now, cancellationToken);
        }
    }

    private static string BuildUpcomingReminder(TaskItem task, DateTimeOffset now)
    {
        var dueDate = task.DueDate!.Value;
        var remaining = dueDate - now;
        var remainingText = remaining.TotalHours >= 1
            ? $"約 {Math.Ceiling(remaining.TotalHours)} 小時"
            : $"約 {Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} 分鐘";

        return $"提醒你：任務 #{task.Id}「{task.Title}」將在 {remainingText} 後到期。截止時間 {dueDate:yyyy-MM-dd HH:mm zzz}。";
    }

    private static string BuildOverdueReminder(TaskItem task, DateTimeOffset now)
    {
        var dueDate = task.DueDate!.Value;
        var overdue = now - dueDate;
        var overdueText = overdue.TotalHours >= 1
            ? $"約 {Math.Ceiling(overdue.TotalHours)} 小時"
            : $"約 {Math.Max(1, (int)Math.Ceiling(overdue.TotalMinutes))} 分鐘";

        return $"逾期提醒：任務 #{task.Id}「{task.Title}」已逾期 {overdueText}。原定截止時間 {dueDate:yyyy-MM-dd HH:mm zzz}。";
    }
}