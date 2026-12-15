using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PhoneBox.Agent;

/// <summary>
/// NANDI AI (Settings › General › NANDI AI): the server status of a NANDI installation, read from its status address
/// with a bearer key and shown by a Pushed value widget with the key <see cref="PushKey"/>, and the hosting accounts of
/// Pabitra ERP's WHM list, read from the address next to it (<see cref="WhmUrl"/>) with the same key and shown by a
/// Pushed value widget with the key <see cref="WhmPushKey"/>. Off by default. The address and the key stay on this
/// computer: the key is write-only for the settings page, never logged and never sent to the phone, and it is only ever
/// sent to the address it was saved with and the WHM address beside it on the same NANDI.
/// </summary>
public sealed class NandiConfig
{
    /// <summary>The pushed value the status goes to; a Pushed value widget with this key shows it.</summary>
    public const string PushKey = "nandi";
    /// <summary>The pushed value the WHM accounts go to; a Pushed value widget with this key shows them.</summary>
    public const string WhmPushKey = "nandi_whm";
    public const int DefaultEverySec = 120, MinEverySec = 60, MaxEverySec = 3600;
    internal const int MaxUrl = 2048, MaxToken = 512;

    /// <summary>Only <c>true</c> turns it on; any other value a hand edit leaves turns it off.</summary>
    [JsonConverter(typeof(OptInBoolJsonConverter))]
    public bool Enabled { get; set; }
    /// <summary>The status address, such as https://nandi.example.com/api/status/servers. Only https.</summary>
    public string? Url { get; set; }
    /// <summary>NANDI's status key (NANDI_STATUS_TOKEN in its .env). The settings page may write it but never reads it.</summary>
    public string? Token { get; set; }
    /// <summary>Seconds between two reads, 120 by default and never less than 60 (NANDI keeps its own result for a minute).</summary>
    public int EverySec { get; set; } = DefaultEverySec;

    [JsonIgnore] public bool Configured => Enabled && Url is not null && !string.IsNullOrEmpty(Token);

    internal static NandiConfig Normalized(NandiConfig? c)
    {
        c ??= new();
        c.EverySec = c.EverySec <= 0 ? DefaultEverySec : Math.Clamp(c.EverySec, MinEverySec, MaxEverySec);
        c.Url = CleanUrl(c.Url);
        var token = c.Token?.Trim();
        c.Token = string.IsNullOrEmpty(token) || token.Length > MaxToken || token.Any(char.IsControl) ? null : token;
        return c;
    }

    /// <summary>
    /// NANDI's WHM accounts address: the status address with its last part replaced by "whm", on the same host, so
    /// https://nandi.example.com/api/status/servers gives https://nandi.example.com/api/status/whm. Null without a usable
    /// status address.
    /// </summary>
    internal static string? WhmUrl(string? statusUrl)
    {
        if (CleanUrl(statusUrl) is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        var whm = new UriBuilder(uri) { Path = path[..(path.LastIndexOf('/') + 1)] + "whm", Query = "", Fragment = "" }.Uri;
        return whm.Host == uri.Host && whm.Scheme == Uri.UriSchemeHttps ? whm.AbsoluteUri : null;
    }

    /// <summary>
    /// NANDI's voice address: on the same host as the status address, /api/voice/ask in place of /api/status/…, so
    /// https://nandi.example.com/api/status/servers gives https://nandi.example.com/api/voice/ask (a NANDI under a folder,
    /// such as /nandi/api/status/servers, gives /nandi/api/voice/ask). Null without a usable status address.
    /// </summary>
    internal static string? VoiceUrl(string? statusUrl)
    {
        if (CleanUrl(statusUrl) is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        var at = path.LastIndexOf("/status/", StringComparison.OrdinalIgnoreCase);
        // without /status/ in it, the address's folder stands for /api: …/x/servers gives …/x/voice/ask
        var root = at >= 0 ? path[..(at + 1)] : path[..(path.LastIndexOf('/') + 1)];
        var voice = new UriBuilder(uri) { Path = root + "voice/ask", Query = "", Fragment = "" }.Uri;
        return voice.Host == uri.Host && voice.Scheme == Uri.UriSchemeHttps ? voice.AbsoluteUri : null;
    }

    /// <summary>The error a save shows for an address that cannot be used, so it is not dropped silently; null when it is fine.</summary>
    internal static string? Invalid(NandiConfig? c) =>
        c?.Url is { } url && !string.IsNullOrWhiteSpace(url) && CleanUrl(url) is null
            ? "The NANDI status address must be an https address, such as https://nandi.example.com/api/status/servers"
            : null;

    /// <summary>An absolute https address with a host and no user name or password in it; null for anything else.</summary>
    internal static string? CleanUrl(string? text) =>
        WebsiteConfig.CleanUrl(text) is { } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : null;

    /// <summary>The settings page's copy: "tokenSet" instead of the key, as for the Slack token.</summary>
    internal static void Redact(JsonObject config)
    {
        if (config["nandi"] is not JsonObject nandi) return;
        var set = nandi["token"] is JsonValue v && v.TryGetValue<string>(out var k) && k.Length > 0;
        nandi.Remove("token");
        nandi["tokenSet"] = set;
    }

    /// <summary>
    /// A save without a key (the page never had it) keeps the stored one, but only for the address it was saved with, so a
    /// save that changes the address cannot have the key sent somewhere else; "" clears it.
    /// </summary>
    internal static bool KeepToken(AgentConfig? proposed, NandiConfig stored)
    {
        if (proposed?.Nandi is not { Token: null } nandi || string.IsNullOrEmpty(stored.Token)) return false;
        if (!SettingsSecrets.SameAddress(nandi.Url, stored.Url)) return false;
        nandi.Token = stored.Token;
        return true;
    }
}
