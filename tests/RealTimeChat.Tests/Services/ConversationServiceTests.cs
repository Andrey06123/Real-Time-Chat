using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Domain;
using RealTimeChat.Tests.Infrastructure;

namespace RealTimeChat.Tests.Services;

public class ConversationServiceTests : IDisposable
{
    private readonly TestFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task CreateRoom_makes_creator_admin_and_adds_existing_invitees()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");

        var summary = await _f.Conversations.CreateRoomAsync(alice.Id,
            new CreateRoomRequest("  design  ", ConversationType.PrivateRoom, [bob.Id, Guid.NewGuid(), alice.Id]));

        Assert.Equal("design", summary.Name);
        Assert.Equal(MemberRole.Admin, summary.MyRole);
        Assert.Equal(2, summary.MemberCount);
        var members = await _f.Db.ConversationMembers.Where(m => m.ConversationId == summary.Id).ToListAsync();
        Assert.Equal(MemberRole.Member, members.Single(m => m.UserId == bob.Id).Role);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateRoom_requires_a_name(string name)
    {
        var alice = await _f.AddUserAsync("alice");
        await Assert.ThrowsAsync<ValidationException>(() =>
            _f.Conversations.CreateRoomAsync(alice.Id, new CreateRoomRequest(name, ConversationType.PublicRoom, null)));
    }

    [Fact]
    public async Task CreateRoom_rejects_direct_type()
    {
        var alice = await _f.AddUserAsync("alice");
        await Assert.ThrowsAsync<ValidationException>(() =>
            _f.Conversations.CreateRoomAsync(alice.Id, new CreateRoomRequest("dm", ConversationType.Direct, null)));
    }

    [Fact]
    public async Task Direct_conversation_is_created_once_and_reused_from_either_side()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");

        var (first, created1) = await _f.Conversations.GetOrCreateDirectAsync(alice.Id, bob.Id);
        var (second, created2) = await _f.Conversations.GetOrCreateDirectAsync(bob.Id, alice.Id);

        Assert.True(created1);
        Assert.False(created2);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("bob", first.Name);   // named after the other participant
        Assert.Equal("alice", second.Name);
        Assert.Equal(bob.Id, first.OtherUserId);
    }

    [Fact]
    public async Task Direct_conversation_with_self_or_unknown_user_fails()
    {
        var alice = await _f.AddUserAsync("alice");

        await Assert.ThrowsAsync<ValidationException>(() => _f.Conversations.GetOrCreateDirectAsync(alice.Id, alice.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Conversations.GetOrCreateDirectAsync(alice.Id, Guid.NewGuid()));
    }

    [Fact]
    public async Task Join_public_room_adds_member_and_marks_history_as_read()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var room = await _f.AddRoomAsync(ConversationType.PublicRoom, alice);
        var msg = await _f.Messages.SendAsync(alice.Id, room.Id, "hello");

        await _f.Conversations.JoinAsync(bob.Id, room.Id);

        var summary = await _f.Conversations.GetSummaryAsync(bob.Id, room.Id);
        Assert.Equal(MemberRole.Member, summary.MyRole);
        Assert.Equal(0, summary.UnreadCount);
        Assert.Equal(msg.Id, summary.LastReadMessageId);
    }

    [Fact]
    public async Task Join_private_room_is_forbidden_and_double_join_conflicts()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var priv = await _f.AddRoomAsync(ConversationType.PrivateRoom, alice);
        var pub = await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob);

        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Conversations.JoinAsync(bob.Id, priv.Id));
        await Assert.ThrowsAsync<ConflictException>(() => _f.Conversations.JoinAsync(bob.Id, pub.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Conversations.JoinAsync(bob.Id, Guid.NewGuid()));
    }

    [Fact]
    public async Task Leave_by_last_admin_promotes_longest_standing_member()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var carol = await _f.AddUserAsync("carol");
        var room = await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob);
        _f.Clock.Advance(TimeSpan.FromMinutes(5));
        await _f.Conversations.JoinAsync(carol.Id, room.Id);

        await _f.Conversations.LeaveAsync(alice.Id, room.Id);

        var members = await _f.Db.ConversationMembers.Where(m => m.ConversationId == room.Id).ToListAsync();
        Assert.DoesNotContain(members, m => m.UserId == alice.Id);
        Assert.Equal(MemberRole.Admin, members.Single(m => m.UserId == bob.Id).Role);
        Assert.Equal(MemberRole.Member, members.Single(m => m.UserId == carol.Id).Role);
    }

    [Fact]
    public async Task Leaving_an_empty_private_room_deletes_it_but_public_rooms_remain()
    {
        var alice = await _f.AddUserAsync("alice");
        var priv = await _f.AddRoomAsync(ConversationType.PrivateRoom, alice);
        var pub = await _f.AddRoomAsync(ConversationType.PublicRoom, alice);

        await _f.Conversations.LeaveAsync(alice.Id, priv.Id);
        await _f.Conversations.LeaveAsync(alice.Id, pub.Id);

        Assert.False(await _f.Db.Conversations.AnyAsync(c => c.Id == priv.Id));
        Assert.True(await _f.Db.Conversations.AnyAsync(c => c.Id == pub.Id));
    }

    [Fact]
    public async Task Leaving_a_direct_conversation_is_not_allowed()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var (dm, _) = await _f.Conversations.GetOrCreateDirectAsync(alice.Id, bob.Id);

        await Assert.ThrowsAsync<ValidationException>(() => _f.Conversations.LeaveAsync(alice.Id, dm.Id));
    }

    [Fact]
    public async Task Invite_to_private_room_requires_admin()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var carol = await _f.AddUserAsync("carol");
        var room = await _f.AddRoomAsync(ConversationType.PrivateRoom, alice, bob);

        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Conversations.InviteAsync(bob.Id, room.Id, [carol.Id]));

        var added = await _f.Conversations.InviteAsync(alice.Id, room.Id, [carol.Id, bob.Id]);
        Assert.Equal([carol.Id], added);
    }

    [Fact]
    public async Task Any_member_can_invite_to_public_room_but_outsiders_cannot()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var carol = await _f.AddUserAsync("carol");
        var dave = await _f.AddUserAsync("dave");
        var room = await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob);

        Assert.Equal([carol.Id], await _f.Conversations.InviteAsync(bob.Id, room.Id, [carol.Id]));
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Conversations.InviteAsync(dave.Id, room.Id, [dave.Id, alice.Id]));
    }

    [Fact]
    public async Task RemoveMember_is_admin_only()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var carol = await _f.AddUserAsync("carol");
        var room = await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob, carol);

        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Conversations.RemoveMemberAsync(bob.Id, room.Id, carol.Id));
        await Assert.ThrowsAsync<ValidationException>(() => _f.Conversations.RemoveMemberAsync(alice.Id, room.Id, alice.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Conversations.RemoveMemberAsync(alice.Id, room.Id, Guid.NewGuid()));

        await _f.Conversations.RemoveMemberAsync(alice.Id, room.Id, carol.Id);
        Assert.False(await _f.Db.ConversationMembers.AnyAsync(m => m.ConversationId == room.Id && m.UserId == carol.Id));
    }

    [Fact]
    public async Task GetForUser_returns_last_message_and_unread_count_ordered_by_activity()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var quiet = await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob);
        var busy = await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob);

        _f.Clock.Advance(TimeSpan.FromMinutes(1));
        await _f.Messages.SendAsync(bob.Id, busy.Id, "one");
        _f.Clock.Advance(TimeSpan.FromMinutes(1));
        await _f.Messages.SendAsync(bob.Id, busy.Id, "two");
        _f.Clock.Advance(TimeSpan.FromMinutes(1));
        var mine = await _f.Messages.SendAsync(alice.Id, busy.Id, "mine doesn't count");
        _f.Clock.Advance(TimeSpan.FromMinutes(1));
        var last = await _f.Messages.SendAsync(bob.Id, busy.Id, "three");

        var list = await _f.Conversations.GetForUserAsync(alice.Id);

        Assert.Equal([busy.Id, quiet.Id], list.Select(c => c.Id));
        Assert.Equal(last.Id, list[0].LastMessage!.Id);
        Assert.Equal(1, list[0].UnreadCount); // alice's own send marks earlier messages as read
        Assert.Equal(0, list[1].UnreadCount);
        Assert.Null(list[1].LastMessage);
        Assert.True(mine.Id < last.Id);
    }

    [Fact]
    public async Task GetDetail_requires_membership_and_reports_presence()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var eve = await _f.AddUserAsync("eve");
        var room = await _f.AddRoomAsync(ConversationType.PrivateRoom, alice, bob);
        _f.Presence.UserConnected(bob.Id, "conn-1");

        var detail = await _f.Conversations.GetDetailAsync(alice.Id, room.Id);

        Assert.Equal(2, detail.Members.Count);
        Assert.True(detail.Members.Single(m => m.UserId == bob.Id).IsOnline);
        Assert.False(detail.Members.Single(m => m.UserId == alice.Id).IsOnline);
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Conversations.GetDetailAsync(eve.Id, room.Id));
    }

    [Fact]
    public async Task GetPublicRooms_lists_only_public_rooms_with_membership_flag()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var pub = await _f.AddRoomAsync(ConversationType.PublicRoom, alice);
        await _f.AddRoomAsync(ConversationType.PrivateRoom, alice);

        var rooms = await _f.Conversations.GetPublicRoomsAsync(bob.Id);

        var room = Assert.Single(rooms);
        Assert.Equal(pub.Id, room.Id);
        Assert.False(room.IsMember);
        Assert.Equal(1, room.MemberCount);
    }

    [Fact]
    public async Task GetContactIds_returns_distinct_people_sharing_any_conversation()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var carol = await _f.AddUserAsync("carol");
        await _f.AddUserAsync("stranger");
        await _f.AddRoomAsync(ConversationType.PublicRoom, alice, bob);
        await _f.AddRoomAsync(ConversationType.PrivateRoom, alice, bob, carol);

        var contacts = await _f.Conversations.GetContactIdsAsync(alice.Id);

        Assert.Equal(new[] { bob.Id, carol.Id }.OrderBy(x => x), contacts.OrderBy(x => x));
    }
}
