using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace RulesDesk;

internal sealed record FoundryCard(Guid Id, string Title, string Source, string Summary, string Url)
{
    public static FoundryCard From(RuleReference reference) =>
        new(Guid.NewGuid(), Limit(reference.Title, 200), Limit(reference.Source, 200),
            Limit(reference.DisplaySummary, 1000), reference.Url.AbsoluteUri);

    private static string Limit(string text, int length) => text.Length <= length ? text : text[..length];
}

internal sealed record FoundryDelivery(FoundryCard Card, bool Live);

internal sealed class FoundryBridge : IAsyncDisposable
{
    internal const int DefaultPort = 42719;
    private readonly Lock gate = new();
    private readonly List<FoundryDelivery> pending = [];
    private readonly TimeProvider time;
    private readonly int port;
    private WebApplication? app;
    private string? origin, code, token, world;
    private DateTimeOffset codeUntil, activeUntil;

    public FoundryBridge(int port = DefaultPort, TimeProvider? time = null)
    {
        this.port = port;
        this.time = time ?? TimeProvider.System;
    }

    public bool IsRunning => app is not null;

    public (bool Connected, string? Code, string? World) Snapshot()
    {
        lock (gate)
        {
            Expire();
            return (token is not null, code, world);
        }
    }

    public async Task StartAsync(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback)))
            throw new ArgumentException("Enter the Foundry HTTPS address or the HTTP address of your local Foundry.");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, port);
            options.Limits.MaxRequestBodySize = 4096;
        });
        WebApplication listener = builder.Build();
        listener.Run(HandleAsync);
        origin = uri.GetLeftPart(UriPartial.Authority);
        try
        {
            await listener.StartAsync();
            app = listener;
            RenewCode();
        }
        catch
        {
            await listener.DisposeAsync();
            throw;
        }
    }

    internal bool TryBeginUpdate(Action schedule)
    {
        lock (gate)
        {
            Expire();
            if (token is not null)
                return false;
            schedule();
            code = null;
            return true;
        }
    }

    public void RenewCode()
    {
        lock (gate)
        {
            Expire();
            if (token is not null)
                return;
            code = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
            codeUntil = time.GetUtcNow().AddMinutes(5);
        }
    }

    public bool Send(FoundryCard card, bool live)
    {
        lock (gate)
        {
            Expire();
            if (token is null || card.Url.Length > 2048)
                return false;
            if (pending.Count >= 40)
            {
                if (!live)
                    return false;
                int oldestLive = pending.FindIndex(delivery => delivery.Live);
                if (oldestLive < 0)
                    return false;
                pending.RemoveAt(oldestLive);
            }
            pending.Add(new(card, live));
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (app is { } listener)
        {
            app = null;
            await listener.DisposeAsync();
        }
        lock (gate)
        {
            ClearSession();
            code = null;
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        if (request.Host.Host != "127.0.0.1" || request.Host.Port != port || request.Headers.Origin != origin)
        {
            response.StatusCode = 403;
            return;
        }
        response.Headers.AccessControlAllowOrigin = origin;
        response.Headers.Vary = "Origin";
        if (HttpMethods.IsOptions(request.Method))
        {
            response.Headers.AccessControlAllowMethods = "POST";
            response.Headers.AccessControlAllowHeaders = "Content-Type, Authorization";
            response.StatusCode = 204;
            return;
        }
        if (!HttpMethods.IsPost(request.Method) || (request.Path.Value is not ("/pair" or "/poll" or "/disconnect")))
        {
            response.StatusCode = 404;
            return;
        }
        if (!request.HasJsonContentType())
        {
            response.StatusCode = 415;
            return;
        }

        BridgeRequest? input;
        try { input = await request.ReadFromJsonAsync<BridgeRequest>(context.RequestAborted); }
        catch (JsonException) { response.StatusCode = 400; return; }
        if (input?.World is not { Length: > 0 and <= 128 } || input.Seen?.Length > 40)
        {
            response.StatusCode = 400;
            return;
        }

        object? output = null;
        lock (gate)
        {
            Expire();
            if (request.Path == "/pair")
            {
                if (token is not null)
                    response.StatusCode = 409;
                else if (!SecretEquals(code, input.Code?.Trim().ToUpperInvariant()))
                    response.StatusCode = 401;
                else
                {
                    token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    world = input.World;
                    code = null;
                    activeUntil = time.GetUtcNow().AddSeconds(25);
                    output = new { token };
                }
            }
            else if (!SecretEquals(token, request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal)
                         ? request.Headers.Authorization.ToString()[7..] : null))
            {
                response.StatusCode = 401;
            }
            else if (request.Path == "/disconnect" || world != input.World)
            {
                ClearSession();
                response.StatusCode = request.Path == "/disconnect" ? 204 : 409;
            }
            else
            {
                activeUntil = time.GetUtcNow().AddSeconds(25);
                if (input.Seen is { Length: > 0 })
                    pending.RemoveAll(delivery => input.Seen.Contains(delivery.Card.Id));
                output = new { cards = pending.ToArray() };
            }
        }
        if (output is not null)
            await response.WriteAsJsonAsync(output, context.RequestAborted);
    }

    private void Expire()
    {
        DateTimeOffset now = time.GetUtcNow();
        if (token is not null && now >= activeUntil)
            ClearSession();
        if (code is not null && now >= codeUntil)
            code = null;
    }

    private void ClearSession()
    {
        token = world = null;
        pending.Clear();
    }

    private static bool SecretEquals(string? secret, string? proposed) =>
        secret is not null && proposed is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(proposed));

    private sealed record BridgeRequest(string? World, string? Code, Guid[]? Seen);
}
