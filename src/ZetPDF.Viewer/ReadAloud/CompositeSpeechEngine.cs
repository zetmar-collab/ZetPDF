namespace ZetPDF.Viewer.ReadAloud;

/// <summary>
/// Łączy kilka silników w jeden: wspólna lista głosów, a wypowiedź trafia do silnika wybranego głosu.
/// Dopóki nic nie wybrano, mówi silnik <c>fallback</c> swoim głosem domyślnym.
/// </summary>
internal sealed class CompositeSpeechEngine : ISpeechEngine
{
    private readonly IReadOnlyList<ISpeechEngine> _engines;
    private readonly Dictionary<(ISpeechEngine Engine, int Id), int> _ids = new();
    private readonly object _gate = new();
    private ISpeechEngine _current;
    private int _next;

    public CompositeSpeechEngine(IReadOnlyList<ISpeechEngine> engines, ISpeechEngine fallback)
    {
        _engines = engines;
        _current = fallback;
        Voices = engines.SelectMany(e => e.Voices).ToList();
        foreach (var e in engines)
        {
            e.WordStarted += OnWord;
            e.Ended += OnEnded;
        }
    }

    public IReadOnlyList<SpeechVoice> Voices { get; }
    public string? CurrentVoice => _current.CurrentVoice;

    public void SelectVoice(string name)
    {
        if (_engines.FirstOrDefault(e => e.Voices.Any(v => v.Name == name)) is not { } engine) return;
        _current = engine;
        engine.SelectVoice(name);
    }

    public int Rate
    {
        get => _current.Rate;
        set { foreach (var e in _engines) e.Rate = value; }
    }

    public int Volume
    {
        get => _current.Volume;
        set { foreach (var e in _engines) e.Volume = value; }
    }

    public Task<bool> ReportsWordsAsync() => _current.ReportsWordsAsync();

    public int Speak(string text)
    {
        lock (_gate) // zdarzenie z innego wątku czeka, aż identyfikator zostanie zapisany
        {
            int inner = _current.Speak(text);
            _ids[(_current, inner)] = ++_next;
            return _next;
        }
    }

    public void Pause() { foreach (var e in _engines) e.Pause(); }
    public void Resume() { foreach (var e in _engines) e.Resume(); }
    public void Cancel() { foreach (var e in _engines) e.Cancel(); }

    public event EventHandler<SpeechWordEventArgs>? WordStarted;
    public event EventHandler<SpeechEndedEventArgs>? Ended;

    private void OnWord(object? sender, SpeechWordEventArgs e)
    {
        int id;
        lock (_gate) if (!_ids.TryGetValue(((ISpeechEngine)sender!, e.Utterance), out id)) return;
        WordStarted?.Invoke(this, new SpeechWordEventArgs(id, e.Position, e.Length));
    }

    private void OnEnded(object? sender, SpeechEndedEventArgs e)
    {
        int id;
        lock (_gate) if (!_ids.Remove(((ISpeechEngine)sender!, e.Utterance), out id)) return;
        Ended?.Invoke(this, new SpeechEndedEventArgs(id, e.Cancelled, e.Error));
    }

    public void Dispose()
    {
        foreach (var e in _engines)
        {
            e.WordStarted -= OnWord;
            e.Ended -= OnEnded;
            e.Dispose();
        }
    }
}
