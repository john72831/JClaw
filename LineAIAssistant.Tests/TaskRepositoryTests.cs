using Microsoft.Data.Sqlite;
using LineAIAssistant.Options;
using LineAIAssistant.Repositories;

namespace LineAIAssistant.Tests;

public sealed class TaskRepositoryTests
{
    [Fact]
    public async Task Repository_CanAddListCompleteAndDeleteTasks()
    {
        await WithRepositoryAsync(async repository =>
        {
            var created = await repository.AddTaskAsync(
                "user",
                "user-1",
                "準備簡報",
                "週一會議使用",
                new DateTimeOffset(2026, 3, 30, 10, 0, 0, TimeSpan.FromHours(8)));

            Assert.True(created.Id > 0);

            var pendingTasks = await repository.ListTasksAsync("user", "user-1", false);
            Assert.Single(pendingTasks);
            Assert.Equal("準備簡報", pendingTasks[0].Title);

            var completed = await repository.CompleteTaskAsync(created.Id, "user", "user-1");
            Assert.NotNull(completed);
            Assert.True(completed!.IsCompleted);

            var completedTasks = await repository.ListTasksAsync("user", "user-1", true);
            Assert.Single(completedTasks);

            var deleted = await repository.DeleteTaskAsync(created.Id, "user", "user-1");
            Assert.True(deleted);

            var allTasks = await repository.ListTasksAsync("user", "user-1");
            Assert.Empty(allTasks);
        });
    }

    [Fact]
    public async Task Repository_CanUpdateTaskAndResetReminderState_WhenDueDateChanges()
    {
        await WithRepositoryAsync(async repository =>
        {
            var created = await repository.AddTaskAsync(
                "user",
                "user-1",
                "提交報表",
                "月底前完成",
                new DateTimeOffset(2026, 3, 30, 18, 0, 0, TimeSpan.FromHours(8)));

            await repository.MarkUpcomingReminderSentAsync(created.Id, "user", "user-1", DateTimeOffset.UtcNow);

            var updated = await repository.UpdateTaskAsync(
                created.Id,
                "user",
                "user-1",
                "提交新版報表",
                null,
                false,
                new DateTimeOffset(2026, 4, 1, 9, 0, 0, TimeSpan.FromHours(8)),
                false);

            Assert.NotNull(updated);
            Assert.Equal("提交新版報表", updated!.Title);
            Assert.Null(updated.UpcomingReminderSentAt);
            Assert.Null(updated.OverdueReminderSentAt);

            var pendingWithDueDates = await repository.ListPendingTasksWithDueDatesAsync();
            Assert.Single(pendingWithDueDates);
            Assert.Equal(created.Id, pendingWithDueDates[0].Id);
        });
    }

    [Fact]
    public async Task Repository_IsolatesTasksBetweenDirectAndSharedChats()
    {
        await WithRepositoryAsync(async repository =>
        {
            var directTask = await repository.AddTaskAsync(
                "user",
                "user-1",
                "私人待辦",
                null,
                null);

            var groupTask = await repository.AddTaskAsync(
                "group",
                "group-1",
                "群組待辦",
                null,
                null);

            var directTasks = await repository.ListTasksAsync("user", "user-1");
            var groupTasks = await repository.ListTasksAsync("group", "group-1");
            var unrelatedTasks = await repository.ListTasksAsync("room", "room-1");

            Assert.Single(directTasks);
            Assert.Equal(directTask.Id, directTasks[0].Id);
            Assert.Single(groupTasks);
            Assert.Equal(groupTask.Id, groupTasks[0].Id);
            Assert.Empty(unrelatedTasks);

            var wrongScopeCompletion = await repository.CompleteTaskAsync(groupTask.Id, "user", "user-1");
            Assert.Null(wrongScopeCompletion);
        });
    }

    [Fact]
    public async Task Repository_CanTrackChatMembersAssignmentsAndRoles()
    {
        await WithRepositoryAsync(async repository =>
        {
            var owner = await repository.UpsertChatMemberAsync("group", "group-1", "user-1", "Alice");
            var member = await repository.UpsertChatMemberAsync("group", "group-1", "user-2", "Bob");

            Assert.Equal("owner", owner.Role);
            Assert.Equal("member", member.Role);

            var created = await repository.AddTaskAsync(
                "group",
                "group-1",
                "整理會議記錄",
                null,
                null,
                owner.UserId,
                owner.DisplayName);

            var assigned = await repository.SetTaskAssigneeAsync(
                created.Id,
                "group",
                "group-1",
                member.UserId,
                member.DisplayName);

            Assert.NotNull(assigned);
            Assert.Equal("user-2", assigned!.AssignedToUserId);
            Assert.Equal("Bob", assigned.AssignedToDisplayName);
            Assert.Equal("user-1", assigned.CreatedByUserId);
            Assert.Equal("Alice", assigned.CreatedByDisplayName);

            var updatedRole = await repository.UpdateChatMemberRoleAsync("group", "group-1", "user-2", "admin");
            Assert.NotNull(updatedRole);
            Assert.Equal("admin", updatedRole!.Role);

            var members = await repository.ListChatMembersAsync("group", "group-1");
            Assert.Equal(2, members.Count);
            Assert.Equal("owner", members[0].Role);
            Assert.Equal("admin", members[1].Role);

            var cleared = await repository.SetTaskAssigneeAsync(created.Id, "group", "group-1", null, null);
            Assert.NotNull(cleared);
            Assert.Null(cleared!.AssignedToUserId);
            Assert.Null(cleared.AssignedToDisplayName);
        });
    }

    [Fact]
    public async Task Repository_MigratesLegacyUserScopedTasksToDirectChatScope()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"line-ai-assistant-legacy-{Guid.NewGuid():N}.db");

        try
        {
            await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                await connection.OpenAsync();

                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE Tasks (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        UserId TEXT NOT NULL,
                        Title TEXT NOT NULL,
                        Description TEXT NULL,
                        DueDate TEXT NULL,
                        IsCompleted INTEGER NOT NULL DEFAULT 0,
                        CreatedAt TEXT NOT NULL,
                        CompletedAt TEXT NULL
                    );

                    INSERT INTO Tasks (UserId, Title, Description, DueDate, IsCompleted, CreatedAt, CompletedAt)
                    VALUES ('user-legacy', '舊資料任務', NULL, NULL, 0, '2026-03-29T09:00:00.0000000+08:00', NULL);
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var repository = CreateRepository(databasePath);
            await repository.InitializeAsync();

            var tasks = await repository.ListTasksAsync("user", "user-legacy");

            Assert.Single(tasks);
            Assert.Equal("user", tasks[0].ChatType);
            Assert.Equal("user-legacy", tasks[0].ChatId);
            Assert.Equal("舊資料任務", tasks[0].Title);
        }
        finally
        {
            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
            }
        }
    }

    [Fact]
    public async Task Repository_DeduplicatesWebhookEvents()
    {
        await WithRepositoryAsync(async repository =>
        {
            var firstAttempt = await repository.TryRegisterWebhookEventAsync("event-1");
            var secondAttempt = await repository.TryRegisterWebhookEventAsync("event-1");

            Assert.True(firstAttempt);
            Assert.False(secondAttempt);
        });
    }

    private static async Task WithRepositoryAsync(Func<TaskRepository, Task> testAction)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"line-ai-assistant-{Guid.NewGuid():N}.db");

        try
        {
            var repository = CreateRepository(databasePath);

            await repository.InitializeAsync();
            await testAction(repository);
        }
        finally
        {
            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
            }
        }
    }

    private static TaskRepository CreateRepository(string databasePath)
    {
        return new TaskRepository(Microsoft.Extensions.Options.Options.Create(new TaskStorageOptions
        {
            ConnectionString = $"Data Source={databasePath}"
        }));
    }
}