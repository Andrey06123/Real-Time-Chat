using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Domain;

namespace RealTimeChat.Api.Services;

public static class MessageProjection
{
    /// <summary>Server-side projection to <see cref="MessageDto"/>; content of deleted messages is never sent.</summary>
    public static IQueryable<MessageDto> ToDto(IQueryable<Message> source)
        => source.Select(m => new MessageDto(
            m.Id, m.ConversationId, m.SenderId, m.Sender!.Username, m.Sender.AvatarUrl,
            m.IsDeleted ? string.Empty : m.Content, m.CreatedAt, m.EditedAt, m.IsDeleted));
}
