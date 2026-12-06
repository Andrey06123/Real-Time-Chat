using RealTimeChat.Api.Common;
using RealTimeChat.Tests.Infrastructure;

namespace RealTimeChat.Tests.Services;

public class UserServiceTests : IDisposable
{
    private readonly TestFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task Search_matches_substring_excludes_self_and_reports_presence()
    {
        var alice = await _f.AddUserAsync("alice");
        var alina = await _f.AddUserAsync("Alina");
        await _f.AddUserAsync("bob");
        _f.Presence.UserConnected(alina.Id, "c1");

        var results = await _f.Users.SearchAsync(alice.Id, "AL");

        var hit = Assert.Single(results);
        Assert.Equal("Alina", hit.Username);
        Assert.True(hit.IsOnline);
    }

    [Fact]
    public async Task Search_with_blank_query_returns_nothing()
    {
        var alice = await _f.AddUserAsync("alice");
        Assert.Empty(await _f.Users.SearchAsync(alice.Id, "  "));
        Assert.Empty(await _f.Users.SearchAsync(alice.Id, null));
    }

    [Fact]
    public async Task Get_unknown_user_throws_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Users.GetAsync(Guid.NewGuid()));
    }
}
