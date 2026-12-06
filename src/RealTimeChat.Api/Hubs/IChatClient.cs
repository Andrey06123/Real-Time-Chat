using RealTimeChat.Api.Contracts;

namespace RealTimeChat.Api.Hubs;

/// <summary>Strongly-typed server → client events.</summary>
public interface IChatClient
{
    Task MessageReceived(MessageDto message);
    Task MessageEdited(MessageDto message);
    Task MessageDeleted(MessageDeletedDto payload);
    Task UserTyping(TypingDto payload);
    Task UserOnline(PresenceDto payload);
    Task UserOffline(PresenceDto payload);
    Task ReadReceipt(ReadReceiptDto receipt);

    /// <summary>The recipient was added to a conversation (new DM, invite, created room).</summary>
    Task ConversationAdded(Guid conversationId);
    /// <summary>The recipient no longer has access to a conversation.</summary>
    Task ConversationRemoved(Guid conversationId);
    Task MemberJoined(MemberChangedDto payload);
    Task MemberLeft(MemberChangedDto payload);
}
