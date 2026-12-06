using RealTimeChat.Api.Domain;

namespace RealTimeChat.Api.Contracts;

public sealed record MessageDto(
    long Id,
    Guid ConversationId,
    Guid SenderId,
    string SenderUsername,
    string? SenderAvatarUrl,
    string Content,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    bool IsDeleted);

public sealed record MessagePageDto(IReadOnlyList<MessageDto> Items, bool HasMore, long? NextCursor);

public sealed record ConversationSummaryDto(
    Guid Id,
    ConversationType Type,
    string Name,
    string? AvatarUrl,
    Guid? OtherUserId,
    MemberRole MyRole,
    int MemberCount,
    int UnreadCount,
    long? LastReadMessageId,
    MessageDto? LastMessage,
    DateTimeOffset CreatedAt,
    bool IsOtherOnline = false);

public sealed record MemberDto(
    Guid UserId,
    string Username,
    string? AvatarUrl,
    MemberRole Role,
    bool IsOnline,
    DateTimeOffset LastSeenAt,
    long? LastReadMessageId,
    DateTimeOffset JoinedAt);

public sealed record ConversationDetailDto(
    Guid Id,
    ConversationType Type,
    string Name,
    Guid CreatedById,
    DateTimeOffset CreatedAt,
    IReadOnlyList<MemberDto> Members);

public sealed record PublicRoomDto(Guid Id, string Name, int MemberCount, bool IsMember, DateTimeOffset CreatedAt);

public sealed record CreateRoomRequest(string Name, ConversationType Type, IReadOnlyList<Guid>? MemberIds);
public sealed record InviteRequest(IReadOnlyList<Guid> UserIds);
public sealed record ReadReceiptDto(Guid ConversationId, Guid UserId, long MessageId, DateTimeOffset ReadAt);
public sealed record TypingDto(Guid ConversationId, Guid UserId, string Username, bool IsTyping);
public sealed record PresenceDto(Guid UserId, DateTimeOffset LastSeenAt);
public sealed record MessageDeletedDto(Guid ConversationId, long MessageId);
public sealed record MemberChangedDto(Guid ConversationId, Guid UserId);
