using RealTimeChat.Api.Services;

namespace RealTimeChat.Tests.Services;

public class PresenceTrackerTests
{
    private readonly PresenceTracker _tracker = new();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public void First_connection_reports_user_came_online()
    {
        Assert.True(_tracker.UserConnected(_user, "c1"));
        Assert.True(_tracker.IsOnline(_user));
    }

    [Fact]
    public void Additional_tabs_do_not_report_online_again()
    {
        _tracker.UserConnected(_user, "c1");

        Assert.False(_tracker.UserConnected(_user, "c2"));
        Assert.Equal(2, _tracker.GetConnections(_user).Count);
    }

    [Fact]
    public void User_stays_online_until_last_tab_disconnects()
    {
        _tracker.UserConnected(_user, "c1");
        _tracker.UserConnected(_user, "c2");

        Assert.False(_tracker.UserDisconnected(_user, "c1"));
        Assert.True(_tracker.IsOnline(_user));

        Assert.True(_tracker.UserDisconnected(_user, "c2"));
        Assert.False(_tracker.IsOnline(_user));
        Assert.Empty(_tracker.GetConnections(_user));
    }

    [Fact]
    public void Disconnecting_unknown_connection_is_a_no_op()
    {
        _tracker.UserConnected(_user, "c1");

        Assert.False(_tracker.UserDisconnected(_user, "nope"));
        Assert.False(_tracker.UserDisconnected(Guid.NewGuid(), "c1"));
        Assert.True(_tracker.IsOnline(_user));
    }

    [Fact]
    public async Task Concurrent_connects_and_disconnects_are_consistent()
    {
        var users = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();

        await Task.WhenAll(users.SelectMany(u => Enumerable.Range(0, 10)
            .Select(i => Task.Run(() => _tracker.UserConnected(u, $"{u}-{i}")))));
        Assert.Equal(users.Length, _tracker.GetOnlineUsers().Count);

        await Task.WhenAll(users.SelectMany(u => Enumerable.Range(0, 10)
            .Select(i => Task.Run(() => _tracker.UserDisconnected(u, $"{u}-{i}")))));
        Assert.Empty(_tracker.GetOnlineUsers());
    }
}
