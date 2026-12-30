using System.Collections.Concurrent;
using System.Speech.Synthesis;
using Microsoft.Extensions.Logging;

namespace ZetPDF.Viewer.ReadAloud;

/// <summary>
/// Silnik mowy na System.Speech (SAPI 5). Głosy wyłącznie lokalne (bez sieci). Sprawdzone w publikacji
/// single-file (.NET 8, win-x64): synteza, SpeakProgress i SetOutputToWaveStream działają.
/// </summary>
public sealed class SystemSpeechEngine : ISpeechEngine
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly SynchronizationContext? _context;
    private readonly Dictionary<Prompt, int> _prompts = new();
    private readonly object _gate = new();
    private readonly ILogger? _log;
    private string? _pendingVoice;
    private int _next;
    private bool _disposed;

    /// <param name="waveOutput">Strumień WAV zamiast głośnika (testy bez dźwięku); null = domyślne urządzenie audio.</param>
    public SystemSpeechEngine(Stream? waveOutput = null, ILogger? log = null) : this(waveOutput, silent: false, log) { }

    private SystemSpeechEngine(Stream? waveOutput, bool silent, ILogger? log)
    {
        _log = log;
        _context = SynchronizationContext.Current;
        if (silent) _synth.SetOutputToNull();
        else if (waveOutput is not null) _synth.SetOutputToWaveStream(waveOutput);
        _synth.SpeakProgress += OnProgress;
        _synth.SpeakCompleted += OnCompleted;
        Voices = _synth.GetInstalledVoices()
            .Where(v => v.Enabled)
            .Select(v => new SpeechVoice(v.VoiceInfo.Name, v.VoiceInfo.Culture))
            .ToList();
    }

    /// <summary>Silnik bez dźwięku: synteza i zdarzenia jak zwykle, wyjście do pustego urządzenia.</summary>
    public static SystemSpeechEngine CreateSilent(ILogger? log = null) => new(null, silent: true, log);

    public IReadOnlyList<SpeechVoice> Voices { get; }

    public string? CurrentVoice => _pendingVoice ?? SafeVoiceName();

    private string? SafeVoiceName()
    {
        try { return _synth.Voice?.Name; }
        catch (InvalidOperationException) { return null; }
    }

    public void SelectVoice(string name) => _pendingVoice = name;

    public int Rate
    {
        get => _synth.Rate;
        set => _synth.Rate = Math.Clamp(value, -10, 10);
    }

    public int Volume
    {
        get => _synth.Volume;
        set => _synth.Volume = Math.Clamp(value, 0, 100);
    }

    /// <summary>Wynik próby dla głosu; głosy są zainstalowane w systemie, więc wystarczy jedna próba na uruchomienie programu.</summary>
    private static readonly ConcurrentDictionary<string, Task<bool>> WordSupport = new(StringComparer.Ordinal);

    /// <summary>
    /// SAPI nie mówi z góry, czy głos zgłasza słowa: krótka próba do pustego wyjścia, w tle. Głosy Wilga zainstalowane
    /// w Windows nie zgłaszają ich wcale, głosy Microsoftu zgłaszają każde słowo.
    /// </summary>
    public Task<bool> ReportsWordsAsync() =>
        CurrentVoice is { } voice ? WordSupport.GetOrAdd(voice, name => Task.Run(() => ProbeWords(name))) : Task.FromResult(false);

    private bool ProbeWords(string voice)
    {
        try
        {
            using var synth = new SpeechSynthesizer();
            synth.SetOutputToNull();
            synth.SelectVoice(voice);
            int words = 0;
            Exception? error = null;
            using var done = new ManualResetEventSlim();
            synth.SpeakProgress += (_, _) => Interlocked.Increment(ref words);
            synth.SpeakCompleted += (_, e) => { error = e.Error; done.Set(); };
            synth.SpeakAsync("a b c");
            if (!done.Wait(TimeSpan.FromSeconds(15))) synth.SpeakAsyncCancelAll();
            if (error is not null) _log?.LogWarning(error, "Speech probe failed for {Voice}", voice);
            if (words == 0) _log?.LogInformation("Voice {Voice} reports no word events; sentences will be highlighted", voice);
            return words > 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Speech probe failed for {Voice}", voice);
            return false;
        }
    }

    public int Speak(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pendingVoice is { } v && _synth.State == SynthesizerState.Ready)
        {
            try { _synth.SelectVoice(v); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                _log?.LogWarning(ex, "Cannot select system voice {Voice}", v);
            }
            _pendingVoice = null;
        }
        if (_synth.State == SynthesizerState.Paused) _synth.Resume();
        var prompt = new Prompt(text);
        int id;
        lock (_gate)
        {
            id = ++_next;
            _prompts[prompt] = id;
        }
        _synth.SpeakAsync(prompt);
        return id;
    }

    public void Pause()
    {
        if (_synth.State == SynthesizerState.Speaking) _synth.Pause();
    }

    public void Resume()
    {
        if (_synth.State == SynthesizerState.Paused) _synth.Resume();
    }

    public void Cancel()
    {
        if (_synth.State == SynthesizerState.Paused) _synth.Resume();
        _synth.SpeakAsyncCancelAll();
    }

    public event EventHandler<SpeechWordEventArgs>? WordStarted;
    public event EventHandler<SpeechEndedEventArgs>? Ended;

    private int IdOf(Prompt prompt, bool remove)
    {
        lock (_gate)
        {
            if (!_prompts.TryGetValue(prompt, out int id)) return 0;
            if (remove) _prompts.Remove(prompt);
            return id;
        }
    }

    private void OnProgress(object? sender, SpeakProgressEventArgs e)
    {
        int id = IdOf(e.Prompt, remove: false);
        if (id == 0) return;
        var args = new SpeechWordEventArgs(id, e.CharacterPosition, e.CharacterCount);
        Post(() => WordStarted?.Invoke(this, args));
    }

    private void OnCompleted(object? sender, SpeakCompletedEventArgs e)
    {
        int id = IdOf(e.Prompt, remove: true);
        if (id == 0) return;
        var args = new SpeechEndedEventArgs(id, e.Cancelled, e.Error);
        Post(() => Ended?.Invoke(this, args));
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        if (_context is null) action();
        else _context.Post(_ => { if (!_disposed) action(); }, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        try { _synth.SpeakAsyncCancelAll(); }
        catch (InvalidOperationException) { }
        _disposed = true;
        _synth.SpeakProgress -= OnProgress;
        _synth.SpeakCompleted -= OnCompleted;
        _synth.Dispose();
    }
}
