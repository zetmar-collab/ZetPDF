using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.TestData;
using ZetPDF.Viewer.ReadAloud;
using ZetPDF.Viewer.ReadAloud.Wilga;

namespace ZetPDF.Viewer.Tests;

/// <summary>
/// Głosy Wilga. Testy z modelem wymagają plików z tools\publish\get-wilga.ps1; bez nich (świeże repozytorium)
/// kończą się od razu, jak testy SAPI na komputerze bez głosów.
/// </summary>
[Collection(PdfiumCollection.Name)]
public class WilgaSpeechTests
{
    internal static string? Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "ZetPDF.sln")))
            {
                var root = Path.Combine(d.FullName, "third_party", "wilga");
                return WilgaVoices.Find(root).Count == 10 && WilgaVoices.RuntimeAvailable() ? root : null;
            }
        return null;
    }

    private static string[] Split(string text, string language) =>
        WilgaText.Split(text, language).Select(s => text.Substring(s.Start, s.Length)).ToArray();

    [Fact]
    public void Text_is_split_into_sentences_but_not_after_abbreviations_or_initials()
    {
        Assert.Equal(new[] { "Umowę podpisał dr Nowak, ul. Polna 3.", "A. Kowalski też!", "Koniec" },
            Split("Umowę podpisał dr Nowak, ul. Polna 3. A. Kowalski też!  Koniec", "pl"));
        Assert.Equal(new[] { "Mr. Smith left.", "Really?" }, Split("Mr. Smith left. Really?", "en"));
        Assert.Empty(Split(" ... --- ", "pl"));
        Assert.Empty(Split("", "pl"));
    }

    [Fact]
    public void Long_text_without_punctuation_is_cut_without_losing_words()
    {
        var text = string.Join(' ', Enumerable.Range(1, 400).Select(i => "pozycja" + i));
        var spans = WilgaText.Split(text, "pl");
        Assert.All(spans, s => Assert.InRange(s.Length, 1, WilgaText.MaxSpan));
        Assert.Equal(text, string.Join(' ', spans.Select(s => text.Substring(s.Start, s.Length))));
        var solid = new string('a', 1000);
        Assert.Equal(1000, WilgaText.Split(solid, "pl").Sum(s => s.Length));
    }

    [Fact]
    public void Broken_characters_are_cleaned_and_missing_end_mark_is_added()
    {
        Assert.Equal("a b", WilgaText.Clean("a\uD800b"));
        Assert.Equal("ó", WilgaText.Clean("o\u0301"));
        Assert.Equal("Koniec.", WilgaText.Finished("Koniec "));
        Assert.Equal("(Koniec.)", WilgaText.Finished("(Koniec.)"));
    }

    [Fact]
    public void Bundled_voices_win_within_their_language_and_other_languages_fall_back()
    {
        var voices = new[]
        {
            new SpeechVoice("Hazel", CultureInfo.GetCultureInfo("en-GB")), new SpeechVoice("Paulina", CultureInfo.GetCultureInfo("pl-PL")),
            new SpeechVoice("Dorota – Wilga", CultureInfo.GetCultureInfo("pl-PL"), true), new SpeechVoice("Emma – Wilga", CultureInfo.GetCultureInfo("en-US"), true),
        };
        var pl = CultureInfo.GetCultureInfo("pl-PL");
        Assert.Equal("Dorota – Wilga", ReadAloudService.ChooseVoice(voices, null, null, pl).Voice!.Name);
        Assert.Equal("Emma – Wilga", ReadAloudService.ChooseVoice(voices, null, "en-GB", pl).Voice!.Name);
        Assert.Equal("Paulina", ReadAloudService.ChooseVoice(voices, "Paulina", "pl", pl).Voice!.Name);
        Assert.True(ReadAloudService.ChooseVoice(voices, null, "de", pl).Fallback);
    }

    [Fact]
    public void Composite_routes_speech_to_engine_of_selected_voice()
    {
        var a = new FakeSpeechEngine { Voices = new[] { new SpeechVoice("A", CultureInfo.InvariantCulture, true) } };
        var b = new FakeSpeechEngine { Voices = new[] { new SpeechVoice("B", CultureInfo.InvariantCulture) } };
        using var engine = new CompositeSpeechEngine(new ISpeechEngine[] { a, b }, b);
        var ended = new List<int>();
        engine.Ended += (_, e) => ended.Add(e.Utterance);
        int first = engine.Speak("jeden");
        engine.SelectVoice("A");
        int second = engine.Speak("dwa");
        engine.Volume = 40;
        Assert.Equal("jeden", Assert.Single(b.Spoken));
        Assert.Equal("dwa", Assert.Single(a.Spoken));
        a.Finish();
        b.Finish();
        Assert.Equal(new[] { second, first }, ended);
        Assert.Equal((40, 40), (a.Volume, b.Volume));
    }

    [Fact]
    public void Missing_or_broken_voice_files_leave_system_voices()
    {
        var dir = Directory.CreateTempSubdirectory("wilga-ąę ").FullName;
        try
        {
            Assert.Empty(WilgaVoices.Find(dir));
            Directory.CreateDirectory(Path.Combine(dir, "pl"));
            foreach (var f in new[] { "model.onnx", "frontend.wasm", "config.json" }) File.WriteAllText(Path.Combine(dir, "pl", f), "x");
            Assert.Empty(WilgaVoices.Find(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Speech_error_stops_reading_instead_of_skipping_pages() => Sta.Run(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("wilga-zły ").FullName;
        foreach (var f in new[] { "model.onnx", "frontend.wasm" })
        {
            Directory.CreateDirectory(Path.Combine(dir, "pl"));
            File.WriteAllText(Path.Combine(dir, "pl", f), "uszkodzony");
        }
        File.WriteAllText(Path.Combine(dir, "pl", "config.json"),
            """{"sample_rate":24000,"hop":256,"voices":["dorota"],"default_voice":"dorota","symbols":["<sp>"],"max_tokens":512,"max_frames":3000}""");
        if (!WilgaVoices.RuntimeAvailable()) return;
        var engine = new WilgaSpeechEngine(dir, WilgaVoices.Find(dir), _ => new SilentSink());
        using (var host = new ViewerHost(s => s.AddSingleton<ISpeechEngineFactory>(new Ready(engine))))
        {
            var (_, view) = await host.OpenAsync(SamplePdfFactory.Text(3));
            var read = host.Services.GetRequiredService<ReadAloudService>();
            Exception? error = null;
            engine.Ended += (_, e) => error ??= e.Error;
            Assert.True(host.Services.GetRequiredService<ICommandRegistry>().TryExecute(CommandIds.Read.FromPage));
            await Sta.WaitFor(() => error is not null && read.State == ReadAloudState.Stopped, 30000, "error reported");
            Assert.Equal(0, view.CurrentPageIndex);
            view.Dispose();
        }
        engine.Dispose();
        await engine.Completion;
        Directory.Delete(dir, true);
    });

    private sealed class Ready(ISpeechEngine engine) : ISpeechEngineFactory
    {
        public ISpeechEngine Create() => engine;
    }

    [Theory]
    [InlineData("pl", "Spotkanie z 5 kotami jest o 14:30, ok. 45 minut.")]
    [InlineData("en", "Dr. Smith paid 45 dollars for it.")]
    public void Model_speaks_with_every_voice_and_marks_words_in_order(string language, string text)
    {
        if (Root() is not { } root) return;
        using var model = new WilgaModel(root, language);
        var span = new TextSpan(0, text.Length);
        foreach (var voice in WilgaVoices.Find(root).Where(v => v.Language == language))
        {
            var audio = model.Synthesize(text, span, voice.Index, 1, default)!;
            Assert.InRange(audio.Samples.Length / (double)model.SampleRate, 1.2, 10);
            Assert.InRange(audio.Samples.Max(Math.Abs), 0.05f, 0.991f);
            Assert.Equal(WilgaText.Words(text, span), audio.Words.Select(w => w.Word));
            Assert.Equal(audio.Words.Select(w => w.Sample).Order(), audio.Words.Select(w => w.Sample));
        }
        var slow = model.Synthesize(text, span, 0, WilgaSpeechEngine.SpeedFor(-10), default)!;
        var fast = model.Synthesize(text, span, 0, WilgaSpeechEngine.SpeedFor(10), default)!;
        Assert.True(slow.Samples.Length > 3 * fast.Samples.Length);
    }

    [Fact]
    public void Unusual_pdf_text_does_not_break_the_model()
    {
        if (Root() is not { } root) return;
        using var model = new WilgaModel(root, "pl");
        foreach (var text in new[]
        {
            new string('x', 60), "Spis treści " + new string('.', 200) + " 12", "\uD800\uFFFE zł \0 €", "Привет, κόσμε 漢字 😀 koniec",
            "PL61 1090 1014 0000 0712 1981 2874", string.Concat(Enumerable.Repeat("1234567890", 6)), "漢字",
        })
            foreach (var span in WilgaText.Split(text, "pl")) model.Synthesize(text, span, 0, 1, default);
        Assert.NotNull(model.Synthesize("Dalej działa", new TextSpan(0, 12), 0, 1, default));
    }

    [Fact]
    public void Engine_reports_words_pauses_and_cancels() => Sta.Run(async () =>
    {
        if (Root() is not { } root) return;
        var sink = new ManualSink();
        var engine = new WilgaSpeechEngine(root, WilgaVoices.Find(root), _ => sink) { Volume = 0 };
        Assert.Equal("Dorota – Wilga", engine.CurrentVoice);
        const string text = "Pierwsze zdanie jest krótkie. Drugie zdanie też.";
        var words = new List<string>();
        var ended = new List<SpeechEndedEventArgs>();
        engine.WordStarted += (_, e) => words.Add(text.Substring(e.Position, e.Length));
        engine.Ended += (_, e) => ended.Add(e);
        engine.Speak(text);
        await Sta.WaitFor(() => words.Count > 0, 30000, "first word");
        engine.Pause();
        await Sta.WaitFor(() => sink.Paused, what: "paused");
        int at = words.Count;
        await Task.Delay(200);
        Assert.Equal(at, words.Count);
        Assert.Empty(ended);
        engine.Resume();
        await Sta.WaitFor(() => ended.Count == 1, 30000, "ended");
        Assert.Equal(text.Split(' '), words);
        Assert.False(ended[0].Cancelled);
        Assert.Null(ended[0].Error);
        Assert.Equal(0, sink.Loudest);
        Assert.True(sink.Disposed);

        engine.Speak(text);
        engine.Cancel();
        await Sta.WaitFor(() => ended.Count == 2, 30000, "cancelled");
        Assert.True(ended[1].Cancelled);
        engine.Dispose();
        await engine.Completion.WaitAsync(TimeSpan.FromSeconds(20));
    });

    /// <summary>Wyjście odtwarzające blok przy każdym odczycie kolejki, z obsługą pauzy.</summary>
    private sealed class ManualSink : IAudioSink
    {
        private readonly Queue<int> _blocks = new();
        public volatile bool Paused, Disposed;
        public int Loudest;
        public int Queued { get { if (!Paused && _blocks.Count > 0) Played += _blocks.Dequeue(); return _blocks.Count; } }
        public long Played { get; private set; }
        public void Write(short[] s) { _blocks.Enqueue(s.Length); Loudest = Math.Max(Loudest, s.Max(v => Math.Abs((int)v))); }
        public void Pause() => Paused = true;
        public void Resume() => Paused = false;
        public void Dispose() => Disposed = true;
    }
}
