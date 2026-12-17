using Ghost;
using Ghost.Chat;
using Microsoft.AspNetCore.HttpOverrides;

if (args is ["--healthcheck"])
    return await HealthCheck.RunAsync();

var builder = WebApplication.CreateSlimBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxConcurrentConnections = 1000;
    kestrel.Limits.MaxConcurrentUpgradedConnections = 1000;
});

builder.Services
    // Fits a MaxFileLength file even when every character takes 3 bytes in UTF-8.
    .AddSignalR(options => options.MaximumReceiveMessageSize = 384 * 1024)
    .AddJsonProtocol(options => options.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, GhostJsonContext.Default));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ConversationRegistry>();
builder.Services.AddSingleton<ChatRateLimits>();
builder.Services.AddHostedService<ConversationSweeper>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // The container port is published on the host loopback only, so nginx is the only possible caller.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();

app.Use(async (context, next) =>
{
    var socketScheme = context.Request.IsHttps ? "wss" : "ws";
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy =
        $"default-src 'self'; connect-src 'self' {socketScheme}://{context.Request.Host}; img-src 'self' data:; " +
        "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

app.MapGet("/healthz", () => "ok");
app.MapHub<ChatHub>("/hub");

await app.RunAsync();
return 0;
