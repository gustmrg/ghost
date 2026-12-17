using Microsoft.AspNetCore.SignalR;

namespace Ghost.Chat;

public sealed class ChatHub(ConversationRegistry registry, ChatRateLimits rateLimits) : Hub
{
    public Task<Result<Session>> Create()
    {
        var ip = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!rateLimits.TryCreateConversation(ip))
            return Task.FromResult(Result<Session>.Fail(ChatErrors.RateLimited));

        return Task.FromResult(registry.Create(Context.ConnectionId).Map(e => e.Session));
    }

    public async Task<Result<Session>> Join(string conversationId)
    {
        var result = registry.Join(Context.ConnectionId, conversationId);

        if (result.Value?.PeerConnectionId is { } peer)
            await Clients.Client(peer).SendAsync("PeerJoined", result.Value.Session.Me);

        return result.Map(e => e.Session);
    }

    public async Task<Result<Session>> Resume(string conversationId, string secret)
    {
        var result = registry.Resume(Context.ConnectionId, conversationId, secret);

        if (result.Value?.ReplacedConnectionId is { } replaced)
            await Clients.Client(replaced).SendAsync("Replaced");

        if (result.Value?.PeerConnectionId is { } peer)
            await Clients.Client(peer).SendAsync("PeerBack");

        return result.Map(e => e.Session);
    }

    public Task<Result<ChatMessage>> Send(string text) => Deliver(text, isFile: false);

    public Task<Result<ChatMessage>> SendFile(string text) => Deliver(text, isFile: true);

    private async Task<Result<ChatMessage>> Deliver(string text, bool isFile)
    {
        if (!rateLimits.TrySendMessage(Context.ConnectionId))
            return Result<ChatMessage>.Fail(ChatErrors.RateLimited);

        var result = registry.Send(Context.ConnectionId, text, isFile);

        if (result.Value?.PeerConnectionId is { } peer)
            await Clients.Client(peer).SendAsync("Message", result.Value.Message);

        return result.Map(d => d.Message);
    }

    public async Task Ack(int upTo, bool read)
    {
        var result = registry.Ack(Context.ConnectionId, upTo, read);

        if (result.Value?.PeerConnectionId is { } peer)
            await Clients.Client(peer).SendAsync("Receipt", result.Value.Receipt);
    }

    public async Task Leave()
    {
        if (registry.Leave(Context.ConnectionId) is { } peer)
            await Clients.Client(peer).SendAsync("PeerLeft");
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (registry.Disconnect(Context.ConnectionId) is { } peer)
            await Clients.Client(peer).SendAsync("PeerAway");
    }
}
