using System.Net;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// The voice widget (type <c>ha-voice</c>) set to answer from NANDI AI (its option <c>assistant</c> = <c>nandi</c>): the
/// phone hears the question with its own recognizer, as for Home Assistant, and this sends the text to NANDI's
/// <c>POST /api/voice/ask</c> (<see cref="NandiConfig.VoiceUrl"/>) with the key of Settings › General › NANDI AI, and
/// hands back NANDI's short answer for the phone to show and say. The key and NANDI's address stay on this computer,
/// redirects are not followed, and neither the question nor the answer is logged; only the kind of a failure is.
/// </summary>
public sealed class NandiVoice(ConfigStore config, ILogger<NandiVoice> log) : IDisposable
{
    public const string AssistantOption = "assistant", Assistant = "nandi";
    /** NANDI's application names, for the phone's recognizer to favour when the widget lists none of its own. */
    public static readonly string[] SpokenNames =
        ["Nandi", "NextGen", "NextGen CRM", "NextGen ERP", "Pabitra", "Pabitra ERP", "Whroom", "Sneho", "Sneho Foundation",
         "Chromatics", "AccoliX", "Axiom ERP", "SSRMSD", "Subhajyoti", "Sri Ram Sena", "WHM", "cPanel", "ERP", "CRM"];

    public const int MaxTextChars = 1000, MaxReplyChars = 1500, MaxResponseBytes = 64 * 1024;
    /// <summary>Inside the phone's 40 s: NANDI itself gives the AI 30 s.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(36);

    private readonly HttpClient _http = NewClient();
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Send { get; set; }

    /// <summary>Whether this widget of this phone asks NANDI instead of Home Assistant.</summary>
    public bool Handles(string? deviceId, string? widget) =>
        PanelWidgets.Find(config.Get(), deviceId, widget, HomeAssistant.VoiceWidgetType) is { } w
        && string.Equals(w.Str(AssistantOption)?.Trim(), Assistant, StringComparison.OrdinalIgnoreCase);

    public async Task<HaConversationResult> AskAsync(string? deviceId, string? widget, string? text, CancellationToken ct)
    {
        var cfg = config.Get();
        var w = PanelWidgets.Find(cfg, deviceId, widget, HomeAssistant.VoiceWidgetType);
        if (w is null) return new(403, "this voice widget is not on an enabled page");
        if (w.Bool("control") != true) return new(403, "Turn on “Allow voice requests to Home Assistant from the phone” in this widget’s settings (it covers NANDI too)");

        var question = Line(text);
        if (question.Length == 0) return new(400, "Nothing was heard. Tap and speak again");
        if (question.Length > MaxTextChars) return new(413, "That was too long. Ask it in shorter parts");

        var n = cfg.Nandi;
        if (!n.Configured || NandiConfig.VoiceUrl(n.Url) is not { } url)
            return new(400, "Set up NANDI AI in Settings › General (address and key) on the computer");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { text = question }), Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new("Bearer", n.Token);
            req.Headers.Accept.ParseAdd("application/json");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(Timeout);
            using var res = Send is { } send
                ? await send(req, deadline.Token)
                : await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

            var body = await ReadAsync(res.Content, deadline.Token);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Failed("auth", 502, "NANDI refused the key. Check it in Settings › General › NANDI AI");
            if (res.StatusCode == HttpStatusCode.NotFound)
                return Failed("missing", 502, "NANDI has no voice address. Update NANDI, or check that voice is turned on there");
            if (res.StatusCode == HttpStatusCode.TooManyRequests)
                return Failed("busy", 429, "Too many questions in a minute. Ask again shortly");
            if (body is null) return Failed("size", 502, "NANDI sent too much text");

            string? reply = null, error = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("reply", out var r) && r.ValueKind == JsonValueKind.String) reply = r.GetString();
                    if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) error = e.GetString();
                }
            }
            catch (JsonException) { return Failed("json", 502, "NANDI sent an answer that could not be read"); }

            if (!res.IsSuccessStatusCode)
                return Failed("status", 502, Cut(Line(error), 200) is { Length: > 0 } said ? said : "NANDI could not answer right now");
            var answer = Cut(Line(reply), MaxReplyChars);
            return answer.Length == 0 ? Failed("empty", 502, "NANDI gave no answer") : new(200, Reply: answer);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return Failed("timeout", 504, "NANDI did not answer in time"); }
        catch (Exception e) { return Failed(WebsiteMonitor.ErrorKind(e), 502, "NANDI could not be reached"); }
    }

    private HaConversationResult Failed(string kind, int status, string message)
    {
        log.LogWarning("NANDI voice: {Kind}", kind); // never the question, the answer, the address or the key
        return new(status, message);
    }

    private static async Task<byte[]?> ReadAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > MaxResponseBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxResponseBytes + 1];
        var read = 0;
        while (read < buffer.Length && await stream.ReadAsync(buffer.AsMemory(read), ct) is var got and > 0) read += got;
        return read > MaxResponseBytes ? null : buffer[..read];
    }

    /// <summary>One line: control characters become spaces, runs of spaces one.</summary>
    internal static string Line(string? text)
    {
        var chars = (text ?? "").Select(ch => char.IsControl(ch) || ch is '\u2028' or '\u2029' ? ' ' : ch).ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        var end = max;
        if (char.IsHighSurrogate(s[end - 1])) end--;
        return s[..end].TrimEnd() + "…";
    }

    private static HttpClient NewClient()
    {
        var http = NandiMonitor.NewClient();
        http.Timeout = Timeout + TimeSpan.FromSeconds(2);
        return http;
    }

    public void Dispose() => _http.Dispose();
}
