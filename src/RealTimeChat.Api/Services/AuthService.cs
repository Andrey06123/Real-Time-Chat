using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Data;
using RealTimeChat.Api.Domain;

namespace RealTimeChat.Api.Services;

public interface IAuthService
{
    Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default);
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);
}

public sealed partial class AuthService(
    ChatDbContext db,
    IPasswordHasher<User> hasher,
    ITokenService tokens,
    TimeProvider clock) : IAuthService
{
    [GeneratedRegex("^[a-zA-Z0-9_.-]{3,32}$")]
    private static partial Regex UsernameRegex();

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        var email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty;

        if (!UsernameRegex().IsMatch(username))
            throw new ValidationException("Username must be 3-32 characters: letters, digits, '_', '.', '-'.");
        if (!MailAddress.TryCreate(email, out _))
            throw new ValidationException("Email address is invalid.");
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 8)
            throw new ValidationException("Password must be at least 8 characters.");

        var lowered = username.ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Username.ToLower() == lowered, ct))
            throw new ConflictException("Username is already taken.");
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            throw new ConflictException("Email is already registered.");

        var user = new User
        {
            Username = username,
            Email = email,
            AvatarUrl = $"https://api.dicebear.com/9.x/initials/svg?seed={Uri.EscapeDataString(username)}",
            LastSeenAt = clock.GetUtcNow()
        };
        user.PasswordHash = hasher.HashPassword(user, request.Password);

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        await AutoJoinPublicRoomsAsync(user, ct);
        return BuildResponse(user);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var lowered = (request.Username ?? string.Empty).Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username.ToLower() == lowered, ct);
        if (user is null || string.IsNullOrEmpty(request.Password))
            throw new UnauthorizedException("Invalid username or password.");

        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
            throw new UnauthorizedException("Invalid username or password.");

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, request.Password);

        user.LastSeenAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return BuildResponse(user);
    }

    /// <summary>New users join the oldest public room so the app is not empty on first login.</summary>
    private async Task AutoJoinPublicRoomsAsync(User user, CancellationToken ct)
    {
        var lobby = await db.Conversations
            .Where(c => c.Type == ConversationType.PublicRoom)
            .OrderBy(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (lobby is null) return;

        db.ConversationMembers.Add(new ConversationMember
        {
            ConversationId = lobby.Id,
            UserId = user.Id,
            JoinedAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
    }

    private AuthResponse BuildResponse(User user)
    {
        var (token, expires) = tokens.CreateToken(user);
        return new AuthResponse(token, expires, new UserDto(user.Id, user.Username, user.AvatarUrl, user.LastSeenAt, true));
    }
}
