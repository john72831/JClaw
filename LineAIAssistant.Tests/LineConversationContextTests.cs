using LineAIAssistant.Models;

namespace LineAIAssistant.Tests;

public sealed class LineConversationContextTests
{
    [Fact]
    public void Create_ReturnsDirectChatContext_ForUserSource()
    {
        var context = LineConversationContext.Create(new LineWebhookSource
        {
            Type = "user",
            UserId = "user-1"
        });

        Assert.NotNull(context);
        Assert.Equal("user", context!.SourceType);
        Assert.Equal("user-1", context.ConversationId);
        Assert.True(context.SupportsLoadingAnimation);
        Assert.False(context.IsSharedChat);
        Assert.Equal("user:user-1", context.SessionKey);
    }

    [Fact]
    public void Create_ReturnsSharedChatContext_ForGroupSource()
    {
        var context = LineConversationContext.Create(new LineWebhookSource
        {
            Type = "group",
            GroupId = "group-1",
            UserId = "user-2"
        });

        Assert.NotNull(context);
        Assert.Equal("group", context!.SourceType);
        Assert.Equal("group-1", context.ConversationId);
        Assert.True(context.IsSharedChat);
        Assert.False(context.SupportsLoadingAnimation);
        Assert.Equal("user-2", context.ActorUserId);
    }

    [Fact]
    public void Create_ReturnsNull_WhenRequiredSourceIdIsMissing()
    {
        var context = LineConversationContext.Create(new LineWebhookSource
        {
            Type = "room"
        });

        Assert.Null(context);
    }
}