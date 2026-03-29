using System.Globalization;
using LineAIAssistant.Models;
using LineAIAssistant.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace LineAIAssistant.Repositories;

public sealed class TaskRepository
{
    private readonly string _connectionString;

    public TaskRepository(IOptions<TaskStorageOptions> options)
    {
        _connectionString = options.Value.ConnectionString;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var dataSource = new SqliteConnectionStringBuilder(_connectionString).DataSource;
        if (!string.IsNullOrWhiteSpace(dataSource))
        {
            var fullPath = Path.IsPathRooted(dataSource)
                ? dataSource
                : Path.Combine(AppContext.BaseDirectory, dataSource);

            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        const string createTasksSql = """
            CREATE TABLE IF NOT EXISTS Tasks (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ChatType TEXT NOT NULL,
                ChatId TEXT NOT NULL,
                Title TEXT NOT NULL,
                Description TEXT NULL,
                DueDate TEXT NULL,
                AssignedToUserId TEXT NULL,
                AssignedToDisplayName TEXT NULL,
                CreatedByUserId TEXT NULL,
                CreatedByDisplayName TEXT NULL,
                IsCompleted INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                CompletedAt TEXT NULL
            );
            """;

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = createTasksSql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await EnsureTaskColumnsAsync(connection, cancellationToken);

        const string metadataSql = """
            CREATE TABLE IF NOT EXISTS ProcessedWebhookEvents (
                WebhookEventId TEXT PRIMARY KEY,
                ProcessedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ChatMembers (
                ChatType TEXT NOT NULL,
                ChatId TEXT NOT NULL,
                UserId TEXT NOT NULL,
                DisplayName TEXT NULL,
                Role TEXT NOT NULL,
                JoinedAt TEXT NOT NULL,
                LastSeenAt TEXT NOT NULL,
                PRIMARY KEY (ChatType, ChatId, UserId)
            );

            CREATE INDEX IF NOT EXISTS IX_Tasks_ChatScope ON Tasks (ChatType, ChatId);
            CREATE INDEX IF NOT EXISTS IX_Tasks_IsCompleted_DueDate ON Tasks (IsCompleted, DueDate);
            CREATE INDEX IF NOT EXISTS IX_ChatMembers_ChatScope ON ChatMembers (ChatType, ChatId, Role);
            CREATE INDEX IF NOT EXISTS IX_ProcessedWebhookEvents_ProcessedAt ON ProcessedWebhookEvents (ProcessedAt);
            """;

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = metadataSql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await CleanupProcessedWebhookEventsAsync(DateTimeOffset.UtcNow.AddDays(-7), cancellationToken);
    }

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1;";
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1;
    }

    public async Task<TaskItem> AddTaskAsync(
        string chatType,
        string chatId,
        string title,
        string? description,
        DateTimeOffset? dueDate,
        string? createdByUserId = null,
        string? createdByDisplayName = null,
        CancellationToken cancellationToken = default)
    {
        var createdAt = DateTimeOffset.UtcNow;
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Tasks (
                ChatType,
                ChatId,
                Title,
                Description,
                DueDate,
                AssignedToUserId,
                AssignedToDisplayName,
                CreatedByUserId,
                CreatedByDisplayName,
                IsCompleted,
                CreatedAt,
                UpcomingReminderSentAt,
                OverdueReminderSentAt)
            VALUES ($chatType, $chatId, $title, $description, $dueDate, NULL, NULL, $createdByUserId, $createdByDisplayName, 0, $createdAt, NULL, NULL);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$description", (object?)description ?? DBNull.Value);
        command.Parameters.AddWithValue("$dueDate", SerializeNullable(dueDate));
        command.Parameters.AddWithValue("$createdByUserId", (object?)NormalizeOptional(createdByUserId) ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdByDisplayName", (object?)NormalizeOptional(createdByDisplayName) ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdAt", Serialize(createdAt));

        var id = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);

        return new TaskItem
        {
            Id = id,
            ChatType = normalizedChatType,
            ChatId = normalizedChatId,
            Title = title,
            Description = description,
            DueDate = dueDate,
            CreatedByUserId = NormalizeOptional(createdByUserId),
            CreatedByDisplayName = NormalizeOptional(createdByDisplayName),
            IsCompleted = false,
            CreatedAt = createdAt
        };
    }

    public async Task<TaskItem?> SetTaskAssigneeAsync(
        long taskId,
        string chatType,
        string chatId,
        string? assignedToUserId,
        string? assignedToDisplayName,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);
        var normalizedAssigneeUserId = NormalizeOptional(assignedToUserId);
        var normalizedAssigneeDisplayName = NormalizeOptional(assignedToDisplayName);
        var existing = await GetTaskAsync(taskId, normalizedChatType, normalizedChatId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Tasks
            SET AssignedToUserId = $assignedToUserId,
                AssignedToDisplayName = $assignedToDisplayName
            WHERE Id = $taskId AND ChatType = $chatType AND ChatId = $chatId;
            """;
        command.Parameters.AddWithValue("$taskId", taskId);
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$assignedToUserId", (object?)normalizedAssigneeUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("$assignedToDisplayName", (object?)normalizedAssigneeDisplayName ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);

        return await GetTaskAsync(taskId, normalizedChatType, normalizedChatId, cancellationToken);
    }

    public async Task<ChatMember> UpsertChatMemberAsync(
        string chatType,
        string chatId,
        string userId,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);
        var normalizedUserId = NormalizeRequired(userId, nameof(userId));
        var normalizedDisplayName = NormalizeOptional(displayName);
        var now = DateTimeOffset.UtcNow;

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO ChatMembers (ChatType, ChatId, UserId, DisplayName, Role, JoinedAt, LastSeenAt)
                VALUES (
                    $chatType,
                    $chatId,
                    $userId,
                    $displayName,
                    CASE
                        WHEN EXISTS (SELECT 1 FROM ChatMembers WHERE ChatType = $chatType AND ChatId = $chatId)
                        THEN 'member'
                        ELSE 'owner'
                    END,
                    $now,
                    $now)
                ON CONFLICT(ChatType, ChatId, UserId) DO UPDATE SET
                    DisplayName = COALESCE(excluded.DisplayName, ChatMembers.DisplayName),
                    LastSeenAt = excluded.LastSeenAt;
                """;
            command.Parameters.AddWithValue("$chatType", normalizedChatType);
            command.Parameters.AddWithValue("$chatId", normalizedChatId);
            command.Parameters.AddWithValue("$userId", normalizedUserId);
            command.Parameters.AddWithValue("$displayName", (object?)normalizedDisplayName ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", Serialize(now));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        return (await GetChatMemberAsync(connection, normalizedChatType, normalizedChatId, normalizedUserId, cancellationToken))!;
    }

    public async Task<ChatMember?> GetChatMemberAsync(
        string chatType,
        string chatId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);
        var normalizedUserId = NormalizeRequired(userId, nameof(userId));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await GetChatMemberAsync(connection, normalizedChatType, normalizedChatId, normalizedUserId, cancellationToken);
    }

    public async Task<IReadOnlyList<ChatMember>> ListChatMembersAsync(
        string chatType,
        string chatId,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ChatType, ChatId, UserId, DisplayName, Role, JoinedAt, LastSeenAt
            FROM ChatMembers
            WHERE ChatType = $chatType AND ChatId = $chatId
            ORDER BY
                CASE Role
                    WHEN 'owner' THEN 0
                    WHEN 'admin' THEN 1
                    ELSE 2
                END,
                COALESCE(DisplayName, UserId) COLLATE NOCASE ASC;
            """;
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);

        var members = new List<ChatMember>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            members.Add(MapChatMember(reader));
        }

        return members;
    }

    public async Task<ChatMember?> UpdateChatMemberRoleAsync(
        string chatType,
        string chatId,
        string userId,
        string role,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);
        var normalizedUserId = NormalizeRequired(userId, nameof(userId));
        var normalizedRole = NormalizeRole(role);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE ChatMembers
            SET Role = $role
            WHERE ChatType = $chatType AND ChatId = $chatId AND UserId = $userId;
            """;
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$userId", normalizedUserId);
        command.Parameters.AddWithValue("$role", normalizedRole);

        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected == 0)
        {
            return null;
        }

        return await GetChatMemberAsync(connection, normalizedChatType, normalizedChatId, normalizedUserId, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(
        string chatType,
        string chatId,
        bool? isCompleted = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
                        SELECT Id, ChatType, ChatId, Title, Description, DueDate, IsCompleted, CreatedAt, CompletedAt, UpcomingReminderSentAt, OverdueReminderSentAt, AssignedToUserId, AssignedToDisplayName, CreatedByUserId, CreatedByDisplayName
            FROM Tasks
            WHERE ChatType = $chatType
              AND ChatId = $chatId
              AND ($isCompleted IS NULL OR IsCompleted = $isCompleted)
            ORDER BY IsCompleted ASC, DueDate IS NULL ASC, DueDate ASC, CreatedAt DESC;
            """;
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$isCompleted", isCompleted.HasValue ? isCompleted.Value ? 1 : 0 : DBNull.Value);

        var tasks = new List<TaskItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tasks.Add(MapTask(reader));
        }

        return tasks;
    }

    public async Task<IReadOnlyList<TaskItem>> ListPendingTasksWithDueDatesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, ChatType, ChatId, Title, Description, DueDate, IsCompleted, CreatedAt, CompletedAt, UpcomingReminderSentAt, OverdueReminderSentAt, AssignedToUserId, AssignedToDisplayName, CreatedByUserId, CreatedByDisplayName
            FROM Tasks
            WHERE IsCompleted = 0 AND DueDate IS NOT NULL
            ORDER BY DueDate ASC;
            """;

        var tasks = new List<TaskItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tasks.Add(MapTask(reader));
        }

        return tasks;
    }

    public async Task<TaskItem?> UpdateTaskAsync(
        long taskId,
        string chatType,
        string chatId,
        string? title,
        string? description,
        bool clearDescription,
        DateTimeOffset? dueDate,
        bool clearDueDate,
        CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);
        var existing = await GetTaskAsync(taskId, normalizedChatType, normalizedChatId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? existing.Title : title;
        var resolvedDescription = clearDescription ? null : description ?? existing.Description;
        var resolvedDueDate = clearDueDate ? null : dueDate ?? existing.DueDate;
        var dueDateChanged = resolvedDueDate != existing.DueDate;

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Tasks
            SET Title = $title,
                Description = $description,
                DueDate = $dueDate,
                UpcomingReminderSentAt = $upcomingReminderSentAt,
                OverdueReminderSentAt = $overdueReminderSentAt
            WHERE Id = $taskId AND ChatType = $chatType AND ChatId = $chatId;
            """;
        command.Parameters.AddWithValue("$taskId", taskId);
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$title", resolvedTitle);
        command.Parameters.AddWithValue("$description", (object?)resolvedDescription ?? DBNull.Value);
        command.Parameters.AddWithValue("$dueDate", SerializeNullable(resolvedDueDate));
        command.Parameters.AddWithValue("$upcomingReminderSentAt", dueDateChanged ? DBNull.Value : SerializeNullable(existing.UpcomingReminderSentAt));
        command.Parameters.AddWithValue("$overdueReminderSentAt", dueDateChanged ? DBNull.Value : SerializeNullable(existing.OverdueReminderSentAt));
        await command.ExecuteNonQueryAsync(cancellationToken);

        return await GetTaskAsync(taskId, normalizedChatType, normalizedChatId, cancellationToken);
    }

    public async Task<TaskItem?> CompleteTaskAsync(long taskId, string chatType, string chatId, CancellationToken cancellationToken = default)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Tasks
            SET IsCompleted = 1,
                CompletedAt = $completedAt
            WHERE Id = $taskId AND ChatType = $chatType AND ChatId = $chatId AND IsCompleted = 0;
            """;
        command.Parameters.AddWithValue("$taskId", taskId);
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$completedAt", Serialize(completedAt));

        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected == 0)
        {
            return null;
        }

        return await GetTaskAsync(taskId, normalizedChatType, normalizedChatId, cancellationToken);
    }

    public async Task<bool> DeleteTaskAsync(long taskId, string chatType, string chatId, CancellationToken cancellationToken = default)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Tasks WHERE Id = $taskId AND ChatType = $chatType AND ChatId = $chatId;";
        command.Parameters.AddWithValue("$taskId", taskId);
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);

        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task MarkUpcomingReminderSentAsync(
        long taskId,
        string chatType,
        string chatId,
        DateTimeOffset sentAt,
        CancellationToken cancellationToken = default)
    {
        await MarkReminderSentAsync(taskId, chatType, chatId, "UpcomingReminderSentAt", sentAt, cancellationToken);
    }

    public async Task MarkOverdueReminderSentAsync(
        long taskId,
        string chatType,
        string chatId,
        DateTimeOffset sentAt,
        CancellationToken cancellationToken = default)
    {
        await MarkReminderSentAsync(taskId, chatType, chatId, "OverdueReminderSentAt", sentAt, cancellationToken);
    }

    public async Task<bool> TryRegisterWebhookEventAsync(string webhookEventId, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ProcessedWebhookEvents (WebhookEventId, ProcessedAt)
            VALUES ($webhookEventId, $processedAt)
            ON CONFLICT(WebhookEventId) DO NOTHING;
            SELECT changes();
            """;
        command.Parameters.AddWithValue("$webhookEventId", webhookEventId);
        command.Parameters.AddWithValue("$processedAt", Serialize(DateTimeOffset.UtcNow));

        var changes = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken) ?? 0L, CultureInfo.InvariantCulture);
        return changes > 0;
    }

    public async Task CleanupProcessedWebhookEventsAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ProcessedWebhookEvents WHERE ProcessedAt < $olderThan;";
        command.Parameters.AddWithValue("$olderThan", Serialize(olderThan));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<TaskItem?> GetTaskAsync(long taskId, string chatType, string chatId, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, ChatType, ChatId, Title, Description, DueDate, IsCompleted, CreatedAt, CompletedAt, UpcomingReminderSentAt, OverdueReminderSentAt, AssignedToUserId, AssignedToDisplayName, CreatedByUserId, CreatedByDisplayName
            FROM Tasks
            WHERE Id = $taskId AND ChatType = $chatType AND ChatId = $chatId;
            """;
        command.Parameters.AddWithValue("$taskId", taskId);
        command.Parameters.AddWithValue("$chatType", chatType);
        command.Parameters.AddWithValue("$chatId", chatId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return MapTask(reader);
    }

    private async Task MarkReminderSentAsync(
        long taskId,
        string chatType,
        string chatId,
        string columnName,
        DateTimeOffset sentAt,
        CancellationToken cancellationToken)
    {
        var normalizedChatType = NormalizeChatType(chatType);
        var normalizedChatId = NormalizeChatId(chatId);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE Tasks SET {columnName} = $sentAt WHERE Id = $taskId AND ChatType = $chatType AND ChatId = $chatId;";
        command.Parameters.AddWithValue("$taskId", taskId);
        command.Parameters.AddWithValue("$chatType", normalizedChatType);
        command.Parameters.AddWithValue("$chatId", normalizedChatId);
        command.Parameters.AddWithValue("$sentAt", Serialize(sentAt));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private SqliteConnection CreateConnection()
    {
        var builder = new SqliteConnectionStringBuilder(_connectionString);
        if (!string.IsNullOrWhiteSpace(builder.DataSource) && !Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = Path.Combine(AppContext.BaseDirectory, builder.DataSource);
        }

        return new SqliteConnection(builder.ToString());
    }

    private static async Task EnsureTaskColumnsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var existingColumns = await GetColumnNamesAsync(connection, cancellationToken);
        var hasLegacyUserIdColumn = existingColumns.Contains("UserId");

        await EnsureColumnAsync(connection, existingColumns, "ChatType", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "ChatId", "TEXT NULL", cancellationToken);
        await BackfillChatScopeAsync(connection, hasLegacyUserIdColumn, cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "UpcomingReminderSentAt", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "OverdueReminderSentAt", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "AssignedToUserId", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "AssignedToDisplayName", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "CreatedByUserId", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, existingColumns, "CreatedByDisplayName", "TEXT NULL", cancellationToken);
    }

    private static async Task<ChatMember?> GetChatMemberAsync(
        SqliteConnection connection,
        string chatType,
        string chatId,
        string userId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ChatType, ChatId, UserId, DisplayName, Role, JoinedAt, LastSeenAt
            FROM ChatMembers
            WHERE ChatType = $chatType AND ChatId = $chatId AND UserId = $userId;
            """;
        command.Parameters.AddWithValue("$chatType", chatType);
        command.Parameters.AddWithValue("$chatId", chatId);
        command.Parameters.AddWithValue("$userId", userId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return MapChatMember(reader);
    }

    private static async Task BackfillChatScopeAsync(
        SqliteConnection connection,
        bool hasLegacyUserIdColumn,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = hasLegacyUserIdColumn
            ? """
                UPDATE Tasks
                SET ChatType = COALESCE(NULLIF(ChatType, ''), 'user'),
                    ChatId = COALESCE(NULLIF(ChatId, ''), UserId)
                WHERE ChatType IS NULL OR TRIM(ChatType) = '' OR ChatId IS NULL OR TRIM(ChatId) = '';
                """
            : """
                UPDATE Tasks
                SET ChatType = COALESCE(NULLIF(ChatType, ''), 'user')
                WHERE ChatType IS NULL OR TRIM(ChatType) = '';
                """;

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<HashSet<string>> GetColumnNamesAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(Tasks);";

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        ISet<string> existingColumns,
        string columnName,
        string columnDefinition,
        CancellationToken cancellationToken)
    {
        if (existingColumns.Contains(columnName))
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = $"ALTER TABLE Tasks ADD COLUMN {columnName} {columnDefinition};";
        await command.ExecuteNonQueryAsync(cancellationToken);
        existingColumns.Add(columnName);
    }

    private static TaskItem MapTask(SqliteDataReader reader)
    {
        return new TaskItem
        {
            Id = reader.GetInt64(0),
            ChatType = reader.GetString(1),
            ChatId = reader.GetString(2),
            Title = reader.GetString(3),
            Description = reader.IsDBNull(4) ? null : reader.GetString(4),
            DueDate = DeserializeNullable(reader, 5),
            IsCompleted = reader.GetInt64(6) == 1,
            CreatedAt = Deserialize(reader.GetString(7)),
            CompletedAt = DeserializeNullable(reader, 8),
            UpcomingReminderSentAt = DeserializeNullable(reader, 9),
            OverdueReminderSentAt = DeserializeNullable(reader, 10),
            AssignedToUserId = reader.IsDBNull(11) ? null : reader.GetString(11),
            AssignedToDisplayName = reader.IsDBNull(12) ? null : reader.GetString(12),
            CreatedByUserId = reader.IsDBNull(13) ? null : reader.GetString(13),
            CreatedByDisplayName = reader.IsDBNull(14) ? null : reader.GetString(14)
        };
    }

    private static ChatMember MapChatMember(SqliteDataReader reader)
    {
        return new ChatMember
        {
            ChatType = reader.GetString(0),
            ChatId = reader.GetString(1),
            UserId = reader.GetString(2),
            DisplayName = reader.IsDBNull(3) ? null : reader.GetString(3),
            Role = reader.GetString(4),
            JoinedAt = Deserialize(reader.GetString(5)),
            LastSeenAt = Deserialize(reader.GetString(6))
        };
    }

    private static string NormalizeChatType(string chatType) => chatType.Trim().ToLowerInvariant();

    private static string NormalizeChatId(string chatId) => chatId.Trim();

    private static string NormalizeRole(string role)
    {
        var normalizedRole = role.Trim().ToLowerInvariant();
        return normalizedRole switch
        {
            "owner" or "admin" or "member" => normalizedRole,
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported chat member role.")
        };
    }

    private static string NormalizeRequired(string value, string paramName)
    {
        var normalized = NormalizeOptional(value);
        if (normalized is null)
        {
            throw new ArgumentException("Value is required.", paramName);
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Serialize(DateTimeOffset value)
        => value.ToString("O", CultureInfo.InvariantCulture);

    private static object SerializeNullable(DateTimeOffset? value)
        => value is null ? DBNull.Value : Serialize(value.Value);

    private static DateTimeOffset Deserialize(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateTimeOffset? DeserializeNullable(SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Deserialize(reader.GetString(ordinal));
}