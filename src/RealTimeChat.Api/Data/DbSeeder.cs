using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Domain;

namespace RealTimeChat.Api.Data;

/// <summary>
/// Seeds demo data (3 users, 2 rooms, 1 direct chat, sample messages) when the database is empty.
/// All demo users share the password <c>Password123!</c>.
/// </summary>
public static class DbSeeder
{
    public const string DemoPassword = "Password123!";

    public static async Task SeedAsync(ChatDbContext db, IPasswordHasher<User> hasher, CancellationToken ct = default)
    {
        if (await db.Users.AnyAsync(ct)) return;

        var now = DateTimeOffset.UtcNow;
        User NewUser(string name) 
        {
            var u = new User
            {
                Username = name,
                Email = $"{name}@example.com",
                AvatarUrl = $"https://api.dicebear.com/9.x/initials/svg?seed={name}",
                LastSeenAt = now.AddHours(-1)
            };
            u.PasswordHash = hasher.HashPassword(u, DemoPassword);
            return u;
        }

        var alice = NewUser("alice");
        var bob = NewUser("bob");
        var carol = NewUser("carol");
        db.Users.AddRange(alice, bob, carol);

        var general = new Conversation { Type = ConversationType.PublicRoom, Name = "general", CreatedById = alice.Id, CreatedAt = now.AddDays(-2) };
        var engineering = new Conversation { Type = ConversationType.PrivateRoom, Name = "engineering", CreatedById = bob.Id, CreatedAt = now.AddDays(-2) };
        var direct = new Conversation { Type = ConversationType.Direct, CreatedById = alice.Id, CreatedAt = now.AddDays(-1) };
        db.Conversations.AddRange(general, engineering, direct);

        db.ConversationMembers.AddRange(
            new ConversationMember { ConversationId = general.Id, UserId = alice.Id, Role = MemberRole.Admin, JoinedAt = general.CreatedAt },
            new ConversationMember { ConversationId = general.Id, UserId = bob.Id, JoinedAt = general.CreatedAt },
            new ConversationMember { ConversationId = general.Id, UserId = carol.Id, JoinedAt = general.CreatedAt },
            new ConversationMember { ConversationId = engineering.Id, UserId = bob.Id, Role = MemberRole.Admin, JoinedAt = engineering.CreatedAt },
            new ConversationMember { ConversationId = engineering.Id, UserId = alice.Id, JoinedAt = engineering.CreatedAt },
            new ConversationMember { ConversationId = direct.Id, UserId = alice.Id, Role = MemberRole.Admin, JoinedAt = direct.CreatedAt },
            new ConversationMember { ConversationId = direct.Id, UserId = bob.Id, Role = MemberRole.Admin, JoinedAt = direct.CreatedAt });

        var script = new (Conversation conv, User sender, string text)[]
        {
            (general, alice, "Welcome to #general! 👋"),
            (general, bob, "Hey everyone, glad to be here."),
            (general, carol, "Hi! Anyone up for lunch later?"),
            (general, alice, "Count me in 🍕"),
            (general, bob, "Same. 12:30 at the usual place?"),
            (engineering, bob, "Deploy for v1.2 is scheduled for Friday."),
            (engineering, alice, "I'll finish the migration PR by Thursday."),
            (engineering, bob, "Great, thanks Alice."),
            (direct, alice, "Hey Bob, got a minute to review my PR?"),
            (direct, bob, "Sure, send me the link."),
        };

        var t = now.AddHours(-3);
        foreach (var (conv, sender, text) in script)
        {
            t = t.AddMinutes(7);
            db.Messages.Add(new Message { ConversationId = conv.Id, SenderId = sender.Id, Content = text, CreatedAt = t });
        }

        await db.SaveChangesAsync(ct);
    }
}
