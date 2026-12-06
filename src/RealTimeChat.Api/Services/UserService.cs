using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Data;

namespace RealTimeChat.Api.Services;

public interface IUserService
{
    Task<UserDto> GetAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> SearchAsync(Guid currentUserId, string? query, CancellationToken ct = default);
}

public sealed class UserService(ChatDbContext db, IPresenceTracker presence) : IUserService
{
    public const int MaxResults = 20;

    public async Task<UserDto> GetAsync(Guid userId, CancellationToken ct = default)
    {
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, ct)
                ?? throw new NotFoundException("User not found.");
        return new UserDto(u.Id, u.Username, u.AvatarUrl, u.LastSeenAt, presence.IsOnline(u.Id));
    }

    public async Task<IReadOnlyList<UserDto>> SearchAsync(Guid currentUserId, string? query, CancellationToken ct = default)
    {
        var q = (query ?? string.Empty).Trim().ToLowerInvariant();
        if (q.Length == 0) return [];

        var users = await db.Users.AsNoTracking()
            .Where(u => u.Id != currentUserId && u.Username.ToLower().Contains(q))
            .OrderBy(u => u.Username)
            .Take(MaxResults)
            .ToListAsync(ct);

        return users.Select(u => new UserDto(u.Id, u.Username, u.AvatarUrl, u.LastSeenAt, presence.IsOnline(u.Id))).ToList();
    }
}
