using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using RulesDesk;

internal static class FoundryChecks
{
    private const string Origin = "http://127.0.0.1:18000";

    public static async Task RunAsync()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var clock = new BridgeClock();
        await using var bridge = new FoundryBridge(port, clock);
        await bridge.StartAsync(Origin + "/game");
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        const string world = "mcp-disposable";
        string code = bridge.Snapshot().Code!;
        using var foreign = await Post("/pair", new { code, world }, origin: "https://other.example");
        Require(foreign.StatusCode == HttpStatusCode.Forbidden, "Foreign origin was not denied.");
        using var wrong = await Post("/pair", new { code = "000000000000", world });
        Require(wrong.StatusCode == HttpStatusCode.Unauthorized, "Wrong code was not rejected.");
        using var paired = await Post("/pair", new { code, world });
        paired.EnsureSuccessStatusCode();
        bool scheduled = false;
        Require(!bridge.TryBeginUpdate(() => scheduled = true) && !scheduled,
            "A paired session must prevent scheduling a desktop update.");
        using var pairingJson = JsonDocument.Parse(await paired.Content.ReadAsStringAsync());
        string session = pairingJson.RootElement.GetProperty("token").GetString()!;
        using var second = await Post("/pair", new { code, world });
        Require(second.StatusCode == HttpStatusCode.Conflict, "A second tab paired without disconnecting the first.");
        using var anonymous = await Post("/poll", new { world });
        Require(anonymous.StatusCode == HttpStatusCode.Unauthorized, "Unauthenticated polling exposed the queue.");
        var card = new FoundryCard(Guid.NewGuid(), "Stand", "Player Core", "Stand from prone.", "https://2e.aonprd.com/Actions.aspx?ID=2303");
        Require(bridge.Send(card, live: true), "Live card was not queued.");
        Require(bridge.Send(card with { Id = Guid.NewGuid() }, live: false), "Search card was not queued.");
        using var first = await Post("/poll", new { world }, session);
        var firstBody = await Read(first);
        var cards = firstBody.GetProperty("cards");
        Require(cards.GetArrayLength() == 2 && cards[0].GetProperty("live").GetBoolean()
            && !cards[1].GetProperty("live").GetBoolean(), "The queue must distinguish live cards from manual cards.");
        using var retry = await Post("/poll", new { world }, session);
        Require((await Read(retry)).GetProperty("cards")[0].GetProperty("card").GetProperty("id").GetGuid() == card.Id,
            "Retry must return the same card ID.");
        using var ack = await Post("/poll", new { world, seen = new[] { card.Id } }, session);
        Require((await Read(ack)).GetProperty("cards").GetArrayLength() == 1, "Acknowledged card was not removed.");
        using var changed = await Post("/poll", new { world = "other-world" }, session);
        Require(changed.StatusCode == HttpStatusCode.Conflict && !bridge.Snapshot().Connected
            && !bridge.Send(card, live: false), "Changing worlds must invalidate the pairing.");
        bridge.RenewCode();
        string staleCode = bridge.Snapshot().Code!;
        clock.Now += TimeSpan.FromMinutes(6);
        using var expired = await Post("/pair", new { world, code = staleCode });
        Require(expired.StatusCode == HttpStatusCode.Unauthorized, "An expired code should be rejected.");
        bridge.RenewCode();
        string unusedCode = bridge.Snapshot().Code!;
        Require(bridge.TryBeginUpdate(() => scheduled = true) && scheduled,
            "An unpaired bridge should allow scheduling a desktop update.");
        using var duringUpdate = await Post("/pair", new { world, code = unusedCode });
        Require(duringUpdate.StatusCode == HttpStatusCode.Unauthorized,
            "Pairing must not begin while the desktop is restarting.");
        Console.WriteLine("PASS Foundry bridge pairing, retry, acknowledgement, world isolation and update deferral");

        Task<HttpResponseMessage> Post(string path, object value, string? token = null, string origin = Origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(value) };
            request.Headers.Add("Origin", origin);
            if (token is not null)
                request.Headers.Authorization = new("Bearer", token);
            return http.SendAsync(request);
        }

        static async Task<JsonElement> Read(HttpResponseMessage response)
        {
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.Clone();
        }
    }

    public static async Task RunFixtureAsync()
    {
        await using var bridge = new FoundryBridge();
        await bridge.StartAsync(Origin);
        Console.WriteLine(bridge.Snapshot().Code);
        while (await Console.In.ReadLineAsync() is { } line && line != "stop")
        {
            if (line == "renew")
            {
                bridge.RenewCode();
                Console.WriteLine(bridge.Snapshot().Code);
                continue;
            }
            var card = JsonSerializer.Deserialize<FoundryDelivery>(line, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Console.WriteLine(card is not null && bridge.Send(card.Card, card.Live) ? "queued" : "disconnected");
        }
    }

    private static void Require(bool passed, string message)
    {
        if (!passed)
            throw new InvalidOperationException(message);
    }

    private sealed class BridgeClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
