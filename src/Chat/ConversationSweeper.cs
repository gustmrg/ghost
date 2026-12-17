using Microsoft.AspNetCore.SignalR;

namespace Ghost.Chat;

public sealed class ConversationSweeper(ConversationRegistry registry, IHubContext<ChatHub> hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var connectionId in registry.Sweep())
                await hub.Clients.Client(connectionId).SendAsync("PeerLeft", stoppingToken);
        }
    }
}
