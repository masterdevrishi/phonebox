using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>
/// NANDI AI: its server status is read with a bearer key only while a Pushed value widget (or a rule) uses the key
/// "nandi", only the fields that widget shows are kept, and the key never leaves this computer except for its own address.
/// </summary>
public sealed class NandiTests
{
    private const string Sample = """
        { "title": "NANDI · Servers", "icon": "🖥️", "value": "1 critical · 1 warning", "sub": "4 servers checked at 22:46",
          "level": "error", "secret": "never shown",
          "items": [ { "label": "NANDI AI", "value": "Up · 105 ms · SSL 59 d", "level": "ok", "url": "https://nandi.example" },
                     { "label": "Pabitra ERP", "value": "1 critical", "level": "error" },
                     { "label": "Odd", "value": "x", "level": "purple" },
                     42, [ "nested" ], "plain text" ],
          "summary": { "status": "critical" } }
        """;

    [Fact(DisplayName = "NANDI needs an https address and a key; the interval stays between 60 s and an hour")]
    public void ConfigRules()
    {
        var c = NandiConfig.Normalized(new NandiConfig { Enabled = true, Url = " https://nandi.example/api/status/servers ", Token = "  abc  ", EverySec = 5 });
        Assert.Equal("https://nandi.example/api/status/servers", c.Url);
        Assert.Equal("abc", c.Token);
        Assert.Equal(NandiConfig.MinEverySec, c.EverySec);
        Assert.True(c.Configured);
        Assert.Equal(NandiConfig.MaxEverySec, NandiConfig.Normalized(new NandiConfig { EverySec = 99999 }).EverySec);
        Assert.Equal(NandiConfig.DefaultEverySec, NandiConfig.Normalized(new NandiConfig { EverySec = 0 }).EverySec);
        Assert.Null(NandiConfig.Normalized(new NandiConfig { Url = "http://nandi.example/api/status/servers" }).Url);
        Assert.Null(NandiConfig.Normalized(new NandiConfig { Url = "https://user:pass@nandi.example/" }).Url);
        Assert.Null(NandiConfig.Normalized(new NandiConfig { Token = "a\nb" }).Token);
        Assert.False(NandiConfig.Normalized(new NandiConfig { Enabled = true, Url = "https://nandi.example/" }).Configured); // no key
        Assert.False(NandiConfig.Normalized(new NandiConfig { Url = "https://nandi.example/", Token = "k" }).Configured); // switched off
        Assert.NotNull(NandiConfig.Invalid(new NandiConfig { Url = "http://nandi.example/" }));
        Assert.Null(NandiConfig.Invalid(new NandiConfig { Url = "" }));
        Assert.Null(NandiConfig.Invalid(new NandiConfig { Url = "https://nandi.example/" }));
    }

    [Fact(DisplayName = "The settings page never gets the key, and a save without it keeps it only for the same address")]
    public void KeyIsWriteOnly()
    {
        var settings = JsonNode.Parse("""{ "nandi": { "enabled": true, "url": "https://nandi.example/s", "token": "s3cret" } }""")!.AsObject();
        NandiConfig.Redact(settings);
        Assert.DoesNotContain("s3cret", settings.ToJsonString());
        Assert.True(settings["nandi"]!["tokenSet"]!.GetValue<bool>());

        var stored = new NandiConfig { Url = "https://nandi.example/s", Token = "s3cret" };
        var same = new AgentConfig { Nandi = new() { Url = "https://NANDI.example/s/" } };
        Assert.True(NandiConfig.KeepToken(same, stored));
        Assert.Equal("s3cret", same.Nandi.Token);

        var moved = new AgentConfig { Nandi = new() { Url = "https://elsewhere.example/s" } };
        Assert.False(NandiConfig.KeepToken(moved, stored));
        Assert.Null(moved.Nandi.Token);

        var cleared = new AgentConfig { Nandi = new() { Url = "https://nandi.example/s", Token = "" } };
        Assert.False(NandiConfig.KeepToken(cleared, stored));
        Assert.Null(NandiConfig.Normalized(cleared.Nandi).Token);
    }

    [Fact(DisplayName = "Only the fields the Pushed value widget shows are kept, cut to size")]
    public void CleanKeepsWhatTheWidgetShows()
    {
        using var doc = JsonDocument.Parse(Sample);
        var clean = NandiMonitor.Clean(doc.RootElement)!.Value;
        var text = clean.GetRawText();
        Assert.DoesNotContain("never shown", text);
        Assert.DoesNotContain("https://", text);
        Assert.DoesNotContain("summary", text);
        Assert.Equal("error", clean.GetProperty("level").GetString());
        Assert.Equal("NANDI · Servers", clean.GetProperty("title").GetString());
        var items = clean.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(4, items.Count); // the number and the nested list are dropped
        Assert.Equal("NANDI AI", items[0].GetProperty("label").GetString());
        Assert.Equal("ok", items[0].GetProperty("level").GetString());
        Assert.False(items[2].TryGetProperty("level", out _)); // not ok, warn or error
        Assert.Equal("plain text", items[3].GetString());

        using var big = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            value = new string('x', 500),
            items = Enumerable.Range(0, 50).Select(i => new { label = "server " + i, value = "Up" }),
        }));
        var cut = NandiMonitor.Clean(big.RootElement)!.Value;
        Assert.Equal(NandiMonitor.MaxValue, cut.GetProperty("value").GetString()!.Length);
        Assert.EndsWith("…", cut.GetProperty("value").GetString());
        Assert.Equal(NandiMonitor.MaxItems, cut.GetProperty("items").GetArrayLength());

        using var notStatus = JsonDocument.Parse("""{ "message": "Unauthenticated." }""");
        Assert.Null(NandiMonitor.Clean(notStatus.RootElement));
        using var list = JsonDocument.Parse("[1, 2]");
        Assert.Null(NandiMonitor.Clean(list.RootElement));
    }

    [Fact(DisplayName = "A read sends the key as a bearer header and reports only the kind of a failure")]
    public async Task Reads()
    {
        await using var nandi = new FakeNandi();
        using var http = NandiMonitor.NewClient();

        var (ok, kind) = await NandiMonitor.ReadAsync(http, nandi.Url("/status"), "s3cret", CancellationToken.None);
        Assert.Null(kind);
        Assert.Equal("NANDI · Servers", ok!.Value.GetProperty("title").GetString());
        Assert.Equal("Bearer s3cret", nandi.Auth.Single());

        Assert.Equal("auth", (await NandiMonitor.ReadAsync(http, nandi.Url("/status"), "wrong", CancellationToken.None)).Kind);
        Assert.Equal("status", (await NandiMonitor.ReadAsync(http, nandi.Url("/503"), "s3cret", CancellationToken.None)).Kind);
        Assert.Equal("json", (await NandiMonitor.ReadAsync(http, nandi.Url("/html"), "s3cret", CancellationToken.None)).Kind);
        Assert.Equal("json", (await NandiMonitor.ReadAsync(http, nandi.Url("/big"), "s3cret", CancellationToken.None)).Kind);
        Assert.Equal("timeout", (await NandiMonitor.ReadAsync(http, nandi.Url("/stall"), "s3cret", CancellationToken.None, TimeSpan.FromMilliseconds(300))).Kind);

        // a redirect is not followed: the key must not go to another address
        var count = nandi.Auth.Count;
        Assert.Equal("status", (await NandiMonitor.ReadAsync(http, nandi.Url("/moved"), "s3cret", CancellationToken.None)).Kind);
        Assert.Equal(count + 1, nandi.Auth.Count);
    }

    [Fact(DisplayName = "NANDI is read only while a Pushed value widget or an enabled rule uses the key nandi")]
    public void InUse()
    {
        AgentConfig Config(string widgets, string rules = "[]", bool pageEnabled = true)
        {
            var c = JsonSerializer.Deserialize<AgentConfig>($$"""
                { "rules": {{rules}},
                  "pages": [ { "id": "p", "title": "P", "enabled": {{(pageEnabled ? "true" : "false")}}, "widgets": [ {{widgets}} ] } ] }
                """, ConfigStore.ReadOpts)!;
            return c;
        }
        const string nandiWidget = """{ "type": "push", "x": 0, "y": 0, "w": 4, "h": 3, "options": { "key": "nandi" } }""";
        const string otherWidget = """{ "type": "push", "x": 0, "y": 0, "w": 4, "h": 3, "options": { "key": "backup" } }""";
        Assert.True(NandiMonitor.InUse(Config(nandiWidget)));
        Assert.False(NandiMonitor.InUse(Config(otherWidget)));
        Assert.False(NandiMonitor.InUse(Config(nandiWidget, pageEnabled: false)));
        Assert.True(NandiMonitor.InUse(Config(otherWidget, """[ { "name": "N", "when": "push", "match": "nandi", "then": "notify" } ]""")));
        Assert.False(NandiMonitor.InUse(Config(otherWidget, """[ { "name": "N", "enabled": false, "when": "push", "match": "nandi", "then": "notify" } ]""")));
    }

    [Fact(DisplayName = "When NANDI cannot be read the widget says what went wrong, without the address")]
    public void Unreachable()
    {
        var auth = NandiMonitor.Unreachable("auth");
        Assert.Equal("Key refused", auth.GetProperty("value").GetString());
        Assert.Equal("error", auth.GetProperty("level").GetString());
        Assert.Equal("Unreachable", NandiMonitor.Unreachable("dns").GetProperty("value").GetString());
    }

    [Fact(DisplayName = "The WHM accounts are read beside the status address, on the same NANDI")]
    public void WhmAddress()
    {
        Assert.Equal("https://nandi.example/api/status/whm", NandiConfig.WhmUrl("https://nandi.example/api/status/servers"));
        Assert.Equal("https://nandi.example/api/status/whm", NandiConfig.WhmUrl("https://nandi.example/api/status/servers/"));
        Assert.Equal("https://nandi.example/api/status/whm", NandiConfig.WhmUrl("https://nandi.example/api/status/servers?x=1#y"));
        Assert.Equal("https://nandi.example:8443/nandi/api/status/whm", NandiConfig.WhmUrl("https://nandi.example:8443/nandi/api/status/servers"));
        Assert.Equal("https://nandi.example/whm", NandiConfig.WhmUrl("https://nandi.example/"));
        Assert.Null(NandiConfig.WhmUrl("http://nandi.example/api/status/servers"));
        Assert.Null(NandiConfig.WhmUrl(null));

        var n = NandiConfig.Normalized(new NandiConfig { Enabled = true, Url = "https://nandi.example/api/status/servers", Token = "k" });
        Assert.Equal("https://nandi.example/api/status/servers", NandiMonitor.Servers.Address(n));
        Assert.Equal("https://nandi.example/api/status/whm", NandiMonitor.WhmAccounts.Address(n));
        Assert.Equal(NandiConfig.WhmPushKey, NandiMonitor.WhmAccounts.Key);
        Assert.True(PushStore.ValidKey(NandiConfig.WhmPushKey));
    }

    [Fact(DisplayName = "The WHM accounts are read only while a widget or an enabled rule uses the key nandi_whm")]
    public void WhmInUse()
    {
        AgentConfig Config(string key, string rules = "[]") => JsonSerializer.Deserialize<AgentConfig>($$"""
            { "rules": {{rules}},
              "pages": [ { "id": "p", "title": "P", "enabled": true, "widgets": [ { "type": "push", "x": 0, "y": 0, "w": 4, "h": 3, "options": { "key": "{{key}}" } } ] } ] }
            """, ConfigStore.ReadOpts)!;
        Assert.True(NandiMonitor.InUse(Config("nandi_whm"), NandiConfig.WhmPushKey));
        Assert.False(NandiMonitor.InUse(Config("nandi_whm"))); // the server status is not read for it
        Assert.False(NandiMonitor.InUse(Config("nandi"), NandiConfig.WhmPushKey));
        Assert.True(NandiMonitor.InUse(Config("other", """[ { "name": "W", "when": "push", "match": "nandi_whm", "then": "notify" } ]"""), NandiConfig.WhmPushKey));
    }

    [Fact(DisplayName = "When the WHM accounts cannot be read their widget says so under its own title")]
    public void WhmUnreachable()
    {
        var whm = NandiMonitor.Unreachable("status", NandiMonitor.WhmAccounts);
        Assert.Equal("NANDI · WHM accounts", whm.GetProperty("title").GetString());
        Assert.Equal("Unreachable", whm.GetProperty("value").GetString());
        Assert.Contains("up to date", whm.GetProperty("sub").GetString());
        Assert.Equal("NANDI · Servers", NandiMonitor.Unreachable("status").GetProperty("title").GetString());
    }

    [Fact(DisplayName = "The settings page gets each read's state, the WHM accounts' under whm")]
    public void StatusShape()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var both = new NandiStatus("ok", null, 1) { Whm = new("error", "status", 2) };
        var json = JsonNode.Parse(JsonSerializer.Serialize(both, web))!;
        Assert.Equal("ok", json["state"]!.GetValue<string>());
        Assert.Equal("status", json["whm"]!["errorKind"]!.GetValue<string>());
        Assert.Null(json["whm"]!["whm"]);
    }

    [Fact(DisplayName = "A WHM accounts panel from NANDI keeps its lines and levels")]
    public void CleanKeepsWhmPanel()
    {
        using var doc = JsonDocument.Parse("""
            { "title": "NANDI · WHM accounts", "icon": "🗄️", "value": "12 active · 1 suspended", "sub": "2 need a look · synced 14 Dec 09:00",
              "level": "error",
              "items": [ { "label": "late.example", "value": "512 MB / 3 GB (17%) · renewal passed 11 Dec (3 d ago)", "level": "error" },
                         { "label": "owing.example", "value": "Suspended: Unpaid · 300 MB of unlimited", "level": "warn" } ],
              "summary": { "accounts": 13 } }
            """);
        var clean = NandiMonitor.Clean(doc.RootElement)!.Value;
        Assert.Equal("12 active · 1 suspended", clean.GetProperty("value").GetString());
        Assert.Equal(2, clean.GetProperty("items").GetArrayLength());
        Assert.Equal("warn", clean.GetProperty("items")[1].GetProperty("level").GetString());
        Assert.False(clean.TryGetProperty("summary", out _));
    }

    /// <summary>A small stand-in for NANDI's status address on loopback.</summary>
    private sealed class FakeNandi : IAsyncDisposable
    {
        private readonly HttpListener _server = TestPorts.Listen();
        private readonly Task _loop;
        private readonly ConcurrentQueue<string?> _auth = new();
        public List<string?> Auth => [.. _auth];

        public FakeNandi() => _loop = Task.Run(Serve);

        public string Url(string path) => _server.Prefixes.Single().TrimEnd('/') + path;

        private async Task Serve()
        {
            while (_server.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _server.GetContextAsync(); } catch { return; }
                var path = ctx.Request.Url!.AbsolutePath;
                var auth = ctx.Request.Headers["Authorization"];
                _auth.Enqueue(auth);
                var res = ctx.Response;
                var body = Sample;
                if (path == "/stall")
                {
                    _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(5)); try { res.Close(); } catch { } });
                    continue;
                }
                if (auth != "Bearer s3cret") { res.StatusCode = 401; body = """{ "message": "Unauthenticated." }"""; }
                else switch (path)
                {
                    case "/503": res.StatusCode = 503; body = "down"; break;
                    case "/html": body = "<html>Login</html>"; break;
                    case "/big": body = "{ \"value\": \"" + new string('x', NandiMonitor.MaxBodyBytes) + "\" }"; break;
                    case "/moved": res.StatusCode = 302; res.RedirectLocation = "/status"; body = ""; break;
                }
                var bytes = Encoding.UTF8.GetBytes(body);
                try { if (bytes.Length > 0) await res.OutputStream.WriteAsync(bytes); res.Close(); } catch { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            try { _server.Close(); } catch (HttpListenerException) { }
            try { await _loop; } catch { }
        }
    }
}
