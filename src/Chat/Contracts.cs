using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.Chat;

public sealed record ParticipantInfo(string Id, string Nickname);

/// <summary>When <see cref="IsFile"/> is set, <see cref="Text"/> is the content of a message.txt attachment.</summary>
public sealed record ChatMessage(string Id, string SenderId, string Text, DateTimeOffset SentAt, int Seq, bool IsFile);

/// <summary>How far a participant has received and read the other side's messages, by <see cref="ChatMessage.Seq"/>.</summary>
public sealed record Receipt(int DeliveredUpTo, int ReadUpTo);

public sealed record Session(
    string ConversationId,
    string Secret,
    ParticipantInfo Me,
    ParticipantInfo? Peer,
    bool PeerOnline,
    Receipt PeerReceipt,
    ChatMessage[] Pending);

public static class ChatErrors
{
    public const string NotFound = "conversation_not_found";
    public const string Full = "conversation_full";
    public const string SessionExpired = "session_expired";
    public const string AlreadyInConversation = "already_in_conversation";
    public const string NotInConversation = "not_in_conversation";
    public const string ServerFull = "server_full";
    public const string RateLimited = "rate_limited";
    public const string InvalidMessage = "invalid_message";
    public const string PeerAbsent = "peer_absent";
    public const string PeerBacklogFull = "peer_backlog_full";
    public const string InvalidReceipt = "invalid_receipt";
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Result<Session>))]
[JsonSerializable(typeof(Result<ChatMessage>))]
[JsonSerializable(typeof(ParticipantInfo))]
[JsonSerializable(typeof(ChatMessage))]
[JsonSerializable(typeof(Receipt))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(bool))]
public sealed partial class GhostJsonContext : JsonSerializerContext;
