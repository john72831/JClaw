using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using GitHub.Copilot.SDK;
using LineAIAssistant.Models;
using LineAIAssistant.Options;
using LineAIAssistant.Repositories;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Services;

public sealed class CopilotAssistantService : IHostedService, IAsyncDisposable
{
    private readonly CopilotAssistantOptions _options;
    private readonly TaskRepository _taskRepository;
    private readonly ILogger<CopilotAssistantService> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _conversationLocks = new();
    private readonly ConcurrentDictionary<string, CopilotSession> _sessions = new();
    private CopilotClient? _client;

    public CopilotAssistantService(
        IOptions<CopilotAssistantOptions> options,
        TaskRepository taskRepository,
        ILogger<CopilotAssistantService> logger)
    {
        _options = options.Value;
        _taskRepository = taskRepository;
        _logger = logger;
    }

    public ConnectionState ConnectionState => _client?.State ?? ConnectionState.Disconnected;

    public bool IsReady => ConnectionState == ConnectionState.Connected;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var cliUrl = NormalizeOptional(_options.CliUrl);
        var cliPath = NormalizeOptional(_options.CliPath);

        _client = new CopilotClient(new CopilotClientOptions
        {
            CliPath = cliUrl is null ? cliPath ?? "copilot" : null,
            CliUrl = cliUrl,
            Cwd = ResolveWorkingDirectory(),
            LogLevel = _options.LogLevel
        });

        if (_options.McpServers is { Count: > 0 })
        {
            _logger.LogInformation("Configured {McpServerCount} MCP server(s) for Copilot sessions.", _options.McpServers.Count);
        }

        await _client.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await DisposeSessionsAsync();

        if (_client is not null)
        {
            await _client.StopAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeSessionsAsync();

        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        foreach (var item in _conversationLocks)
        {
            item.Value.Dispose();
        }
    }

    public async Task<string> ProcessUserMessageAsync(LineConversationContext conversation, string message, CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            throw new InvalidOperationException("Copilot client has not started.");
        }

        var gate = _conversationLocks.GetOrAdd(conversation.SessionKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await SendWithRecoveryAsync(conversation, message, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> SendWithRecoveryAsync(LineConversationContext conversation, string message, CancellationToken cancellationToken)
    {
        var session = await GetOrCreateSessionAsync(conversation, cancellationToken);
        try
        {
            return await SendPromptAsync(session, conversation, message, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Copilot session for conversation {ConversationKey} failed; recreating session and retrying once.", conversation.SessionKey);
            await ResetSessionAsync(conversation.SessionKey);

            session = await GetOrCreateSessionAsync(conversation, cancellationToken);
            return await SendPromptAsync(session, conversation, message, cancellationToken);
        }
    }

    private async Task<string> SendPromptAsync(CopilotSession session, LineConversationContext conversation, string message, CancellationToken cancellationToken)
    {
        var response = await session.SendAndWaitAsync(
            new MessageOptions { Prompt = BuildPrompt(conversation, message) },
            TimeSpan.FromSeconds(_options.RequestTimeoutSeconds),
            cancellationToken);

        var content = response?.Data.Content?.Trim();
        if (!string.IsNullOrWhiteSpace(content))
        {
            return content;
        }

        _logger.LogWarning("Copilot returned an empty response for conversation {ConversationKey}.", conversation.SessionKey);
        return "我目前沒有產生可讀回覆，請稍後再試一次。";
    }

    private async Task<CopilotSession> GetOrCreateSessionAsync(LineConversationContext conversation, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(conversation.SessionKey, out var existingSession))
        {
            return existingSession;
        }

        var session = await CreateOrResumeSessionAsync(conversation, cancellationToken);
        if (_sessions.TryAdd(conversation.SessionKey, session))
        {
            return session;
        }

        await session.DisposeAsync();
        return _sessions[conversation.SessionKey];
    }

    private async Task<CopilotSession> CreateOrResumeSessionAsync(LineConversationContext conversation, CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            throw new InvalidOperationException("Copilot client has not started.");
        }

        var sessionId = BuildSessionId(conversation);

        try
        {
            var resumedSession = await _client.ResumeSessionAsync(sessionId, BuildResumeSessionConfig(conversation), cancellationToken);
            _logger.LogInformation("Resumed Copilot session {SessionId} for conversation {ConversationKey}.", sessionId, conversation.SessionKey);
            return resumedSession;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to resume Copilot session {SessionId}; creating a new one.", sessionId);
            var newSession = await _client.CreateSessionAsync(BuildSessionConfig(conversation), cancellationToken);
            _logger.LogInformation("Created new Copilot session {SessionId} for conversation {ConversationKey}.", sessionId, conversation.SessionKey);
            return newSession;
        }
    }

    private async Task ResetSessionAsync(string sessionKey)
    {
        if (_sessions.TryRemove(sessionKey, out var session))
        {
            await session.DisposeAsync();
        }
    }

    private async Task DisposeSessionsAsync()
    {
        foreach (var entry in _sessions)
        {
            if (_sessions.TryRemove(entry.Key, out var session))
            {
                await session.DisposeAsync();
            }
        }
    }

    private string BuildSessionId(LineConversationContext conversation)
        => $"line-{conversation.SourceType}-{conversation.ConversationId}";

    private string ResolveWorkingDirectory()
        => string.IsNullOrWhiteSpace(_options.WorkingDirectory) ? AppContext.BaseDirectory : _options.WorkingDirectory;

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private SessionConfig BuildSessionConfig(LineConversationContext conversation)
    {
        return new SessionConfig
        {
            SessionId = BuildSessionId(conversation),
            Model = _options.Model,
            Streaming = _options.UseStreaming,
            OnPermissionRequest = PermissionHandler.ApproveAll,
            WorkingDirectory = ResolveWorkingDirectory(),
            McpServers = CopilotMcpServerConfigFactory.Create(_options),
            Tools = BuildTools(conversation),
            SystemMessage = BuildSystemMessage(conversation)
        };
    }

    private ResumeSessionConfig BuildResumeSessionConfig(LineConversationContext conversation)
    {
        return new ResumeSessionConfig
        {
            Model = _options.Model,
            Streaming = _options.UseStreaming,
            OnPermissionRequest = PermissionHandler.ApproveAll,
            WorkingDirectory = ResolveWorkingDirectory(),
            McpServers = CopilotMcpServerConfigFactory.Create(_options),
            Tools = BuildTools(conversation),
            SystemMessage = BuildSystemMessage(conversation)
        };
    }

    private ICollection<AIFunction> BuildTools(LineConversationContext conversation)
    {
        return new List<AIFunction>
        {
            BuildCurrentDateTimeTool(),
            BuildAddTaskTool(conversation),
            BuildListTasksTool(conversation),
            BuildListChatMembersTool(conversation),
            BuildUpdateTaskTool(conversation),
            BuildAssignTaskTool(conversation),
            BuildCompleteTaskTool(conversation),
            BuildDeleteTaskTool(conversation),
            BuildUpdateChatMemberRoleTool(conversation)
        };
    }

    private static SystemMessageConfig BuildSystemMessage(LineConversationContext conversation)
    {
        var scopeInstruction = conversation.SourceType switch
        {
            "group" => "- 你目前服務的是 LINE 群組。任務工具操作的是這個群組共用的待辦清單。",
            "room" => "- 你目前服務的是 LINE 多人聊天室。任務工具操作的是這個聊天室共用的待辦清單。",
            _ => "- 你目前服務的是一對一聊天。任務工具操作的是使用者的私人待辦清單。"
        };

        return new SystemMessageConfig
        {
            Mode = SystemMessageMode.Append,
            Content = $"""
你是一位透過 LINE 提供服務的 AI 私人助理。

回覆規則：
- 一律使用繁體中文。
- 回覆要簡潔、具體、可執行。
- 若聊天場景是群組或多人聊天室，請把任務視為共享清單，不要當成單一使用者的私人待辦。
- 當使用者想新增、查看、修改、完成或刪除待辦事項時，優先使用提供的工具，不要假裝已經操作成功。
- 當使用者在共享聊天中提到把任務指派給某人、查詢誰負責、列出成員、設定管理員或調整角色時，先使用 list_chat_members 確認已知成員，再使用 assign_task 或 update_chat_member_role。
- 若成員不在 list_chat_members 的結果中，不要捏造 userId；請明確要求對方先在該聊天空間發過一則訊息後再操作。
- 若工具回傳沒有資料，請直接說明目前狀態。
- 當使用者提到今天、明天、後天、下週、月底等相對時間時，先呼叫 get_current_datetime 再決定到期時間。
- 若日期仍然不夠明確，先追問必要資訊，不要憑空捏造期限。
- 若使用者沒有明確要求操作任務，先自然回覆問題，再視需要主動建議可建立待辦。
{scopeInstruction}
"""
        };
    }

    private AIFunction BuildCurrentDateTimeTool()
    {
        return AIFunctionFactory.Create(
            () => new
            {
                UtcNow = DateTimeOffset.UtcNow,
                LocalNow = DateTimeOffset.Now,
                LocalTimeZone = TimeZoneInfo.Local.Id
            },
            CreateToolOptions("get_current_datetime", "取得目前的 UTC 與本機時間，供解析相對日期與提醒用途。"));
    }

    private AIFunction BuildAddTaskTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async (
                [Description("任務標題，需簡短明確。")]
                string title,
                [Description("任務描述，可省略。")]
                string? description,
                [Description("到期日，請使用 ISO 8601 日期時間字串，例如 2026-03-29T18:00:00+08:00，可省略。")]
                string? dueDate) =>
            {
                var parsedDueDate = ParseDueDate(dueDate);
                var actor = await GetActorMemberAsync(conversation);
                var task = await _taskRepository.AddTaskAsync(
                    conversation.SourceType,
                    conversation.ConversationId,
                    title,
                    description,
                    parsedDueDate,
                    actor?.UserId ?? conversation.ActorUserId,
                    actor?.DisplayName);
                return new
                {
                    task.Id,
                    task.Title,
                    task.Description,
                    task.DueDate,
                    task.CreatedByUserId,
                    task.CreatedByDisplayName,
                    Message = $"已新增任務 #{task.Id}：{task.Title}"
                };
            },
            CreateToolOptions("add_task", "新增一筆目前聊天空間的待辦任務。"));
    }

    private AIFunction BuildListTasksTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async ([Description("篩選狀態，可用值：pending、completed、all。")]
                string? status) =>
            {
                bool? isCompleted = status?.Trim().ToLowerInvariant() switch
                {
                    "pending" => false,
                    "completed" => true,
                    _ => null
                };

                var tasks = await _taskRepository.ListTasksAsync(conversation.SourceType, conversation.ConversationId, isCompleted);
                return tasks.Select(task => new
                {
                    task.Id,
                    task.Title,
                    task.Description,
                    task.DueDate,
                    task.AssignedToUserId,
                    AssignedToDisplayName = task.AssignedToDisplayName ?? task.AssignedToUserId,
                    task.CreatedByUserId,
                    CreatedByDisplayName = task.CreatedByDisplayName ?? task.CreatedByUserId,
                    task.IsCompleted,
                    task.CreatedAt,
                    task.CompletedAt
                }).ToArray();
            },
            CreateToolOptions("list_tasks", "列出目前聊天空間的待辦任務，可依狀態篩選。"));
    }

    private AIFunction BuildListChatMembersTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async () =>
            {
                var members = await _taskRepository.ListChatMembersAsync(conversation.SourceType, conversation.ConversationId);
                return new
                {
                    conversation.ActorUserId,
                    Members = members.Select(member => new
                    {
                        member.UserId,
                        DisplayName = member.DisplayName ?? member.UserId,
                        member.Role,
                        member.JoinedAt,
                        member.LastSeenAt
                    }).ToArray(),
                    Message = members.Count == 0
                        ? "目前尚未記錄任何聊天成員。若要指派任務或管理角色，請先讓對方在這個聊天空間至少發過一則訊息。"
                        : $"已載入 {members.Count} 位聊天成員。"
                };
            },
            CreateToolOptions("list_chat_members", "列出目前聊天空間中已知的成員與角色，供任務指派或角色管理使用。"));
    }

    private AIFunction BuildUpdateTaskTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async (
                [Description("要更新的任務 ID。")]
                long taskId,
                [Description("新標題，可省略。")]
                string? title,
                [Description("新描述，可省略；若要清空描述，請搭配 clearDescription=true。")]
                string? description,
                [Description("新的到期日，請使用 ISO 8601 日期時間字串；若省略則保留原值。")]
                string? dueDate,
                [Description("是否清空描述。")]
                bool clearDescription,
                [Description("是否清空到期日。")]
                bool clearDueDate) =>
            {
                var parsedDueDate = clearDueDate ? null : ParseDueDate(dueDate);
                var task = await _taskRepository.UpdateTaskAsync(
                    taskId,
                    conversation.SourceType,
                    conversation.ConversationId,
                    title,
                    description,
                    clearDescription,
                    parsedDueDate,
                    clearDueDate);

                return task is null
                    ? new
                    {
                        Success = false,
                        Id = (long?)null,
                        Title = (string?)null,
                        Description = (string?)null,
                        DueDate = (DateTimeOffset?)null,
                        Message = $"找不到可更新的任務 #{taskId}。"
                    }
                    : new
                    {
                        Success = true,
                        Id = (long?)task.Id,
                        Title = (string?)task.Title,
                        Description = task.Description,
                        DueDate = task.DueDate,
                        Message = $"已更新任務 #{task.Id}：{task.Title}"
                    };
            },
            CreateToolOptions("update_task", "更新目前聊天空間中指定任務的標題、描述或到期日。"));
    }

    private AIFunction BuildAssignTaskTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async (
                [Description("要指派的任務 ID。")]
                long taskId,
                [Description("要指派給哪位成員的 userId；若只知道名稱，請先呼叫 list_chat_members 找到對應 userId。若要取消指派可省略。")]
                string? assigneeUserId,
                [Description("是否取消目前指派。")]
                bool clearAssignee) =>
            {
                if (clearAssignee)
                {
                    var clearedTask = await _taskRepository.SetTaskAssigneeAsync(
                        taskId,
                        conversation.SourceType,
                        conversation.ConversationId,
                        null,
                        null);

                    return clearedTask is null
                        ? (object)new { Success = false, Message = $"找不到可取消指派的任務 #{taskId}。" }
                        : new
                        {
                            Success = true,
                            clearedTask.Id,
                            clearedTask.AssignedToUserId,
                            clearedTask.AssignedToDisplayName,
                            Message = $"已取消任務 #{clearedTask.Id} 的指派。"
                        };
                }

                if (string.IsNullOrWhiteSpace(assigneeUserId))
                {
                    return (object)new { Success = false, Message = "請提供要指派的成員 userId；若只知道名稱，請先呼叫 list_chat_members 查詢。" };
                }

                var member = await _taskRepository.GetChatMemberAsync(
                    conversation.SourceType,
                    conversation.ConversationId,
                    assigneeUserId);

                if (member is null)
                {
                    return (object)new
                    {
                        Success = false,
                        Message = $"目前聊天空間找不到成員 {assigneeUserId}。請先呼叫 list_chat_members 確認可用成員。"
                    };
                }

                var task = await _taskRepository.SetTaskAssigneeAsync(
                    taskId,
                    conversation.SourceType,
                    conversation.ConversationId,
                    member.UserId,
                    member.DisplayName);

                return task is null
                    ? (object)new { Success = false, Message = $"找不到可指派的任務 #{taskId}。" }
                    : new
                    {
                        Success = true,
                        task.Id,
                        task.AssignedToUserId,
                        task.AssignedToDisplayName,
                        Message = $"已將任務 #{task.Id} 指派給 {FormatMemberLabel(member)}。"
                    };
            },
            CreateToolOptions("assign_task", "將目前聊天空間中的任務指派給某位已知成員，或取消指派。"));
    }

    private AIFunction BuildCompleteTaskTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async ([Description("要完成的任務 ID。")]
                long taskId) =>
            {
                var task = await _taskRepository.CompleteTaskAsync(taskId, conversation.SourceType, conversation.ConversationId);
                return task is null
                    ? new { Success = false, Message = $"找不到可完成的任務 #{taskId}。" }
                    : new { Success = true, Message = $"已完成任務 #{task.Id}：{task.Title}" };
            },
            CreateToolOptions("complete_task", "將目前聊天空間中指定任務標記為完成。"));
    }

    private AIFunction BuildDeleteTaskTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async ([Description("要刪除的任務 ID。")]
                long taskId) =>
            {
                var deleted = await _taskRepository.DeleteTaskAsync(taskId, conversation.SourceType, conversation.ConversationId);
                return new
                {
                    Success = deleted,
                    Message = deleted ? $"已刪除任務 #{taskId}。" : $"找不到任務 #{taskId}，無法刪除。"
                };
            },
            CreateToolOptions("delete_task", "刪除目前聊天空間中的指定任務。"));
    }

    private AIFunction BuildUpdateChatMemberRoleTool(LineConversationContext conversation)
    {
        return AIFunctionFactory.Create(
            async (
                [Description("要調整角色的成員 userId。")]
                string targetUserId,
                [Description("新的角色，可用值：admin、member。owner 目前不可直接指定。")]
                string role) =>
            {
                if (!conversation.IsSharedChat)
                {
                    return (object)new { Success = false, Message = "角色管理僅適用於群組或多人聊天室。" };
                }

                if (string.IsNullOrWhiteSpace(conversation.ActorUserId))
                {
                    return (object)new { Success = false, Message = "目前無法辨識這次操作的發話者，無法管理角色。" };
                }

                if (!TryNormalizeManageableRole(role, out var normalizedRole))
                {
                    return (object)new { Success = false, Message = "目前僅支援將角色設為 admin 或 member。" };
                }

                var actorMember = await _taskRepository.GetChatMemberAsync(
                    conversation.SourceType,
                    conversation.ConversationId,
                    conversation.ActorUserId);

                if (actorMember is null)
                {
                    return (object)new { Success = false, Message = "目前找不到你的成員資料，請在這個聊天空間再發一次訊息後重試。" };
                }

                if (!string.Equals(actorMember.Role, "owner", StringComparison.OrdinalIgnoreCase))
                {
                    return (object)new { Success = false, Message = "只有 owner 可以調整其他成員的角色。" };
                }

                var targetMember = await _taskRepository.GetChatMemberAsync(
                    conversation.SourceType,
                    conversation.ConversationId,
                    targetUserId);

                if (targetMember is null)
                {
                    return (object)new
                    {
                        Success = false,
                        Message = $"目前聊天空間找不到成員 {targetUserId}。請先呼叫 list_chat_members 確認可用成員。"
                    };
                }

                if (string.Equals(targetMember.UserId, conversation.ActorUserId, StringComparison.Ordinal))
                {
                    return (object)new { Success = false, Message = "目前不支援修改自己的角色。" };
                }

                if (string.Equals(targetMember.Role, "owner", StringComparison.OrdinalIgnoreCase))
                {
                    return (object)new { Success = false, Message = "目前不支援調整 owner 角色。" };
                }

                var updatedMember = await _taskRepository.UpdateChatMemberRoleAsync(
                    conversation.SourceType,
                    conversation.ConversationId,
                    targetMember.UserId,
                    normalizedRole);

                return updatedMember is null
                    ? (object)new { Success = false, Message = $"找不到可更新角色的成員 {targetUserId}。" }
                    : new
                    {
                        Success = true,
                        updatedMember.UserId,
                        DisplayName = updatedMember.DisplayName ?? updatedMember.UserId,
                        updatedMember.Role,
                        Message = $"已將 {FormatMemberLabel(updatedMember)} 設為 {updatedMember.Role}。"
                    };
            },
            CreateToolOptions("update_chat_member_role", "更新目前共享聊天空間中某位成員的角色。可用角色：admin、member。"));
    }

    private async Task<ChatMember?> GetActorMemberAsync(LineConversationContext conversation)
    {
        if (string.IsNullOrWhiteSpace(conversation.ActorUserId))
        {
            return null;
        }

        return await _taskRepository.GetChatMemberAsync(
            conversation.SourceType,
            conversation.ConversationId,
            conversation.ActorUserId);
    }

    private static string FormatMemberLabel(ChatMember member)
        => member.DisplayName ?? member.UserId;

    private static bool TryNormalizeManageableRole(string role, out string normalizedRole)
    {
        normalizedRole = role.Trim().ToLowerInvariant();
        return normalizedRole is "admin" or "member";
    }

    private static string BuildPrompt(LineConversationContext conversation, string message)
    {
        if (!conversation.IsSharedChat)
        {
            return message;
        }

        if (string.IsNullOrWhiteSpace(conversation.ActorUserId))
        {
            return $"[共享聊天場景：{conversation.SourceType}]\n{message}";
        }

        return $"[共享聊天場景：{conversation.SourceType}]\n[發話者 userId：{conversation.ActorUserId}]\n{message}";
    }

    private static DateTimeOffset? ParseDueDate(string? dueDate)
    {
        if (string.IsNullOrWhiteSpace(dueDate))
        {
            return null;
        }

        return DateTimeOffset.TryParse(dueDate, out var parsedDueDate)
            ? parsedDueDate
            : null;
    }

    private static AIFunctionFactoryOptions CreateToolOptions(string name, string description)
    {
        return new AIFunctionFactoryOptions
        {
            Name = name,
            Description = description,
            AdditionalProperties = new ReadOnlyDictionary<string, object?>(
                new Dictionary<string, object?>
                {
                    ["skip_permission"] = true
                })
        };
    }
}