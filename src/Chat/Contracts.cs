using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.Chat;

public sealed record ParticipantInfo(string Id, string Nickname);

public sealed record ChatMessage(string Id, string SenderId, string Text, DateTimeOffset SentAt);

public sealed record Session(
    string ConversationId,
    string Secret,
    ParticipantInfo Me,
    ParticipantInfo? Peer,
    bool PeerOnline,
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
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Result<Session>))]
[JsonSerializable(typeof(Result<ChatMessage>))]
[JsonSerializable(typeof(ParticipantInfo))]
[JsonSerializable(typeof(ChatMessage))]
[JsonSerializable(typeof(string))]
public sealed partial class GhostJsonContext : JsonSerializerContext;
