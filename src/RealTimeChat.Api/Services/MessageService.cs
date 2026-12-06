using Microsoft.EntityFrameworkCore;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Data;
using RealTimeChat.Api.Domain;

namespace RealTimeChat.Api.Services;

public interface IMessageService
{
    Task<MessagePageDto> GetPageAsync(Guid userId, Guid conversationId, long? before, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<MessageDto>> SearchAsync(Guid userId, Guid conversationId, string? query, CancellationToken ct = default);
    Task<MessageDto> SendAsync(Guid userId, Guid conversationId, string content, CancellationToken ct = default);
    Task<MessageDto> EditAsync(Guid userId, long messageId, string content, CancellationToken ct = default);
    Task<MessageDto> DeleteAsync(Guid userId, long messageId, CancellationToken ct = default);
    Task<ReadReceiptDto?> MarkAsReadAsync(Guid userId, Guid conversationId, long messageId, CancellationToken ct = default);
}

public sealed class MessageService(ChatDbContext db, IConversationService conversations, TimeProvider clock) : IMessageService
{
    public const int DefaultPageSize = 30;
    public const int MaxPageSize = 100;
    public const int MaxContentLength = 4000;
    public const int MaxSearchResults = 50;

    public async Task<MessagePageDto> GetPageAsync(Guid userId, Guid conversationId, long? before, int limit, CancellationToken ct = default)
    {
        await conversations.EnsureMemberAsync(userId, conversationId, ct);
        limit = limit <= 0 ? DefaultPageSize : Math.Min(limit, MaxPageSize);

        var query = db.Messages.AsNoTracking().Where(m => m.ConversationId == conversationId);

        if (before is { } cursorId)
        {
            var cursor = await db.Messages.AsNoTracking()
                .Where(m => m.Id == cursorId && m.ConversationId == conversationId)
                .Select(m => new { m.Id, m.CreatedAt })
                .FirstOrDefaultAsync(ct)
                ?? throw new ValidationException("Invalid pagination cursor.");

            query = query.Where(m => m.CreatedAt < cursor.CreatedAt || (m.CreatedAt == cursor.CreatedAt && m.Id < cursor.Id));
        }

        // Fetch one extra row to know whether another page exists.
        var rows = await Project(query.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id))
            .Take(limit + 1)
            .ToListAsync(ct);

        var hasMore = rows.Count > limit;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        rows.Reverse(); // oldest first for display

        return new MessagePageDto(rows, hasMore, hasMore ? rows[0].Id : null);
    }

    public async Task<IReadOnlyList<MessageDto>> SearchAsync(Guid userId, Guid conversationId, string? query, CancellationToken ct = default)
    {
        await conversations.EnsureMemberAsync(userId, conversationId, ct);
        var q = (query ?? string.Empty).Trim().ToLowerInvariant();
        if (q.Length == 0) return [];

        return await Project(db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == conversationId && !m.IsDeleted && m.Content.ToLower().Contains(q))
                .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id))
            .Take(MaxSearchResults)
            .ToListAsync(ct);
    }

    public async Task<MessageDto> SendAsync(Guid userId, Guid conversationId, string content, CancellationToken ct = default)
    {
        var member = await conversations.EnsureMemberAsync(userId, conversationId, ct);
        var text = Validate(content);

        var message = new Message
        {
            ConversationId = conversationId,
            SenderId = userId,
            Content = text,
            CreatedAt = clock.GetUtcNow()
        };
        db.Messages.Add(message);
        await db.SaveChangesAsync(ct);

        // The sender has implicitly read everything up to their own message.
        member.LastReadMessageId = message.Id;
        await db.SaveChangesAsync(ct);

        return await GetDtoAsync(message.Id, ct);
    }

    public async Task<MessageDto> EditAsync(Guid userId, long messageId, string content, CancellationToken ct = default)
    {
        var message = await LoadOwnMessageAsync(userId, messageId, ct);
        if (message.IsDeleted) throw new ValidationException("Deleted messages cannot be edited.");

        var text = Validate(content);
        if (text == message.Content) return await GetDtoAsync(message.Id, ct);

        message.Content = text;
        message.EditedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await GetDtoAsync(message.Id, ct);
    }

    public async Task<MessageDto> DeleteAsync(Guid userId, long messageId, CancellationToken ct = default)
    {
        var message = await LoadOwnMessageAsync(userId, messageId, ct);
        if (!message.IsDeleted)
        {
            message.IsDeleted = true;
            message.EditedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        return await GetDtoAsync(message.Id, ct);
    }

    public async Task<ReadReceiptDto?> MarkAsReadAsync(Guid userId, Guid conversationId, long messageId, CancellationToken ct = default)
    {
        var member = await conversations.EnsureMemberAsync(userId, conversationId, ct);

        var exists = await db.Messages.AnyAsync(m => m.Id == messageId && m.ConversationId == conversationId, ct);
        if (!exists) throw new NotFoundException("Message not found in this conversation.");

        // Read pointers only move forward.
        if (member.LastReadMessageId is { } current && current >= messageId) return null;

        member.LastReadMessageId = messageId;
        await db.SaveChangesAsync(ct);
        return new ReadReceiptDto(conversationId, userId, messageId, clock.GetUtcNow());
    }

    private async Task<Message> LoadOwnMessageAsync(Guid userId, long messageId, CancellationToken ct)
    {
        var message = await db.Messages.FirstOrDefaultAsync(m => m.Id == messageId, ct)
                      ?? throw new NotFoundException("Message not found.");
        await conversations.EnsureMemberAsync(userId, message.ConversationId, ct);
        if (message.SenderId != userId)
            throw new ForbiddenException("You can only modify your own messages.");
        return message;
    }

    private static string Validate(string? content)
    {
        var text = content?.Trim() ?? string.Empty;
        if (text.Length == 0) throw new ValidationException("Message cannot be empty.");
        if (text.Length > MaxContentLength) throw new ValidationException($"Message cannot exceed {MaxContentLength} characters.");
        return text;
    }

    private Task<MessageDto> GetDtoAsync(long id, CancellationToken ct)
        => Project(db.Messages.AsNoTracking().Where(m => m.Id == id)).FirstAsync(ct);

    private static IQueryable<MessageDto> Project(IQueryable<Message> source)
        => source.Select(m => new MessageDto(
            m.Id, m.ConversationId, m.SenderId, m.Sender!.Username, m.Sender.AvatarUrl,
            m.IsDeleted ? string.Empty : m.Content, m.CreatedAt, m.EditedAt, m.IsDeleted));
}
