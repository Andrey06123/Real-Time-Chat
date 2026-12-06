using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Data;
using RealTimeChat.Api.Domain;

namespace RealTimeChat.Api.Services;

public interface IConversationService
{
    Task<IReadOnlyList<ConversationSummaryDto>> GetForUserAsync(Guid userId, CancellationToken ct = default);
    Task<ConversationSummaryDto> GetSummaryAsync(Guid userId, Guid conversationId, CancellationToken ct = default);
    Task<ConversationDetailDto> GetDetailAsync(Guid userId, Guid conversationId, CancellationToken ct = default);
    Task<IReadOnlyList<PublicRoomDto>> GetPublicRoomsAsync(Guid userId, CancellationToken ct = default);
    Task<ConversationSummaryDto> CreateRoomAsync(Guid userId, CreateRoomRequest request, CancellationToken ct = default);
    Task<(ConversationSummaryDto Conversation, bool Created)> GetOrCreateDirectAsync(Guid userId, Guid otherUserId, CancellationToken ct = default);
    Task JoinAsync(Guid userId, Guid conversationId, CancellationToken ct = default);
    Task LeaveAsync(Guid userId, Guid conversationId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> InviteAsync(Guid userId, Guid conversationId, IReadOnlyList<Guid> userIds, CancellationToken ct = default);
    Task RemoveMemberAsync(Guid userId, Guid conversationId, Guid targetUserId, CancellationToken ct = default);
    Task<ConversationMember> EnsureMemberAsync(Guid userId, Guid conversationId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetMemberIdsAsync(Guid conversationId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetConversationIdsAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetContactIdsAsync(Guid userId, CancellationToken ct = default);
}

public sealed class ConversationService(ChatDbContext db, IPresenceTracker presence, TimeProvider clock) : IConversationService
{
    public const int MaxRoomNameLength = 64;

    public async Task<IReadOnlyList<ConversationSummaryDto>> GetForUserAsync(Guid userId, CancellationToken ct = default)
    {
        var list = await LoadSummariesAsync(userId, null, ct);
        return list
            .Select(WithPresence)
            .OrderByDescending(c => c.LastMessage?.CreatedAt ?? c.CreatedAt)
            .ToList();
    }

    public async Task<ConversationSummaryDto> GetSummaryAsync(Guid userId, Guid conversationId, CancellationToken ct = default)
    {
        var summary = (await LoadSummariesAsync(userId, conversationId, ct)).FirstOrDefault()
                      ?? throw new NotFoundException("Conversation not found.");
        return WithPresence(summary);
    }

    private ConversationSummaryDto WithPresence(ConversationSummaryDto c)
        => c.OtherUserId is { } other ? c with { IsOtherOnline = presence.IsOnline(other) } : c;

    public async Task<ConversationDetailDto> GetDetailAsync(Guid userId, Guid conversationId, CancellationToken ct = default)
    {
        await EnsureMemberAsync(userId, conversationId, ct);

        var conv = await db.Conversations.AsNoTracking()
            .Include(c => c.Members).ThenInclude(m => m.User)
            .FirstAsync(c => c.Id == conversationId, ct);

        var members = conv.Members
            .Select(m => new MemberDto(m.UserId, m.User!.Username, m.User.AvatarUrl, m.Role,
                presence.IsOnline(m.UserId), m.User.LastSeenAt, m.LastReadMessageId, m.JoinedAt))
            .OrderByDescending(m => m.Role)
            .ThenByDescending(m => m.IsOnline)
            .ThenBy(m => m.Username)
            .ToList();

        var name = conv.Type == ConversationType.Direct
            ? members.FirstOrDefault(m => m.UserId != userId)?.Username ?? "Direct message"
            : conv.Name ?? string.Empty;

        return new ConversationDetailDto(conv.Id, conv.Type, name, conv.CreatedById, conv.CreatedAt, members);
    }

    public async Task<IReadOnlyList<PublicRoomDto>> GetPublicRoomsAsync(Guid userId, CancellationToken ct = default)
    {
        return await db.Conversations.AsNoTracking()
            .Where(c => c.Type == ConversationType.PublicRoom)
            .OrderBy(c => c.Name)
            .Select(c => new PublicRoomDto(
                c.Id,
                c.Name ?? string.Empty,
                c.Members.Count,
                c.Members.Any(m => m.UserId == userId),
                c.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<ConversationSummaryDto> CreateRoomAsync(Guid userId, CreateRoomRequest request, CancellationToken ct = default)
    {
        if (request.Type == ConversationType.Direct)
            throw new ValidationException("Use the direct-message endpoint to start a direct conversation.");
        if (!Enum.IsDefined(request.Type))
            throw new ValidationException("Unknown conversation type.");

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxRoomNameLength)
            throw new ValidationException($"Room name must be 1-{MaxRoomNameLength} characters.");

        var now = clock.GetUtcNow();
        var conv = new Conversation { Type = request.Type, Name = name, CreatedById = userId, CreatedAt = now };
        conv.Members.Add(new ConversationMember { UserId = userId, Role = MemberRole.Admin, JoinedAt = now });

        var invitees = (request.MemberIds ?? []).Where(id => id != userId).Distinct().ToList();
        if (invitees.Count > 0)
        {
            var existing = await db.Users.Where(u => invitees.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
            foreach (var id in existing)
                conv.Members.Add(new ConversationMember { UserId = id, Role = MemberRole.Member, JoinedAt = now });
        }

        db.Conversations.Add(conv);
        await db.SaveChangesAsync(ct);
        return await GetSummaryAsync(userId, conv.Id, ct);
    }

    public async Task<(ConversationSummaryDto Conversation, bool Created)> GetOrCreateDirectAsync(Guid userId, Guid otherUserId, CancellationToken ct = default)
    {
        if (userId == otherUserId)
            throw new ValidationException("You cannot start a direct conversation with yourself.");
        if (!await db.Users.AnyAsync(u => u.Id == otherUserId, ct))
            throw new NotFoundException("User not found.");

        var existingId = await db.Conversations
            .Where(c => c.Type == ConversationType.Direct
                        && c.Members.Any(m => m.UserId == userId)
                        && c.Members.Any(m => m.UserId == otherUserId))
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(ct);

        if (existingId is { } id)
            return (await GetSummaryAsync(userId, id, ct), false);

        var now = clock.GetUtcNow();
        var conv = new Conversation { Type = ConversationType.Direct, CreatedById = userId, CreatedAt = now };
        conv.Members.Add(new ConversationMember { UserId = userId, Role = MemberRole.Admin, JoinedAt = now });
        conv.Members.Add(new ConversationMember { UserId = otherUserId, Role = MemberRole.Admin, JoinedAt = now });
        db.Conversations.Add(conv);
        await db.SaveChangesAsync(ct);

        return (await GetSummaryAsync(userId, conv.Id, ct), true);
    }

    public async Task JoinAsync(Guid userId, Guid conversationId, CancellationToken ct = default)
    {
        var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId, ct)
                   ?? throw new NotFoundException("Conversation not found.");
        if (conv.Type != ConversationType.PublicRoom)
            throw new ForbiddenException("Only public rooms can be joined without an invitation.");
        if (await db.ConversationMembers.AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId, ct))
            throw new ConflictException("You are already a member of this room.");

        db.ConversationMembers.Add(new ConversationMember
        {
            ConversationId = conversationId,
            UserId = userId,
            Role = MemberRole.Member,
            JoinedAt = clock.GetUtcNow(),
            LastReadMessageId = await LatestMessageIdAsync(conversationId, ct)
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task LeaveAsync(Guid userId, Guid conversationId, CancellationToken ct = default)
    {
        var member = await EnsureMemberAsync(userId, conversationId, ct);
        var conv = await db.Conversations.FirstAsync(c => c.Id == conversationId, ct);
        if (conv.Type == ConversationType.Direct)
            throw new ValidationException("You cannot leave a direct conversation.");

        db.ConversationMembers.Remove(member);

        var remaining = await db.ConversationMembers
            .Where(m => m.ConversationId == conversationId && m.UserId != userId)
            .OrderBy(m => m.JoinedAt)
            .ToListAsync(ct);

        if (remaining.Count == 0)
        {
            // Nobody left: private rooms are deleted, public rooms remain discoverable.
            if (conv.Type == ConversationType.PrivateRoom) db.Conversations.Remove(conv);
        }
        else if (member.Role == MemberRole.Admin && remaining.All(m => m.Role != MemberRole.Admin))
        {
            // Never leave a room without an admin: promote the longest-standing member.
            remaining[0].Role = MemberRole.Admin;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> InviteAsync(Guid userId, Guid conversationId, IReadOnlyList<Guid> userIds, CancellationToken ct = default)
    {
        var member = await EnsureMemberAsync(userId, conversationId, ct);
        var conv = await db.Conversations.FirstAsync(c => c.Id == conversationId, ct);

        if (conv.Type == ConversationType.Direct)
            throw new ValidationException("You cannot invite people to a direct conversation.");
        if (conv.Type == ConversationType.PrivateRoom && member.Role != MemberRole.Admin)
            throw new ForbiddenException("Only admins can invite people to a private room.");

        var requested = (userIds ?? []).Distinct().Where(id => id != userId).ToList();
        if (requested.Count == 0)
            throw new ValidationException("No users to invite.");

        var existingUsers = await db.Users.Where(u => requested.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        var alreadyMembers = await db.ConversationMembers
            .Where(m => m.ConversationId == conversationId && requested.Contains(m.UserId))
            .Select(m => m.UserId)
            .ToListAsync(ct);

        var toAdd = existingUsers.Except(alreadyMembers).ToList();
        if (toAdd.Count == 0) return [];

        var now = clock.GetUtcNow();
        var lastId = await LatestMessageIdAsync(conversationId, ct);
        foreach (var id in toAdd)
        {
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = conversationId,
                UserId = id,
                Role = MemberRole.Member,
                JoinedAt = now,
                LastReadMessageId = lastId
            });
        }
        await db.SaveChangesAsync(ct);
        return toAdd;
    }

    public async Task RemoveMemberAsync(Guid userId, Guid conversationId, Guid targetUserId, CancellationToken ct = default)
    {
        var actor = await EnsureMemberAsync(userId, conversationId, ct);
        var conv = await db.Conversations.FirstAsync(c => c.Id == conversationId, ct);

        if (conv.Type == ConversationType.Direct)
            throw new ValidationException("Members cannot be removed from a direct conversation.");
        if (actor.Role != MemberRole.Admin)
            throw new ForbiddenException("Only admins can remove members.");
        if (targetUserId == userId)
            throw new ValidationException("Use the leave endpoint to leave a room.");

        var target = await db.ConversationMembers
            .FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.UserId == targetUserId, ct)
            ?? throw new NotFoundException("That user is not a member of this conversation.");

        db.ConversationMembers.Remove(target);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ConversationMember> EnsureMemberAsync(Guid userId, Guid conversationId, CancellationToken ct = default)
    {
        var member = await db.ConversationMembers
            .FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.UserId == userId, ct);
        if (member is not null) return member;

        var exists = await db.Conversations.AnyAsync(c => c.Id == conversationId, ct);
        throw exists
            ? new ForbiddenException("You are not a member of this conversation.")
            : new NotFoundException("Conversation not found.");
    }

    public async Task<IReadOnlyList<Guid>> GetMemberIdsAsync(Guid conversationId, CancellationToken ct = default)
        => await db.ConversationMembers.Where(m => m.ConversationId == conversationId).Select(m => m.UserId).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetConversationIdsAsync(Guid userId, CancellationToken ct = default)
        => await db.ConversationMembers.Where(m => m.UserId == userId).Select(m => m.ConversationId).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetContactIdsAsync(Guid userId, CancellationToken ct = default)
    {
        var conversationIds = db.ConversationMembers.Where(m => m.UserId == userId).Select(m => m.ConversationId);
        return await db.ConversationMembers
            .Where(m => conversationIds.Contains(m.ConversationId) && m.UserId != userId)
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync(ct);
    }

    private Task<long?> LatestMessageIdAsync(Guid conversationId, CancellationToken ct)
        => db.Messages.Where(m => m.ConversationId == conversationId).MaxAsync(m => (long?)m.Id, ct);

    /// <summary>
    /// Builds conversation summaries with three set-based queries (memberships + counts, latest messages,
    /// direct-message partners) so the work stays O(1) round-trips regardless of conversation count.
    /// </summary>
    private async Task<List<ConversationSummaryDto>> LoadSummariesAsync(Guid userId, Guid? conversationId, CancellationToken ct)
    {
        var memberships = db.ConversationMembers.AsNoTracking().Where(m => m.UserId == userId);
        if (conversationId is { } id)
            memberships = memberships.Where(m => m.ConversationId == id);

        var rows = await memberships
            .Select(m => new
            {
                m.ConversationId,
                m.Conversation!.Type,
                m.Conversation.Name,
                m.Conversation.CreatedAt,
                m.Role,
                m.LastReadMessageId,
                MemberCount = m.Conversation.Members.Count,
                Unread = m.Conversation.Messages.Count(x =>
                    x.Id > (m.LastReadMessageId ?? 0) && x.SenderId != userId && !x.IsDeleted)
            })
            .ToListAsync(ct);
        if (rows.Count == 0) return [];

        var ids = rows.Select(r => r.ConversationId).ToList();

        // Message ids are monotonically increasing, so the max id is the latest message.
        var lastIds = await db.Messages
            .Where(m => ids.Contains(m.ConversationId))
            .GroupBy(m => m.ConversationId)
            .Select(g => g.Max(m => m.Id))
            .ToListAsync(ct);
        var lastMessages = await MessageProjection.ToDto(db.Messages.AsNoTracking().Where(m => lastIds.Contains(m.Id)))
            .ToDictionaryAsync(m => m.ConversationId, ct);

        var directIds = rows.Where(r => r.Type == ConversationType.Direct).Select(r => r.ConversationId).ToList();
        var partners = directIds.Count == 0
            ? []
            : (await db.ConversationMembers.AsNoTracking()
                .Where(m => directIds.Contains(m.ConversationId) && m.UserId != userId)
                .Select(m => new { m.ConversationId, m.UserId, m.User!.Username, m.User.AvatarUrl })
                .ToListAsync(ct))
              .GroupBy(p => p.ConversationId)
              .ToDictionary(g => g.Key, g => g.First());

        return rows.Select(r =>
        {
            var partner = partners.GetValueOrDefault(r.ConversationId);
            return new ConversationSummaryDto(
                r.ConversationId,
                r.Type,
                partner?.Username ?? r.Name ?? string.Empty,
                partner?.AvatarUrl,
                partner?.UserId,
                r.Role,
                r.MemberCount,
                r.Unread,
                r.LastReadMessageId,
                lastMessages.GetValueOrDefault(r.ConversationId),
                r.CreatedAt);
        }).ToList();
    }
}
