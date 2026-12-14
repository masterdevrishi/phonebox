using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PhoneBox.Agent;

/// <summary>
/// What the settings page shows about NANDI: whether it is read, how the last read went and when, for the server status
/// and, in <see cref="Whm"/>, for the WHM accounts. Never the address or the key.
/// </summary>
public sealed record NandiStatus(string State, string? ErrorKind, long? Checked)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NandiStatus? Whm { get; init; }
}

/// <summary>
/// Reads NANDI AI's server status (GET with the bearer key) every <see cref="NandiConfig.EverySec"/> seconds, only while it
/// is switched on and a Pushed value widget with the key <see cref="NandiConfig.PushKey"/> is on an enabled page (or an
/// enabled rule watches that key), and puts it in the push store. The WHM accounts (<see cref="NandiConfig.WhmUrl"/>, key
/// <see cref="NandiConfig.WhmPushKey"/>) are read the same way, on their own, only while their key is used. Only the
/// fields the Pushed value widget shows are kept, cut to size. Redirects are not followed, so the key goes to the saved
/// address (and the WHM address beside it) and nowhere else. A failed read keeps the last status for one more try; after
/// that the widget says NANDI cannot be reached. Only the kind of a failure is logged: its text can name the address.
/// </summary>
public sealed class NandiMonitor(ConfigStore config, PushStore push, ILogger<NandiMonitor> log) : BackgroundService
{
    internal const string Off = "off", Idle = "idle", Ok = "ok", Failed = "error";
    internal const int MaxBodyBytes = 64 * 1024, MaxItems = 30, MaxLabel = 60, MaxValue = 90, MaxTitle = 60, MaxSub = 120;
    internal static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(15);
    private static readonly HashSet<string> Levels = ["ok", "warn", "error"];

    /// <summary>One thing read from NANDI: the pushed value it fills, where it is read and what its widget says when it cannot be.</summary>
    internal sealed record Feed(string Key, string Name, string Title, string Icon, Func<NandiConfig, string?> Address);

    internal static readonly Feed Servers = new(NandiConfig.PushKey, "servers", "NANDI · Servers", "🖥️", n => n.Url);
    internal static readonly Feed WhmAccounts = new(NandiConfig.WhmPushKey, "WHM accounts", "NANDI · WHM accounts", "🗄️", n => NandiConfig.WhmUrl(n.Url));
    internal static readonly Feed[] Feeds = [Servers, WhmAccounts];

    /// <summary>For tests: how often the settings are read again, and a read interval below the settings' minimum.</summary>
    internal TimeSpan ConfigCheck { get; init; } = TimeSpan.FromSeconds(2);
    internal TimeSpan? CheckEvery { get; init; }

    private sealed class FeedState
    {
        public string? Signature;
        public DateTimeOffset Due = DateTimeOffset.MinValue;
        public int Failures;
        public volatile NandiStatus Status = new(Off, null, null);
    }

    private readonly FeedState _servers = new(), _whm = new();
    private FeedState StateOf(Feed f) => f == Servers ? _servers : _whm;

    /// <summary>The server status's read, with the WHM accounts' read in <see cref="NandiStatus.Whm"/>.</summary>
    public NandiStatus Status => _servers.Status with { Whm = _whm.Status };

    /// <summary>Whether a Pushed value widget on an enabled page (or in an enabled Smart Stack), or an enabled rule, uses NANDI's server status key.</summary>
    internal static bool InUse(AgentConfig c) => InUse(c, NandiConfig.PushKey);

    /// <summary>Whether a Pushed value widget on an enabled page (or in an enabled Smart Stack), or an enabled rule, uses this key.</summary>
    internal static bool InUse(AgentConfig c, string key) =>
        c.Widgets(enabledPagesOnly: true).Any(w => w.Type == "push" && string.Equals(w.Str("key")?.Trim(), key, StringComparison.Ordinal))
        || c.Rules.Any(r => r.Enabled && r.When == "push" && string.Equals(r.Match?.Trim(), key, StringComparison.Ordinal));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var http = NewClient();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var all = config.Get();
                foreach (var feed in Feeds) await StepAsync(http, feed, all, ct);
                await Task.Delay(ConfigCheck, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>One look at one feed: reads it when it is due, or notes why it is not read.</summary>
    private async Task StepAsync(HttpClient http, Feed feed, AgentConfig all, CancellationToken ct)
    {
        var n = all.Nandi;
        var st = StateOf(feed);
        var url = n.Configured ? feed.Address(n) : null;
        if (url is null || !InUse(all, feed.Key))
        {
            st.Status = new(url is not null ? Idle : Off, null, null);
            st.Signature = null;
            return;
        }
        // a new address, key or interval reads at once
        var sig = JsonSerializer.Serialize(new[] { url, n.Token, n.EverySec.ToString() });
        if (sig != st.Signature) { st.Signature = sig; st.Due = DateTimeOffset.MinValue; st.Failures = 0; }
        if (DateTimeOffset.UtcNow < st.Due) return;

        var (payload, kind) = await ReadAsync(http, url, n.Token!, ct);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (payload is { } p)
        {
            if (st.Status.State != Ok) log.LogInformation("NANDI {Feed}: read", feed.Name);
            st.Failures = 0;
            st.Status = new(Ok, null, now);
            if (push.Set(feed.Key, p, null) is { } err) log.LogWarning("NANDI {Feed} not shown: {Err}", feed.Name, err);
        }
        else
        {
            st.Failures++;
            if (st.Status.ErrorKind != kind) log.LogWarning("NANDI {Feed}: {Kind}", feed.Name, kind); // never the address or the key
            st.Status = new(Failed, kind, now);
            // one failed read keeps the last status; the second, or a first with nothing shown yet, says so
            if (st.Failures >= 2 || push.Get(feed.Key) is null)
                push.Set(feed.Key, Unreachable(kind!, feed), null);
        }
        st.Due = DateTimeOffset.UtcNow + (CheckEvery ?? TimeSpan.FromSeconds(n.EverySec));
    }

    /// <summary>One read: the cleaned status, or null with the kind of the failure (auth, status, json, tls, dns, refused, timeout, other).</summary>
    internal static async Task<(JsonElement? Payload, string? Kind)> ReadAsync(HttpClient http, string url, string token, CancellationToken ct, TimeSpan? limit = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limit ?? ReadLimit);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new("Bearer", token);
            req.Headers.Accept.ParseAdd("application/json");
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (null, "auth");
            if (res.StatusCode != HttpStatusCode.OK) return (null, "status");
            await using var body = await res.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[MaxBodyBytes + 1];
            var read = 0;
            while (read < buffer.Length && await body.ReadAsync(buffer.AsMemory(read), deadline.Token) is var got and > 0) read += got;
            if (read > MaxBodyBytes) return (null, "json");
            try
            {
                using var doc = JsonDocument.Parse(buffer.AsMemory(0, read));
                return Clean(doc.RootElement) is { } clean ? (clean, null) : (null, "json");
            }
            catch (JsonException) { return (null, "json"); }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, deadline.IsCancellationRequested ? "timeout" : WebsiteMonitor.ErrorKind(e));
        }
    }

    /// <summary>
    /// The part of NANDI's answer the Pushed value widget shows: title, value, sub, icon, level and up to
    /// <see cref="MaxItems"/> items of label, value and level, each cut to size; null when it is not such an object.
    /// </summary>
    internal static JsonElement? Clean(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var o = new JsonObject();
        if (Text(e, "title", MaxTitle) is { } title) o["title"] = title;
        if (Text(e, "icon", 8) is { } icon) o["icon"] = icon;
        if (e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)) o["value"] = d;
        else if (Text(e, "value", MaxValue) is { } value) o["value"] = value;
        if (Text(e, "sub", MaxSub) is { } sub) o["sub"] = sub;
        if (Level(e) is { } level) o["level"] = level;
        if (e.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            var list = new JsonArray();
            foreach (var it in items.EnumerateArray())
            {
                if (list.Count >= MaxItems) break;
                if (it.ValueKind == JsonValueKind.String) { if (Cut(it.GetString(), MaxValue) is { } s) list.Add(s); continue; }
                if (it.ValueKind != JsonValueKind.Object) continue;
                var row = new JsonObject();
                if (Text(it, "label", MaxLabel) is { } label) row["label"] = label;
                if (Text(it, "value", MaxValue) is { } iv) row["value"] = iv;
                if (Level(it) is { } il) row["level"] = il;
                if (row.Count > 0) list.Add(row);
            }
            o["items"] = list;
        }
        if (!o.ContainsKey("value") && !o.ContainsKey("items")) return null;
        return JsonSerializer.SerializeToElement(o);
    }

    /// <summary>What the widget shows once NANDI cannot be read: what went wrong, in a few words.</summary>
    internal static JsonElement Unreachable(string kind, Feed? feed = null) => JsonSerializer.SerializeToElement(new JsonObject
    {
        ["title"] = (feed ?? Servers).Title,
        ["icon"] = (feed ?? Servers).Icon,
        ["value"] = kind switch { "auth" => "Key refused", "json" => "Unreadable answer", _ => "Unreachable" },
        ["sub"] = kind switch
        {
            "auth" => "Check the NANDI key in Settings › General › NANDI AI",
            "status" => feed == WhmAccounts ? "NANDI answered with an error. Is NANDI up to date?" : "NANDI answered with an error",
            "tls" => "NANDI's certificate was not accepted",
            "dns" => "NANDI's address was not found",
            "timeout" => "NANDI did not answer in time",
            _ => "NANDI could not be read",
        },
        ["level"] = "error",
    });

    private static string? Text(JsonElement e, string name, int max)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => Cut(v.GetString(), max),
            JsonValueKind.Number => Cut(v.GetRawText(), max),
            _ => null,
        };
    }

    private static string? Level(JsonElement e) =>
        e.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.String && l.GetString() is { } s && Levels.Contains(s) ? s : null;

    private static string? Cut(string? text, int max)
    {
        var t = new StringBuilder();
        foreach (var ch in text ?? "") if (!char.IsControl(ch)) t.Append(ch);
        var s = t.ToString().Trim();
        if (s.Length == 0) return null;
        if (s.Length <= max) return s;
        var end = max - 1;
        if (char.IsHighSurrogate(s[end - 1])) end--; // never split an emoji in two
        return s[..end].TrimEnd() + "…";
    }

    /// <summary>No cookies, no redirects (the key must not follow one), the certificate checked as the system does.</summary>
    internal static HttpClient NewClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PhoneBox/" + AppPaths.Version);
        return http;
    }
}
