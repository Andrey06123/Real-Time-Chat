using System.IdentityModel.Tokens.Jwt;
using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Domain;
using RealTimeChat.Tests.Infrastructure;

namespace RealTimeChat.Tests.Services;

public class AuthServiceTests : IDisposable
{
    private readonly TestFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task Register_creates_user_with_hashed_password_and_returns_token()
    {
        var result = await _f.Auth.RegisterAsync(new RegisterRequest("dave", "Dave@Example.com", "Secret123!"));

        Assert.False(string.IsNullOrWhiteSpace(result.Token));
        Assert.Equal("dave", result.User.Username);

        var user = await _f.Db.Users.SingleAsync();
        Assert.Equal("dave@example.com", user.Email);
        Assert.NotEqual("Secret123!", user.PasswordHash);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        Assert.Equal(user.Id.ToString(), jwt.Subject);
    }

    [Fact]
    public async Task Register_rejects_duplicate_username_case_insensitively()
    {
        await _f.Auth.RegisterAsync(new RegisterRequest("dave", "dave@example.com", "Secret123!"));

        await Assert.ThrowsAsync<ConflictException>(() =>
            _f.Auth.RegisterAsync(new RegisterRequest("DAVE", "other@example.com", "Secret123!")));
    }

    [Fact]
    public async Task Register_rejects_duplicate_email()
    {
        await _f.Auth.RegisterAsync(new RegisterRequest("dave", "dave@example.com", "Secret123!"));

        await Assert.ThrowsAsync<ConflictException>(() =>
            _f.Auth.RegisterAsync(new RegisterRequest("david", "DAVE@example.com", "Secret123!")));
    }

    [Theory]
    [InlineData("ab", "a@b.com", "Secret123!")]          // username too short
    [InlineData("bad name", "a@b.com", "Secret123!")]    // invalid characters
    [InlineData("valid", "not-an-email", "Secret123!")]  // invalid email
    [InlineData("valid", "a@b.com", "short")]            // weak password
    public async Task Register_validates_input(string username, string email, string password)
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            _f.Auth.RegisterAsync(new RegisterRequest(username, email, password)));
    }

    [Fact]
    public async Task Register_auto_joins_oldest_public_room()
    {
        var owner = await _f.AddUserAsync("owner");
        var lobby = await _f.AddRoomAsync(ConversationType.PublicRoom, owner);

        var result = await _f.Auth.RegisterAsync(new RegisterRequest("newbie", "newbie@example.com", "Secret123!"));

        Assert.True(await _f.Db.ConversationMembers.AnyAsync(m => m.ConversationId == lobby.Id && m.UserId == result.User.Id));
    }

    [Fact]
    public async Task Login_succeeds_with_correct_credentials_and_updates_last_seen()
    {
        await _f.Auth.RegisterAsync(new RegisterRequest("dave", "dave@example.com", "Secret123!"));
        _f.Clock.Advance(TimeSpan.FromHours(2));

        var result = await _f.Auth.LoginAsync(new LoginRequest("Dave", "Secret123!"));

        Assert.Equal("dave", result.User.Username);
        Assert.Equal(_f.Clock.GetUtcNow(), (await _f.Db.Users.SingleAsync()).LastSeenAt);
    }

    [Theory]
    [InlineData("dave", "WrongPassword")]
    [InlineData("nobody", "Secret123!")]
    [InlineData("dave", "")]
    public async Task Login_fails_with_invalid_credentials(string username, string password)
    {
        await _f.Auth.RegisterAsync(new RegisterRequest("dave", "dave@example.com", "Secret123!"));

        await Assert.ThrowsAsync<UnauthorizedException>(() => _f.Auth.LoginAsync(new LoginRequest(username, password)));
    }
}
