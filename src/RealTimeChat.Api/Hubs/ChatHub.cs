using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Data;
using RealTimeChat.Api.Services;

namespace RealTimeChat.Api.Hubs;

/// <summary>
/// Real-time chat hub. Every connection joins one SignalR group per conversation the user belongs to.
/// All mutating methods re-check membership through the services, so a stale group subscription never grants access.
/// </summary>
[Authorize]
public sealed class ChatHub(
    IMessageService messages,
    IConversationService conversations,
    IPresenceTracker presence,
    ChatDbContext db,
    TimeProvider clock,
    ILogger<ChatHub> logger) : Hub<IChatClient>
{
    public const string Path = "/hubs/chat";

    public static string GroupName(Guid conversationId) => $"conv:{conversationId}";

    private Guid CurrentUserId => Context.User.GetUserId();
    private string CurrentUsername => Context.User?.Identity?.Name ?? "unknown";

    public override async Task OnConnectedAsync()
    {
        var userId = CurrentUserId;
        foreach (var conversationId in await conversations.GetConversationIdsAsync(userId))
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(conversationId));

        if (presence.UserConnected(userId, Context.ConnectionId))
        {
            logger.LogInformation("User {UserId} is online", userId);
            await NotifyContactsAsync(userId, c => c.UserOnline(new PresenceDto(userId, clock.GetUtcNow())));
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = CurrentUserId;
        if (presence.UserDisconnected(userId, Context.ConnectionId))
        {
            var now = clock.GetUtcNow();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user is not null)
            {
                user.LastSeenAt = now;
                await db.SaveChangesAsync();
            }

            logger.LogInformation("User {UserId} is offline", userId);
            await NotifyContactsAsync(userId, c => c.UserOffline(new PresenceDto(userId, now)));
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<MessageDto> SendMessage(Guid conversationId, string content)
    {
        var message = await messages.SendAsync(CurrentUserId, conversationId, content, Context.ConnectionAborted);
        await Clients.Group(GroupName(conversationId)).MessageReceived(message);
        return message;
    }

    public async Task<MessageDto> EditMessage(long messageId, string content)
    {
        var message = await messages.EditAsync(CurrentUserId, messageId, content, Context.ConnectionAborted);
        await Clients.Group(GroupName(message.ConversationId)).MessageEdited(message);
        return message;
    }

    public async Task DeleteMessage(long messageId)
    {
        var message = await messages.DeleteAsync(CurrentUserId, messageId, Context.ConnectionAborted);
        await Clients.Group(GroupName(message.ConversationId))
            .MessageDeleted(new MessageDeletedDto(message.ConversationId, message.Id));
    }

    public Task StartTyping(Guid conversationId) => BroadcastTypingAsync(conversationId, true);

    public Task StopTyping(Guid conversationId) => BroadcastTypingAsync(conversationId, false);

    public async Task MarkAsRead(Guid conversationId, long messageId)
    {
        var receipt = await messages.MarkAsReadAsync(CurrentUserId, conversationId, messageId, Context.ConnectionAborted);
        if (receipt is not null)
            await Clients.Group(GroupName(conversationId)).ReadReceipt(receipt);
    }

    private async Task BroadcastTypingAsync(Guid conversationId, bool isTyping)
    {
        var userId = CurrentUserId;
        await conversations.EnsureMemberAsync(userId, conversationId, Context.ConnectionAborted);
        await Clients.OthersInGroup(GroupName(conversationId))
            .UserTyping(new TypingDto(conversationId, userId, CurrentUsername, isTyping));
    }

    private async Task NotifyContactsAsync(Guid userId, Func<IChatClient, Task> send)
    {
        var contacts = await conversations.GetContactIdsAsync(userId);
        if (contacts.Count == 0) return;
        await send(Clients.Users(contacts.Select(c => c.ToString()).ToList()));
    }
}
