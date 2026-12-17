using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Ghost.Chat;

public sealed record Entered(Session Session, string? PeerConnectionId, string? ReplacedConnectionId);

public sealed record Delivery(ChatMessage Message, string? PeerConnectionId);

public sealed record Acknowledged(Receipt Receipt, string? PeerConnectionId);

/// <summary>
/// All chat state lives here, in memory only. A conversation is removed once none of its
/// participants is connected or inside the reconnect grace period.
/// </summary>
public sealed class ConversationRegistry(TimeProvider time)
{
    public const int MaxConversations = 500;
    public const int MaxMessageLength = 2000;
    public const int MaxFileLength = 100_000;
    public const int MaxPendingMessages = 200;
    // Caps the memory one away participant can hold; a few full files fit, a flood does not.
    public const int MaxPendingChars = 400_000;
    public static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(10);

    // One lock for everything keeps both maps consistent; every operation under it is tiny.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Conversation> _conversations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Participant> _byConnection = new(StringComparer.Ordinal);

    public Result<Entered> Create(string connectionId)
    {
        lock (_gate)
        {
            if (_byConnection.ContainsKey(connectionId))
                return Result<Entered>.Fail(ChatErrors.AlreadyInConversation);

            if (_conversations.Count >= MaxConversations)
                return Result<Entered>.Fail(ChatErrors.ServerFull);

            var conversation = new Conversation(NewToken(16));
            _conversations.Add(conversation.Id, conversation);

            var (participant, secret) = AddParticipant(conversation, connectionId);
            return Result<Entered>.Ok(new Entered(ToSession(participant, secret, []), null, null));
        }
    }

    public Result<Entered> Join(string connectionId, string conversationId)
    {
        lock (_gate)
        {
            if (_byConnection.ContainsKey(connectionId))
                return Result<Entered>.Fail(ChatErrors.AlreadyInConversation);

            if (!_conversations.TryGetValue(conversationId ?? "", out var conversation))
                return Result<Entered>.Fail(ChatErrors.NotFound);

            // Once two people have met, the link is spent, even if one of them leaves later.
            if (conversation.Sealed)
                return Result<Entered>.Fail(ChatErrors.Full);

            var (participant, secret) = AddParticipant(conversation, connectionId);
            conversation.Sealed = true;

            var peer = PeerOf(participant);
            return Result<Entered>.Ok(new Entered(ToSession(participant, secret, []), peer?.ConnectionId, null));
        }
    }

    public Result<Entered> Resume(string connectionId, string conversationId, string secret)
    {
        lock (_gate)
        {
            if (_byConnection.ContainsKey(connectionId))
                return Result<Entered>.Fail(ChatErrors.AlreadyInConversation);

            if (!_conversations.TryGetValue(conversationId ?? "", out var conversation))
                return Result<Entered>.Fail(ChatErrors.SessionExpired);

            var hash = Hash(secret ?? "");
            var participant = conversation.Participants.Find(p => CryptographicOperations.FixedTimeEquals(p.SecretHash, hash));
            if (participant is null)
                return Result<Entered>.Fail(ChatErrors.SessionExpired);

            var replaced = participant.ConnectionId;
            if (replaced is not null)
                _byConnection.Remove(replaced);

            participant.ConnectionId = connectionId;
            participant.DisconnectedAt = null;
            _byConnection[connectionId] = participant;

            var pending = participant.Pending.ToArray();
            participant.Pending.Clear();
            participant.PendingChars = 0;

            var peer = PeerOf(participant);
            return Result<Entered>.Ok(new Entered(ToSession(participant, secret!, pending), peer?.ConnectionId, replaced));
        }
    }

    public Result<Delivery> Send(string connectionId, string text, bool isFile)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > (isFile ? MaxFileLength : MaxMessageLength))
            return Result<Delivery>.Fail(ChatErrors.InvalidMessage);

        lock (_gate)
        {
            if (!_byConnection.TryGetValue(connectionId, out var sender))
                return Result<Delivery>.Fail(ChatErrors.NotInConversation);

            var peer = PeerOf(sender);
            if (peer is null)
                return Result<Delivery>.Fail(ChatErrors.PeerAbsent);

            if (peer.ConnectionId is null
                && (peer.Pending.Count >= MaxPendingMessages || peer.PendingChars + text.Length > MaxPendingChars))
                return Result<Delivery>.Fail(ChatErrors.PeerBacklogFull);

            var message = new ChatMessage(Guid.NewGuid().ToString("N"), sender.Id, text, time.GetUtcNow(), ++sender.LastSentSeq, isFile);

            if (peer.ConnectionId is null)
            {
                peer.Pending.Enqueue(message);
                peer.PendingChars += text.Length;
            }

            return Result<Delivery>.Ok(new Delivery(message, peer.ConnectionId));
        }
    }

    /// <summary>
    /// Records that the caller has received (and maybe read) the peer's messages up to <paramref name="upTo"/>.
    /// Watermarks only move forward; the peer is returned for notification only when one of them moved.
    /// </summary>
    public Result<Acknowledged> Ack(string connectionId, int upTo, bool read)
    {
        lock (_gate)
        {
            if (!_byConnection.TryGetValue(connectionId, out var reader))
                return Result<Acknowledged>.Fail(ChatErrors.NotInConversation);

            var sender = PeerOf(reader);
            if (sender is null)
                return Result<Acknowledged>.Fail(ChatErrors.PeerAbsent);

            if (upTo < 1 || upTo > sender.LastSentSeq)
                return Result<Acknowledged>.Fail(ChatErrors.InvalidReceipt);

            var before = (reader.DeliveredUpTo, reader.ReadUpTo);
            reader.DeliveredUpTo = Math.Max(reader.DeliveredUpTo, upTo);
            if (read)
                reader.ReadUpTo = Math.Max(reader.ReadUpTo, upTo);

            var receipt = new Receipt(reader.DeliveredUpTo, reader.ReadUpTo);
            var changed = (reader.DeliveredUpTo, reader.ReadUpTo) != before;
            return Result<Acknowledged>.Ok(new Acknowledged(receipt, changed ? sender.ConnectionId : null));
        }
    }

    /// <summary>Removes the participant right away. Returns the peer's connection to notify, if any.</summary>
    public string? Leave(string connectionId)
    {
        lock (_gate)
        {
            if (!_byConnection.Remove(connectionId, out var participant))
                return null;

            var peer = PeerOf(participant);
            RemoveParticipant(participant);
            return peer?.ConnectionId;
        }
    }

    /// <summary>Starts the grace period. Returns the peer's connection to notify, if any.</summary>
    public string? Disconnect(string connectionId)
    {
        lock (_gate)
        {
            if (!_byConnection.Remove(connectionId, out var participant))
                return null;

            participant.ConnectionId = null;
            participant.DisconnectedAt = time.GetUtcNow();
            return PeerOf(participant)?.ConnectionId;
        }
    }

    /// <summary>Drops participants whose grace period is over. Returns the peers' connections to notify.</summary>
    public List<string> Sweep()
    {
        var cutoff = time.GetUtcNow() - GracePeriod;
        var notify = new List<string>();

        lock (_gate)
        {
            var expired = _conversations.Values
                .SelectMany(c => c.Participants)
                .Where(p => p.DisconnectedAt <= cutoff)
                .ToList();

            foreach (var participant in expired)
            {
                if (PeerOf(participant)?.ConnectionId is { } peerConnectionId)
                    notify.Add(peerConnectionId);

                RemoveParticipant(participant);
            }
        }

        return notify;
    }

    private (Participant Participant, string Secret) AddParticipant(Conversation conversation, string connectionId)
    {
        var takenNickname = conversation.Participants.FirstOrDefault()?.Nickname;
        string nickname;
        do nickname = Nicknames.Random();
        while (nickname == takenNickname);

        var secret = NewToken(32);
        var participant = new Participant
        {
            Id = NewToken(8),
            Nickname = nickname,
            SecretHash = Hash(secret),
            Conversation = conversation,
            ConnectionId = connectionId,
        };

        conversation.Participants.Add(participant);
        _byConnection[connectionId] = participant;
        return (participant, secret);
    }

    private void RemoveParticipant(Participant participant)
    {
        var conversation = participant.Conversation;
        conversation.Participants.Remove(participant);

        if (conversation.Participants.Count == 0)
            _conversations.Remove(conversation.Id);
    }

    private static Participant? PeerOf(Participant participant) =>
        participant.Conversation.Participants.Find(p => p != participant);

    private static Session ToSession(Participant participant, string secret, ChatMessage[] pending)
    {
        var peer = PeerOf(participant);
        return new Session(
            participant.Conversation.Id,
            secret,
            new ParticipantInfo(participant.Id, participant.Nickname),
            peer is null ? null : new ParticipantInfo(peer.Id, peer.Nickname),
            peer?.ConnectionId is not null,
            new Receipt(peer?.DeliveredUpTo ?? 0, peer?.ReadUpTo ?? 0),
            pending);
    }

    private static string NewToken(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    private sealed class Conversation(string id)
    {
        public string Id { get; } = id;
        public bool Sealed { get; set; }
        public List<Participant> Participants { get; } = new(2);
    }

    private sealed class Participant
    {
        public required string Id { get; init; }
        public required string Nickname { get; init; }
        public required byte[] SecretHash { get; init; }
        public required Conversation Conversation { get; init; }
        public string? ConnectionId { get; set; }
        public DateTimeOffset? DisconnectedAt { get; set; }
        public Queue<ChatMessage> Pending { get; } = new();
        public int PendingChars { get; set; }
        public int LastSentSeq { get; set; }
        public int DeliveredUpTo { get; set; }
        public int ReadUpTo { get; set; }
    }
}
