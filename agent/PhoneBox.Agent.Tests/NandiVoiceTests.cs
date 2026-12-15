using System.Net;
using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>
/// The voice widget set to answer from NANDI AI: the question goes to NANDI's voice address with the NANDI key,
/// and only that widget's choice moves it away from Home Assistant.
/// </summary>
public sealed class NandiVoiceTests : IDisposable
{
    private const string Key = "nandi-status-key-0123456789abcdefghij";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-nandi-voice-" + Guid.NewGuid().ToString("N"));
    private readonly ConfigStore _store;
    private readonly List<(HttpRequestMessage Request, string Body)> _sent = [];

    public NandiVoiceTests()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{}");
        _store = new ConfigStore(path);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void Configure(string? assistant = "nandi", bool control = true, bool nandiOn = true, string? url = "https://nandi.example.test/api/status/servers")
    {
        var options = new Dictionary<string, object?> { ["control"] = control, ["tts"] = true };
        if (assistant is not null) options["assistant"] = assistant;
        var error = _store.Save(JsonSerializer.Serialize(new
        {
            nandi = new { enabled = nandiOn, url, token = Key },
            pages = new object[]
            {
                new { id = "home", title = "Home", enabled = true, widgets = new object[]
                {
                    new { id = "voice", type = HomeAssistant.VoiceWidgetType, x = 0, y = 0, w = 6, h = 4, options },
                } },
            },
        }));
        if (error is not null) throw new Exception(error);
    }

    private NandiVoice Voice(HttpStatusCode status, string json, ListLogger<NandiVoice>? log = null)
    {
        var voice = new NandiVoice(_store, log ?? new ListLogger<NandiVoice>());
        voice.Send = async (req, ct) =>
        {
            _sent.Add((req, req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        };
        return voice;
    }

    [Fact(DisplayName = "NANDI's voice address sits beside its status address, on the same https host")]
    public void VoiceAddress()
    {
        Assert.Equal("https://nandi.example.test/api/voice/ask", NandiConfig.VoiceUrl("https://nandi.example.test/api/status/servers"));
        Assert.Equal("https://nandi.example.test/nandi/api/voice/ask", NandiConfig.VoiceUrl("https://nandi.example.test/nandi/api/status/servers?x=1"));
        Assert.Equal("https://nandi.example.test/api/voice/ask", NandiConfig.VoiceUrl("https://nandi.example.test/api/servers"));
        Assert.Null(NandiConfig.VoiceUrl("http://nandi.example.test/api/status/servers"));
        Assert.Null(NandiConfig.VoiceUrl(null));
    }

    [Fact(DisplayName = "Only a voice widget set to NANDI AI asks NANDI; the rest stay with Home Assistant")]
    public void OnlyTheChosenWidget()
    {
        Configure(assistant: "nandi");
        Assert.True(new NandiVoice(_store, new ListLogger<NandiVoice>()).Handles(null, "home/voice"));
        Configure(assistant: "ha");
        Assert.False(new NandiVoice(_store, new ListLogger<NandiVoice>()).Handles(null, "home/voice"));
        Configure(assistant: null);
        Assert.False(new NandiVoice(_store, new ListLogger<NandiVoice>()).Handles(null, "home/voice"));
        Assert.False(new NandiVoice(_store, new ListLogger<NandiVoice>()).Handles(null, "home/missing"));
    }

    [Fact(DisplayName = "The question goes to NANDI with its key, and NANDI's answer comes back for the phone to say")]
    public async Task AsksNandi()
    {
        Configure();
        var log = new ListLogger<NandiVoice>();
        var result = await Voice(HttpStatusCode.OK, """{"reply":"NextGen CRM today: Sales ₹4.2 lakh."}""", log)
            .AskAsync(null, "home/voice", "  Nandi,\n tell me the summary of NextGen ", CancellationToken.None);

        Assert.Equal(200, result.Status);
        Assert.Equal("NextGen CRM today: Sales ₹4.2 lakh.", result.Reply);
        Assert.Null(result.ErrorCode);
        var (req, body) = Assert.Single(_sent);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://nandi.example.test/api/voice/ask", req.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal(Key, req.Headers.Authorization.Parameter);
        Assert.Equal("Nandi, tell me the summary of NextGen", JsonDocument.Parse(body).RootElement.GetProperty("text").GetString());
        Assert.Empty(log.Lines);
    }

    [Fact(DisplayName = "Nothing is sent while the widget's voice switch is off, NANDI is not set up, or nothing was heard")]
    public async Task RefusesBeforeSending()
    {
        Configure(control: false);
        Assert.Equal(403, (await Voice(HttpStatusCode.OK, "{}").AskAsync(null, "home/voice", "hello", default)).Status);

        Configure(nandiOn: false);
        var off = await Voice(HttpStatusCode.OK, "{}").AskAsync(null, "home/voice", "hello", default);
        Assert.Equal(400, off.Status);
        Assert.Contains("Settings", off.Error);

        Configure();
        Assert.Equal(400, (await Voice(HttpStatusCode.OK, "{}").AskAsync(null, "home/voice", " \n ", default)).Status);
        Assert.Equal(413, (await Voice(HttpStatusCode.OK, "{}").AskAsync(null, "home/voice", new string('a', NandiVoice.MaxTextChars + 1), default)).Status);
        Assert.Equal(403, (await Voice(HttpStatusCode.OK, "{}").AskAsync(null, "home/missing", "hello", default)).Status);
        Assert.Empty(_sent);
    }

    [Fact(DisplayName = "A refused key, a missing address or NANDI's own error is told plainly, and the log keeps only the kind")]
    public async Task Failures()
    {
        Configure();
        var log = new ListLogger<NandiVoice>();
        var auth = await Voice(HttpStatusCode.Unauthorized, """{"message":"no"}""", log).AskAsync(null, "home/voice", "secret question", default);
        Assert.Equal(502, auth.Status);
        Assert.Contains("refused the key", auth.Error);

        var missing = await Voice(HttpStatusCode.NotFound, "{}", log).AskAsync(null, "home/voice", "secret question", default);
        Assert.Contains("no voice address", missing.Error);

        var said = await Voice(HttpStatusCode.BadGateway, """{"error":"NANDI could not answer right now. Try again in a moment."}""", log)
            .AskAsync(null, "home/voice", "secret question", default);
        Assert.Equal(502, said.Status);
        Assert.Equal("NANDI could not answer right now. Try again in a moment.", said.Error);

        var bad = await Voice(HttpStatusCode.OK, "not json", log).AskAsync(null, "home/voice", "secret question", default);
        Assert.Equal(502, bad.Status);

        Assert.Equal(new[] { "NANDI voice: auth", "NANDI voice: missing", "NANDI voice: status", "NANDI voice: json" }, log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Contains("secret") || l.Contains(Key) || l.Contains("example.test"));
    }

    [Fact(DisplayName = "A NANDI that does not answer in time gives a timeout, not a hang")]
    public async Task Timeout()
    {
        Configure();
        var voice = new NandiVoice(_store, new ListLogger<NandiVoice>())
        {
            Send = (_, _) => throw new TaskCanceledException("deadline"),
        };
        Assert.Equal(504, (await voice.AskAsync(null, "home/voice", "hello", default)).Status);
    }

    [Fact(DisplayName = "A long answer is cut to what the phone can show")]
    public async Task LongAnswerIsCut()
    {
        Configure();
        var result = await Voice(HttpStatusCode.OK, JsonSerializer.Serialize(new { reply = new string('a', 5000) }))
            .AskAsync(null, "home/voice", "hello", default);
        Assert.Equal(200, result.Status);
        Assert.True(result.Reply!.Length <= NandiVoice.MaxReplyChars + 1);
    }
}
