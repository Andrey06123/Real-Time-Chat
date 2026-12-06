using Microsoft.AspNetCore.SignalR;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Services;

namespace RealTimeChat.Api.Hubs;

/// <summary>Pushes membership changes made through REST endpoints to connected clients.</summary>
public interface IChatNotifier
{
    Task MembersAddedAsync(Guid conversationId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);
    Task MemberRemovedAsync(Guid conversationId, Guid userId, CancellationToken ct = default);
}

public sealed class ChatNotifier(IHubContext<ChatHub, IChatClient> hub, IPresenceTracker presence) : IChatNotifier
{
    public async Task MembersAddedAsync(Guid conversationId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        if (userIds.Count == 0) return;
        var group = ChatHub.GroupName(conversationId);

        foreach (var userId in userIds)
        {
            foreach (var connectionId in presence.GetConnections(userId))
                await hub.Groups.AddToGroupAsync(connectionId, group, ct);
        }

        await hub.Clients.Users(userIds.Select(u => u.ToString()).ToList()).ConversationAdded(conversationId);
        foreach (var userId in userIds)
            await hub.Clients.Group(group).MemberJoined(new MemberChangedDto(conversationId, userId));
    }

    public async Task MemberRemovedAsync(Guid conversationId, Guid userId, CancellationToken ct = default)
    {
        var group = ChatHub.GroupName(conversationId);
        foreach (var connectionId in presence.GetConnections(userId))
            await hub.Groups.RemoveFromGroupAsync(connectionId, group, ct);

        await hub.Clients.User(userId.ToString()).ConversationRemoved(conversationId);
        await hub.Clients.Group(group).MemberLeft(new MemberChangedDto(conversationId, userId));
    }
}
