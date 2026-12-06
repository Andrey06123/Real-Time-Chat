using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Data;
using RealTimeChat.Api.Domain;
using RealTimeChat.Api.Services;

namespace RealTimeChat.Tests.Infrastructure;

/// <summary>Wires real services over an isolated in-memory database.</summary>
public sealed class TestFixture : IDisposable
{
    public ChatDbContext Db { get; }
    public TestClock Clock { get; } = new();
    public PresenceTracker Presence { get; } = new();
    public IPasswordHasher<User> Hasher { get; } = new PasswordHasher<User>();
    public ConversationService Conversations { get; }
    public MessageService Messages { get; }
    public UserService Users { get; }
    public TokenService Tokens { get; }
    public AuthService Auth { get; }

    public TestFixture()
    {
        var options = new DbContextOptionsBuilder<ChatDbContext>()
            .UseInMemoryDatabase($"chat-tests-{Guid.NewGuid()}")
            .Options;
        Db = new ChatDbContext(options);

        Conversations = new ConversationService(Db, Presence, Clock);
        Messages = new MessageService(Db, Conversations, Clock);
        Users = new UserService(Db, Presence);
        Tokens = new TokenService(Options.Create(new JwtOptions
        {
            Issuer = "test",
            Audience = "test",
            Key = "unit-test-signing-key-0123456789-abcdefgh",
            ExpiryMinutes = 60
        }), Clock);
        Auth = new AuthService(Db, Hasher, Tokens, Clock);
    }

    public async Task<User> AddUserAsync(string username)
    {
        var user = new User { Username = username, Email = $"{username}@test.local", LastSeenAt = Clock.GetUtcNow() };
        user.PasswordHash = Hasher.HashPassword(user, "Password123!");
        Db.Users.Add(user);
        await Db.SaveChangesAsync();
        return user;
    }

    public async Task<Conversation> AddRoomAsync(ConversationType type, User admin, params User[] members)
    {
        var conv = new Conversation { Type = type, Name = $"room-{Guid.NewGuid():N}"[..12], CreatedById = admin.Id, CreatedAt = Clock.GetUtcNow() };
        conv.Members.Add(new ConversationMember { UserId = admin.Id, Role = MemberRole.Admin, JoinedAt = Clock.GetUtcNow() });
        foreach (var m in members)
            conv.Members.Add(new ConversationMember { UserId = m.Id, Role = MemberRole.Member, JoinedAt = Clock.GetUtcNow() });
        Db.Conversations.Add(conv);
        await Db.SaveChangesAsync();
        return conv;
    }

    public void Dispose() => Db.Dispose();
}
