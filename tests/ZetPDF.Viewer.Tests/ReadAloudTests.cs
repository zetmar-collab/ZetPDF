using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.TestData;
using ZetPDF.Viewer.ReadAloud;

namespace ZetPDF.Viewer.Tests;

/// <summary>Atrapa syntezatora: zapisuje wypowiedzi, słowa i koniec emituje test.</summary>
internal sealed class FakeSpeechEngine : ISpeechEngine
{
    public List<string> Spoken { get; } = new();
    public List<string> SelectedVoices { get; } = new();
    public int Current { get; private set; }
    public bool Paused { get; private set; }
    public int Cancels { get; private set; }
    public IReadOnlyList<SpeechVoice> Voices { get; set; } = new[]
    {
        new SpeechVoice("Zira", CultureInfo.GetCultureInfo("en-US")),
        new SpeechVoice("Paulina", CultureInfo.GetCultureInfo("pl-PL")),
    };
    public string? CurrentVoice => SelectedVoices.LastOrDefault() ?? Voices.FirstOrDefault()?.Name;
    public void SelectVoice(string name) => SelectedVoices.Add(name);
    public bool ReportsWords { get; set; } = true;
    public Task<bool> ReportsWordsAsync() => Task.FromResult(ReportsWords);
    public int Rate { get; set; }
    public int Volume { get; set; } = 100;
    public int Speak(string text) { Spoken.Add(text); return ++Current; }
    public void Pause() => Paused = true;
    public void Resume() => Paused = false;
    public void Cancel() { Cancels++; Ended?.Invoke(this, new SpeechEndedEventArgs(Current, true)); }
    public event EventHandler<SpeechWordEventArgs>? WordStarted;
    public event EventHandler<SpeechEndedEventArgs>? Ended;

    /// <summary>Emituje słowo (pierwsze wystąpienie <paramref name="word"/> w bieżącej wypowiedzi).</summary>
    public void Word(string word)
    {
        int pos = Spoken[^1].IndexOf(word, StringComparison.Ordinal);
        WordStarted?.Invoke(this, new SpeechWordEventArgs(Current, pos, word.Length));
    }

    public void Finish() => Ended?.Invoke(this, new SpeechEndedEventArgs(Current, false));
    public void Dispose() { }
}

internal sealed class FakeSpeechFactory : ISpeechEngineFactory
{
    public FakeSpeechEngine Engine { get; } = new();
    public ISpeechEngine Create() => Engine;
}

[Collection(PdfiumCollection.Name)]
public class ReadAloudTests
{
    [Fact]
    public void Spoken_page_joins_lines_collapses_spaces_and_maps_characters_to_boxes()
    {
        var chars = new List<TextChar>();
        string text = "Zażółć  gęś-\r\nlą jaźń\r\nKoniec";
        for (int i = 0; i < text.Length; i++)
        {
            bool gen = text[i] is '\r' or '\n';
            chars.Add(new TextChar(text[i], gen ? default : new PdfRect(10 + i * 5, i < 14 ? 700 : 680, 14 + i * 5, i < 14 ? 712 : 692), 12, gen));
        }
        var page = SpokenPage.Build(new PageText(0, text, chars));
        Assert.Equal("Zażółć gęślą jaźń Koniec", page.Text);
        int pos = page.Text.IndexOf("gęślą", StringComparison.Ordinal);
        var rects = page.RectsFor(pos, 5);
        Assert.Equal(2, rects.Count); // słowo przeniesione do następnej linii → dwa prostokąty
        Assert.Equal(-1, page.SourceIndex[6]); // spacja zwinięta (wstawiona)
        Assert.True(SpokenPage.Build(PageText.Empty(3)).IsEmpty);
    }

    [Fact]
    public void Voice_is_chosen_by_document_language_then_interface_language()
    {
        var voices = new FakeSpeechEngine().Voices;
        var pl = CultureInfo.GetCultureInfo("pl-PL");
        Assert.Equal("Paulina", ReadAloudService.ChooseVoice(voices, null, "pl", CultureInfo.GetCultureInfo("en")).Voice!.Name);
        Assert.Equal("Zira", ReadAloudService.ChooseVoice(voices, null, "en-GB", pl).Voice!.Name);
        Assert.Equal("Paulina", ReadAloudService.ChooseVoice(voices, null, null, pl).Voice!.Name);
        Assert.Equal("Zira", ReadAloudService.ChooseVoice(voices, "Zira", "pl-PL", pl).Voice!.Name);
        var (none, fallback) = ReadAloudService.ChooseVoice(voices, null, "de-DE", pl);
        Assert.Null(none);
        Assert.True(fallback);
    }

    [Fact]
    public void Read_from_page_speaks_pages_in_order_highlights_words_and_stops_on_close() => Sta.Run(async () =>
    {
        var factory = new FakeSpeechFactory();
        using var host = new ViewerHost(s => s.AddSingleton<ISpeechEngineFactory>(factory));
        var pdf = PdfSharpEdit.Modify(SamplePdfFactory.Text(3), d => d.Internals.Catalog.Elements.SetString("/Lang", "pl-PL"));
        var (session, view) = await host.OpenAsync(pdf);
        var registry = host.Services.GetRequiredService<ICommandRegistry>();
        var read = host.Services.GetRequiredService<ReadAloudService>();
        var engine = factory.Engine;

        Assert.False(registry.GetHandler(CommandIds.Read.Stop)!.CanExecute(null));
        view.GoToPage(1);
        Sta.Layout(view.Element);
        Assert.True(registry.TryExecute(CommandIds.Read.FromPage));
        await Sta.WaitFor(() => engine.Spoken.Count == 1, what: "page 2 spoken");
        Assert.True(read.IsActive);
        Assert.True(((IToggleCommand)registry.GetHandler(CommandIds.Read.Activate)!).IsChecked);
        Assert.Equal(ReadAloudState.Speaking, read.State);
        Assert.Equal("Paulina", engine.SelectedVoices.Last()); // /Lang pl-PL
        Assert.StartsWith("Strona 2 Zażółć gęślą jaźń", engine.Spoken[0]);

        engine.Word("gęślą");
        Assert.NotNull(read.Highlight);
        Assert.Equal(1, read.Highlight!.Value.Page);
        var r = Assert.Single(read.Highlight.Value.Rects);
        Assert.InRange(r.Width, 20, 80);

        // pauza / wznowienie
        Assert.True(registry.TryExecute(CommandIds.Read.Pause));
        Assert.Equal(ReadAloudState.Paused, read.State);
        Assert.True(engine.Paused);
        Assert.True(registry.TryExecute(CommandIds.Read.Pause));
        Assert.Equal(ReadAloudState.Speaking, read.State);

        // koniec strony → następna strona, widok przewija się do niej
        engine.Finish();
        await Sta.WaitFor(() => engine.Spoken.Count == 2, what: "page 3 spoken");
        Assert.StartsWith("Strona 3", engine.Spoken[1]);
        Assert.Equal(2, view.CurrentPageIndex);
        Assert.Equal(2, read.CurrentPage);

        // zamknięcie dokumentu zatrzymuje czytanie
        host.Documents.Close(session);
        Assert.Equal(ReadAloudState.Stopped, read.State);
        Assert.Null(read.Highlight);
        Assert.True(engine.Cancels > 0);
        view.Dispose();
    });

    [Fact]
    public void Read_current_page_stops_at_page_end_and_stop_command_cancels() => Sta.Run(async () =>
    {
        var factory = new FakeSpeechFactory();
        using var host = new ViewerHost(s => s.AddSingleton<ISpeechEngineFactory>(factory));
        var (_, view) = await host.OpenAsync(SamplePdfFactory.Text(2));
        var registry = host.Services.GetRequiredService<ICommandRegistry>();
        var read = host.Services.GetRequiredService<ReadAloudService>();
        Assert.True(registry.TryExecute(CommandIds.Read.CurrentPage));
        await Sta.WaitFor(() => factory.Engine.Spoken.Count == 1, what: "spoken");
        factory.Engine.Finish();
        Assert.Equal(ReadAloudState.Stopped, read.State);
        Assert.Single(factory.Engine.Spoken);

        Assert.True(registry.TryExecute(CommandIds.Read.CurrentPage));
        await Sta.WaitFor(() => factory.Engine.Spoken.Count == 2, what: "spoken again");
        Assert.True(registry.TryExecute(CommandIds.Read.Stop));
        Assert.Equal(ReadAloudState.Stopped, read.State);
        Assert.True(registry.TryExecute(CommandIds.Read.Activate)); // wyłącza tryb
        Assert.False(read.IsActive);
        view.Dispose();
    });

    private static SystemSpeechEngine? TrySapi(Stream? wave)
    {
        try
        {
            var engine = wave is null ? SystemSpeechEngine.CreateSilent() : new SystemSpeechEngine(wave);
            if (engine.Voices.Count > 0) return engine;
            engine.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null; // brak SAPI – nic do sprawdzenia
        }
    }

    private const string SapiText = "Zażółć gęślą jaźń. Strona druga.";

    /// <summary>Każdy głos SAPI z osobna: dźwięk powstaje, synteza kończy się bez błędu, a zdarzenia słów są dokładnie wtedy, gdy silnik je zapowiada.</summary>
    [Fact]
    public void Every_system_voice_produces_audio_and_keeps_its_promise_about_word_events() => Sta.Run(async () =>
    {
        string[] names;
        using (var probe = TrySapi(null))
        {
            if (probe is null) return;
            names = probe.Voices.Select(v => v.Name).ToArray();
        }
        // Głosy są niezależne, więc syntezy trwają równocześnie.
        await Task.WhenAll(names.Select(Check));

        async Task Check(string name)
        {
            using var wave = new MemoryStream();
            using var engine = TrySapi(wave)!;
            engine.SelectVoice(name);
            var words = new List<(int Pos, int Len)>();
            SpeechEndedEventArgs? end = null;
            engine.WordStarted += (_, e) => words.Add((e.Position, e.Length));
            engine.Ended += (_, e) => end = e;
            bool promised = await engine.ReportsWordsAsync();
            engine.Speak(SapiText);
            await Sta.WaitFor(() => end is not null, 60000, "speech completed: " + name);
            Assert.Null(end!.Error);
            Assert.False(end.Cancelled);
            Assert.True(wave.Length > 10000, $"{name}: wave {wave.Length}");
            Assert.True(promised == words.Count > 0, $"{name}: promised {promised}, words {words.Count}");
            if (promised) Assert.Contains(words, w => SapiText.Substring(w.Pos, w.Len).StartsWith("gęślą", StringComparison.Ordinal));
        }
    });

    [Fact]
    public void Silent_engine_synthesizes_without_audio_device() => Sta.Run(async () =>
    {
        using var engine = TrySapi(null);
        if (engine is null) return;
        SpeechEndedEventArgs? end = null;
        engine.Ended += (_, e) => end = e;
        engine.Speak("Zażółć gęślą jaźń.");
        await Sta.WaitFor(() => end is not null, 60000, "silent speech completed");
        Assert.Null(end!.Error);
    });

    [Fact]
    public void Voice_without_word_events_is_read_and_highlighted_sentence_by_sentence() => Sta.Run(async () =>
    {
        var factory = new FakeSpeechFactory();
        factory.Engine.ReportsWords = false;
        using var host = new ViewerHost(s => s.AddSingleton<ISpeechEngineFactory>(factory));
        var (_, view) = await host.OpenAsync(SamplePdfFactory.Text(1, "To jest drugie zdanie. A to trzecie."));
        var read = host.Services.GetRequiredService<ReadAloudService>();
        var engine = factory.Engine;
        await read.ReadAsync(view, 0, continueToEnd: false);

        var whole = SpokenPage.Build(await view.GetPageTextAsync(0));
        Assert.True(whole.Sentences.Count > 1, "próbka ma jedno zdanie");
        for (int i = 0; i < whole.Sentences.Count; i++)
        {
            var (pos, len) = whole.Sentences[i];
            Assert.Equal(i + 1, engine.Spoken.Count);
            Assert.Equal(whole.Text.Substring(pos, len), engine.Spoken[i]);
            Assert.Equal(whole.RectsFor(pos, len), read.Highlight!.Value.Rects);
            engine.Finish();
        }
        Assert.Equal(ReadAloudState.Stopped, read.State);
        view.Dispose();
    });

    /// <summary>Zamknięcie programu w trakcie czytania: usługa znika razem z kontenerem i nie może już o nic go pytać.</summary>
    [Fact]
    public void Closing_the_program_while_reading_does_not_fail() => Sta.Run(async () =>
    {
        var factory = new FakeSpeechFactory();
        var host = new ViewerHost(s => s.AddSingleton<ISpeechEngineFactory>(factory));
        var (_, view) = await host.OpenAsync(SamplePdfFactory.Text(1));
        var read = host.Services.GetRequiredService<ReadAloudService>();
        await read.ReadAsync(view, 0, continueToEnd: true);
        Assert.Equal(ReadAloudState.Speaking, read.State);
        host.Dispose();
    });

    [Theory]
    [InlineData("Ala ma kota. Kot śpi! Naprawdę?", new[] { "Ala ma kota.", "Kot śpi!", "Naprawdę?" })]
    [InlineData("Zob. art. 5 ust. 2 z 12.05.2024 r. oraz dr. J. Kowalskiego.", new[] { "Zob. art. 5 ust. 2 z 12.05.2024 r. oraz dr. J. Kowalskiego." })]
    [InlineData("Bez kropki", new[] { "Bez kropki" })]
    public void Page_text_is_split_into_sentences(string text, string[] expected)
    {
        var chars = text.Select((ch, i) => new TextChar(ch, new PdfRect(i, 0, i + 1, 1), 12, false)).ToList();
        var page = SpokenPage.Build(new PageText(0, text, chars));
        Assert.Equal(expected, page.Sentences.Select(x => page.Text.Substring(x.Position, x.Length)));
    }

    [Fact]
    public void Test_host_uses_silent_speech_factory()
    {
        using var host = new ViewerHost(initialize: false);
        Assert.IsType<SilentSpeechEngineFactory>(host.Services.GetRequiredService<ISpeechEngineFactory>());
    }
}
