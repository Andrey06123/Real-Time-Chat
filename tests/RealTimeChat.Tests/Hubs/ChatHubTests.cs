using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Domain;
using RealTimeChat.Api.Hubs;
using RealTimeChat.Tests.Infrastructure;

namespace RealTimeChat.Tests.Hubs;

public class ChatHubTests : IDisposable
{
    private readonly TestFixture _f = new();
    private readonly Mock<IHubCallerClients<IChatClient>> _clients = new();
    private readonly Mock<IGroupManager> _groups = new();
    private readonly Mock<IChatClient> _groupClient = new();
    private readonly Mock<IChatClient> _othersClient = new();
    private readonly Mock<IChatClient> _usersClient = new();

    public ChatHubTests()
    {
        _clients.Setup(c => c.Group(It.IsAny<string>())).Returns(_groupClient.Object);
        _clients.Setup(c => c.OthersInGroup(It.IsAny<string>())).Returns(_othersClient.Object);
        _clients.Setup(c => c.Users(It.IsAny<IReadOnlyList<string>>())).Returns(_usersClient.Object);
    }

    public void Dispose() => _f.Dispose();

    private ChatHub CreateHub(User user, string connectionId = "conn-1")
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username)
        ], "Test", ClaimTypes.Name, ClaimTypes.Role);

        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.User).Returns(new ClaimsPrincipal(identity));
        context.SetupGet(c => c.ConnectionId).Returns(connectionId);
        context.SetupGet(c => c.ConnectionAborted).Returns(CancellationToken.None);

        return new ChatHub(_f.Messages, _f.Conversations, _f.Presence, _f.Db, _f.Clock, NullLogger<ChatHub>.Instance)
        {
            Context = context.Object,
            Clients = _clients.Object,
            Groups = _groups.Object
        };
    }

    private async Task<(User Alice, User Bob, User Eve, Conversation Room)> SetupAsync()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var eve = await _f.AddUserAsync("eve");
        var room = await _f.AddRoomAsync(ConversationType.PrivateRoom, alice, bob);
        return (alice, bob, eve, room);
    }

    // ---------- Authorization ----------

    [Fact]
    public void Hub_requires_authenticated_users()
    {
        Assert.NotNull(typeof(ChatHub).GetCustomAttribute<AuthorizeAttribute>());
    }

    [Fact]
    public async Task SendMessage_by_non_member_is_rejected_and_nothing_is_broadcast()
    {
        var (_, _, eve, room) = await SetupAsync();
        var hub = CreateHub(eve);

        await Assert.ThrowsAsync<ForbiddenException>(() => hub.SendMessage(room.Id, "intrusion"));

        _clients.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
        Assert.Empty(_f.Db.Messages);
    }

    [Fact]
    public async Task SendMessage_by_member_is_persisted_and_broadcast_to_conversation_group()
    {
        var (alice, _, _, room) = await SetupAsync();
        var hub = CreateHub(alice);

        var message = await hub.SendMessage(room.Id, "hello team");

        Assert.Equal("hello team", message.Content);
        _clients.Verify(c => c.Group(ChatHub.GroupName(room.Id)), Times.Once);
        _groupClient.Verify(c => c.MessageReceived(It.Is<MessageDto>(m => m.Id == message.Id)), Times.Once);
    }

    [Fact]
    public async Task EditMessage_of_another_users_message_is_rejected()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var original = await CreateHub(alice).SendMessage(room.Id, "original");
        _groupClient.Invocations.Clear();

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateHub(bob).EditMessage(original.Id, "tampered"));

        _groupClient.Verify(c => c.MessageEdited(It.IsAny<MessageDto>()), Times.Never);
    }

    [Fact]
    public async Task DeleteMessage_of_another_users_message_is_rejected()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var original = await CreateHub(alice).SendMessage(room.Id, "keep me");

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateHub(bob).DeleteMessage(original.Id));

        _groupClient.Verify(c => c.MessageDeleted(It.IsAny<MessageDeletedDto>()), Times.Never);
    }

    [Fact]
    public async Task Former_member_cannot_edit_their_old_messages()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var mine = await CreateHub(bob).SendMessage(room.Id, "before I left");
        await _f.Conversations.RemoveMemberAsync(alice.Id, room.Id, bob.Id);

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateHub(bob).EditMessage(mine.Id, "after"));
    }

    [Fact]
    public async Task EditMessage_and_DeleteMessage_by_author_broadcast_updates()
    {
        var (alice, _, _, room) = await SetupAsync();
        var hub = CreateHub(alice);
        var original = await hub.SendMessage(room.Id, "draft");

        await hub.EditMessage(original.Id, "final");
        await hub.DeleteMessage(original.Id);

        _groupClient.Verify(c => c.MessageEdited(It.Is<MessageDto>(m => m.Content == "final")), Times.Once);
        _groupClient.Verify(c => c.MessageDeleted(new MessageDeletedDto(room.Id, original.Id)), Times.Once);
    }

    [Fact]
    public async Task Typing_by_non_member_is_rejected()
    {
        var (_, _, eve, room) = await SetupAsync();

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateHub(eve).StartTyping(room.Id));

        _othersClient.Verify(c => c.UserTyping(It.IsAny<TypingDto>()), Times.Never);
    }

    [Fact]
    public async Task Typing_by_member_is_sent_to_others_in_group()
    {
        var (alice, _, _, room) = await SetupAsync();
        var hub = CreateHub(alice);

        await hub.StartTyping(room.Id);
        await hub.StopTyping(room.Id);

        _clients.Verify(c => c.OthersInGroup(ChatHub.GroupName(room.Id)), Times.Exactly(2));
        _othersClient.Verify(c => c.UserTyping(new TypingDto(room.Id, alice.Id, "alice", true)), Times.Once);
        _othersClient.Verify(c => c.UserTyping(new TypingDto(room.Id, alice.Id, "alice", false)), Times.Once);
    }

    [Fact]
    public async Task MarkAsRead_by_non_member_is_rejected()
    {
        var (alice, _, eve, room) = await SetupAsync();
        var msg = await CreateHub(alice).SendMessage(room.Id, "hi");

        await Assert.ThrowsAsync<ForbiddenException>(() => CreateHub(eve).MarkAsRead(room.Id, msg.Id));
    }

    [Fact]
    public async Task MarkAsRead_broadcasts_receipt_only_when_pointer_advances()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var msg = await CreateHub(alice).SendMessage(room.Id, "hi");
        var hub = CreateHub(bob);

        await hub.MarkAsRead(room.Id, msg.Id);
        await hub.MarkAsRead(room.Id, msg.Id);

        _groupClient.Verify(c => c.ReadReceipt(It.Is<ReadReceiptDto>(r => r.UserId == bob.Id && r.MessageId == msg.Id)), Times.Once);
    }

    // ---------- Connection lifecycle & presence ----------

    [Fact]
    public async Task OnConnected_subscribes_to_member_conversations_only_and_announces_presence()
    {
        var (alice, _, _, room) = await SetupAsync();
        var otherRoom = await _f.AddRoomAsync(ConversationType.PublicRoom, await _f.AddUserAsync("zed"));

        await CreateHub(alice).OnConnectedAsync();

        _groups.Verify(g => g.AddToGroupAsync("conn-1", ChatHub.GroupName(room.Id), It.IsAny<CancellationToken>()), Times.Once);
        _groups.Verify(g => g.AddToGroupAsync("conn-1", ChatHub.GroupName(otherRoom.Id), It.IsAny<CancellationToken>()), Times.Never);
        Assert.True(_f.Presence.IsOnline(alice.Id));
        _usersClient.Verify(c => c.UserOnline(It.Is<PresenceDto>(p => p.UserId == alice.Id)), Times.Once);
    }

    [Fact]
    public async Task Second_tab_does_not_reannounce_and_offline_is_sent_after_last_tab_closes()
    {
        var (alice, _, _, _) = await SetupAsync();
        var tab1 = CreateHub(alice, "tab-1");
        var tab2 = CreateHub(alice, "tab-2");

        await tab1.OnConnectedAsync();
        await tab2.OnConnectedAsync();
        _usersClient.Verify(c => c.UserOnline(It.IsAny<PresenceDto>()), Times.Once);

        _f.Clock.Advance(TimeSpan.FromMinutes(10));
        await tab1.OnDisconnectedAsync(null);
        _usersClient.Verify(c => c.UserOffline(It.IsAny<PresenceDto>()), Times.Never);
        Assert.True(_f.Presence.IsOnline(alice.Id));

        await tab2.OnDisconnectedAsync(null);
        _usersClient.Verify(c => c.UserOffline(It.Is<PresenceDto>(p => p.UserId == alice.Id)), Times.Once);
        Assert.False(_f.Presence.IsOnline(alice.Id));
        Assert.Equal(_f.Clock.GetUtcNow(), (await _f.Db.Users.FindAsync(alice.Id))!.LastSeenAt);
    }

    // ---------- Error translation ----------

    [Fact]
    public async Task Filter_translates_app_exceptions_into_hub_exceptions()
    {
        var filter = new AppExceptionHubFilter();
        var context = new HubInvocationContext(Mock.Of<HubCallerContext>(), Mock.Of<IServiceProvider>(),
            Mock.Of<Hub>(), typeof(ChatHub).GetMethod(nameof(ChatHub.SendMessage))!, []);

        var ex = await Assert.ThrowsAsync<HubException>(async () =>
            await filter.InvokeMethodAsync(context, _ => throw new ForbiddenException("You are not a member of this conversation.")));

        Assert.Equal("You are not a member of this conversation.", ex.Message);
    }

    [Fact]
    public async Task Filter_does_not_leak_unexpected_exceptions_as_hub_exceptions()
    {
        var filter = new AppExceptionHubFilter();
        var context = new HubInvocationContext(Mock.Of<HubCallerContext>(), Mock.Of<IServiceProvider>(),
            Mock.Of<Hub>(), typeof(ChatHub).GetMethod(nameof(ChatHub.SendMessage))!, []);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await filter.InvokeMethodAsync(context, _ => throw new InvalidOperationException("db password is hunter2")));
    }
}
