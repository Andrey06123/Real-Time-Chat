using RealTimeChat.Api.Common;
using RealTimeChat.Api.Domain;
using RealTimeChat.Api.Services;
using RealTimeChat.Tests.Infrastructure;

namespace RealTimeChat.Tests.Services;

public class MessageServiceTests : IDisposable
{
    private readonly TestFixture _f = new();
    public void Dispose() => _f.Dispose();

    private async Task<(User Alice, User Bob, User Eve, Conversation Room)> SetupAsync()
    {
        var alice = await _f.AddUserAsync("alice");
        var bob = await _f.AddUserAsync("bob");
        var eve = await _f.AddUserAsync("eve");
        var room = await _f.AddRoomAsync(ConversationType.PrivateRoom, alice, bob);
        return (alice, bob, eve, room);
    }

    [Fact]
    public async Task Send_trims_content_and_advances_sender_read_pointer()
    {
        var (alice, _, _, room) = await SetupAsync();

        var msg = await _f.Messages.SendAsync(alice.Id, room.Id, "  hi there  ");

        Assert.Equal("hi there", msg.Content);
        Assert.Equal("alice", msg.SenderUsername);
        var summary = await _f.Conversations.GetSummaryAsync(alice.Id, room.Id);
        Assert.Equal(msg.Id, summary.LastReadMessageId);
    }

    [Fact]
    public async Task Send_by_non_member_is_forbidden()
    {
        var (_, _, eve, room) = await SetupAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Messages.SendAsync(eve.Id, room.Id, "let me in"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    public async Task Send_rejects_empty_content(string content)
    {
        var (alice, _, _, room) = await SetupAsync();
        await Assert.ThrowsAsync<ValidationException>(() => _f.Messages.SendAsync(alice.Id, room.Id, content));
    }

    [Fact]
    public async Task Send_rejects_content_over_limit()
    {
        var (alice, _, _, room) = await SetupAsync();
        await Assert.ThrowsAsync<ValidationException>(() =>
            _f.Messages.SendAsync(alice.Id, room.Id, new string('x', MessageService.MaxContentLength + 1)));
    }

    [Fact]
    public async Task GetPage_paginates_backwards_with_cursor_and_returns_oldest_first()
    {
        var (alice, bob, _, room) = await SetupAsync();
        for (var i = 1; i <= 7; i++)
        {
            _f.Clock.Advance(TimeSpan.FromSeconds(10));
            await _f.Messages.SendAsync(i % 2 == 0 ? alice.Id : bob.Id, room.Id, $"m{i}");
        }

        var page1 = await _f.Messages.GetPageAsync(alice.Id, room.Id, null, 3);
        Assert.Equal(["m5", "m6", "m7"], page1.Items.Select(m => m.Content));
        Assert.True(page1.HasMore);
        Assert.Equal(page1.Items[0].Id, page1.NextCursor);

        var page2 = await _f.Messages.GetPageAsync(alice.Id, room.Id, page1.NextCursor, 3);
        Assert.Equal(["m2", "m3", "m4"], page2.Items.Select(m => m.Content));
        Assert.True(page2.HasMore);

        var page3 = await _f.Messages.GetPageAsync(alice.Id, room.Id, page2.NextCursor, 3);
        Assert.Equal(["m1"], page3.Items.Select(m => m.Content));
        Assert.False(page3.HasMore);
        Assert.Null(page3.NextCursor);
    }

    [Fact]
    public async Task GetPage_breaks_timestamp_ties_by_id()
    {
        var (alice, _, _, room) = await SetupAsync();
        for (var i = 1; i <= 4; i++) await _f.Messages.SendAsync(alice.Id, room.Id, $"m{i}"); // same timestamp

        var page1 = await _f.Messages.GetPageAsync(alice.Id, room.Id, null, 2);
        var page2 = await _f.Messages.GetPageAsync(alice.Id, room.Id, page1.NextCursor, 2);

        Assert.Equal(["m3", "m4"], page1.Items.Select(m => m.Content));
        Assert.Equal(["m1", "m2"], page2.Items.Select(m => m.Content));
    }

    [Fact]
    public async Task GetPage_rejects_cursor_from_another_conversation_and_non_members()
    {
        var (alice, bob, eve, room) = await SetupAsync();
        var other = await _f.AddRoomAsync(ConversationType.PublicRoom, alice);
        var foreign = await _f.Messages.SendAsync(alice.Id, other.Id, "elsewhere");

        await Assert.ThrowsAsync<ValidationException>(() => _f.Messages.GetPageAsync(bob.Id, room.Id, foreign.Id, 10));
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Messages.GetPageAsync(eve.Id, room.Id, null, 10));
    }

    [Fact]
    public async Task GetPage_clamps_limit()
    {
        var (alice, _, _, room) = await SetupAsync();
        for (var i = 0; i < MessageService.MaxPageSize + 5; i++) await _f.Messages.SendAsync(alice.Id, room.Id, $"m{i}");

        var page = await _f.Messages.GetPageAsync(alice.Id, room.Id, null, 10_000);
        Assert.Equal(MessageService.MaxPageSize, page.Items.Count);

        var defaultPage = await _f.Messages.GetPageAsync(alice.Id, room.Id, null, 0);
        Assert.Equal(MessageService.DefaultPageSize, defaultPage.Items.Count);
    }

    [Fact]
    public async Task Edit_updates_own_message_and_sets_edited_timestamp()
    {
        var (alice, _, _, room) = await SetupAsync();
        var msg = await _f.Messages.SendAsync(alice.Id, room.Id, "typo");
        _f.Clock.Advance(TimeSpan.FromMinutes(1));

        var edited = await _f.Messages.EditAsync(alice.Id, msg.Id, "fixed");

        Assert.Equal("fixed", edited.Content);
        Assert.Equal(_f.Clock.GetUtcNow(), edited.EditedAt);
    }

    [Fact]
    public async Task Edit_or_delete_of_someone_elses_message_is_forbidden()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var msg = await _f.Messages.SendAsync(alice.Id, room.Id, "mine");

        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Messages.EditAsync(bob.Id, msg.Id, "hacked"));
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Messages.DeleteAsync(bob.Id, msg.Id));
    }

    [Fact]
    public async Task Delete_is_soft_hides_content_and_blocks_further_edits()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var msg = await _f.Messages.SendAsync(alice.Id, room.Id, "secret");

        var deleted = await _f.Messages.DeleteAsync(alice.Id, msg.Id);

        Assert.True(deleted.IsDeleted);
        Assert.Equal(string.Empty, deleted.Content);
        var page = await _f.Messages.GetPageAsync(bob.Id, room.Id, null, 10);
        Assert.True(Assert.Single(page.Items).IsDeleted);
        Assert.Equal(string.Empty, page.Items[0].Content);
        await Assert.ThrowsAsync<ValidationException>(() => _f.Messages.EditAsync(alice.Id, msg.Id, "again"));
    }

    [Fact]
    public async Task Deleted_messages_do_not_count_as_unread()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var msg = await _f.Messages.SendAsync(bob.Id, room.Id, "oops");
        Assert.Equal(1, (await _f.Conversations.GetSummaryAsync(alice.Id, room.Id)).UnreadCount);

        await _f.Messages.DeleteAsync(bob.Id, msg.Id);

        Assert.Equal(0, (await _f.Conversations.GetSummaryAsync(alice.Id, room.Id)).UnreadCount);
    }

    [Fact]
    public async Task MarkAsRead_moves_pointer_forward_only()
    {
        var (alice, bob, _, room) = await SetupAsync();
        var m1 = await _f.Messages.SendAsync(bob.Id, room.Id, "one");
        var m2 = await _f.Messages.SendAsync(bob.Id, room.Id, "two");

        var receipt = await _f.Messages.MarkAsReadAsync(alice.Id, room.Id, m2.Id);
        Assert.NotNull(receipt);
        Assert.Equal(m2.Id, receipt!.MessageId);
        Assert.Equal(0, (await _f.Conversations.GetSummaryAsync(alice.Id, room.Id)).UnreadCount);

        Assert.Null(await _f.Messages.MarkAsReadAsync(alice.Id, room.Id, m1.Id));
        Assert.Equal(m2.Id, (await _f.Conversations.GetSummaryAsync(alice.Id, room.Id)).LastReadMessageId);
    }

    [Fact]
    public async Task MarkAsRead_rejects_message_from_other_conversation()
    {
        var (alice, _, _, room) = await SetupAsync();
        var other = await _f.AddRoomAsync(ConversationType.PublicRoom, alice);
        var foreign = await _f.Messages.SendAsync(alice.Id, other.Id, "x");

        await Assert.ThrowsAsync<NotFoundException>(() => _f.Messages.MarkAsReadAsync(alice.Id, room.Id, foreign.Id));
    }

    [Fact]
    public async Task Search_is_case_insensitive_excludes_deleted_and_requires_membership()
    {
        var (alice, bob, eve, room) = await SetupAsync();
        await _f.Messages.SendAsync(alice.Id, room.Id, "Deploy on Friday");
        var gone = await _f.Messages.SendAsync(bob.Id, room.Id, "deploy rollback plan");
        await _f.Messages.SendAsync(bob.Id, room.Id, "lunch?");
        await _f.Messages.DeleteAsync(bob.Id, gone.Id);

        var results = await _f.Messages.SearchAsync(alice.Id, room.Id, "DEPLOY");

        Assert.Equal("Deploy on Friday", Assert.Single(results).Content);
        Assert.Empty(await _f.Messages.SearchAsync(alice.Id, room.Id, "   "));
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Messages.SearchAsync(eve.Id, room.Id, "deploy"));
    }
}
