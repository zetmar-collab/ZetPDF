using System.Collections.Concurrent;
using System.Diagnostics;

namespace ZetPDF.Viewer.ReadAloud.Wilga;

/// <summary>
/// Silnik mowy na głosach Wilga dołączonych do programu (bez sieci). Jeden wątek syntezuje kolejne zdania, drugi je
/// odtwarza i zgłasza słowa; wypowiedzi są wykonywane po kolei. Modele ładują się przy pierwszym czytaniu w danym języku.
/// </summary>
internal sealed class WilgaSpeechEngine : ISpeechEngine
{
    private const int BlocksAhead = 4;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(5);

    private readonly string _root;
    private readonly IReadOnlyList<WilgaVoice> _voices;
    private readonly Func<int, IAudioSink> _output;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly Dictionary<string, WilgaModel> _models = new(); // tylko w wątku syntezy
    private readonly object _gate = new();
    private CancellationTokenSource _cancel = new();
    private Task _tail = Task.CompletedTask;
    private WilgaVoice _voice;
    private int _next;
    private volatile bool _paused;
    private volatile bool _disposed;
    private volatile int _rate;
    private volatile int _volume = 100;

    /// <param name="output">Tworzy wyjście dźwięku dla podanej częstotliwości próbkowania.</param>
    public WilgaSpeechEngine(string root, IReadOnlyList<WilgaVoice> voices, Func<int, IAudioSink> output)
    {
        if (voices.Count == 0) throw new ArgumentException("no voices", nameof(voices));
        _root = root;
        _voices = voices;
        _voice = voices[0];
        _output = output;
        Voices = voices.Select(v => v.Voice).ToList();
    }

    public IReadOnlyList<SpeechVoice> Voices { get; }
    public string? CurrentVoice => _voice.Voice.Name;

    public void SelectVoice(string name)
    {
        if (_voices.FirstOrDefault(v => v.Voice.Name == name) is { } v) _voice = v;
    }

    public int Rate { get => _rate; set => _rate = Math.Clamp(value, -10, 10); }
    public int Volume { get => _volume; set => _volume = Math.Clamp(value, 0, 100); }

    /// <summary>Skala jak w SAPI: −10 = trzy razy wolniej, 10 = trzy razy szybciej.</summary>
    internal static float SpeedFor(int rate) => (float)Math.Pow(3, rate / 10.0);

    public event EventHandler<SpeechWordEventArgs>? WordStarted;
    public event EventHandler<SpeechEndedEventArgs>? Ended;

    public int Speak(string text)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _paused = false;
            int id = ++_next;
            var voice = _voice;
            var ct = _cancel.Token;
            _tail = _tail.ContinueWith(_ => Run(id, text, voice, ct), CancellationToken.None, TaskContinuationOptions.LongRunning, TaskScheduler.Default);
            return id;
        }
    }

    public void Pause() => _paused = true;
    public void Resume() => _paused = false;

    public void Cancel()
    {
        lock (_gate)
        {
            _paused = false;
            _cancel.Cancel();
            _cancel = new CancellationTokenSource();
        }
    }

    private void Run(int id, string text, WilgaVoice voice, CancellationToken cancel)
    {
        Exception? error = null;
        bool cancelled = false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var ready = new BlockingCollection<WilgaAudio>(1);
        int rate = 0;
        var synthesis = Task.Factory.StartNew(() =>
        {
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                if (!_models.TryGetValue(voice.Language, out var model))
                    _models[voice.Language] = model = new WilgaModel(_root, voice.Language);
                Volatile.Write(ref rate, model.SampleRate);
                foreach (var span in WilgaText.Split(text, voice.Language))
                    if (model.Synthesize(text, span, voice.Index, SpeedFor(_rate), stop.Token) is { } audio)
                        ready.Add(audio, stop.Token);
            }
            finally { ready.CompleteAdding(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            if (ready.TryTake(out var first, Timeout.Infinite, stop.Token))
            {
                using var sink = _output(Volatile.Read(ref rate));
                Play(id, first, ready, sink, Volatile.Read(ref rate) / 10, stop.Token);
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { error = ex; }

        stop.Cancel();
        try { synthesis.GetAwaiter().GetResult(); } // model nie może być używany przez dwie wypowiedzi naraz
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { error ??= ex; }
        var args = new SpeechEndedEventArgs(id, cancelled, cancelled ? null : error);
        Post(() => Ended?.Invoke(this, args));
    }

    private void Play(int id, WilgaAudio current, BlockingCollection<WilgaAudio> ready, IAudioSink sink, int block, CancellationToken ct)
    {
        var marks = new Queue<(long Sample, TextSpan Word)>();
        long written = 0;
        int offset = 0;
        bool paused = false, more = true;
        var progress = Stopwatch.StartNew();
        (int Queued, long Played) last = (-1, -1);
        Mark();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_paused != paused)
            {
                paused = _paused;
                if (paused) sink.Pause(); else sink.Resume();
            }
            for (int n = sink.Queued; !paused && more && n < BlocksAhead; n++)
            {
                if (offset >= current.Samples.Length)
                {
                    if (!ready.TryTake(out var next)) { more = !ready.IsCompleted; break; }
                    current = next;
                    offset = 0;
                    Mark();
                }
                int count = Math.Min(block, current.Samples.Length - offset);
                var pcm = new short[count];
                float gain = _volume / 100f * short.MaxValue;
                for (int i = 0; i < count; i++) pcm[i] = (short)(Math.Clamp(current.Samples[offset + i], -1f, 1f) * gain);
                sink.Write(pcm);
                offset += count;
                written += count;
            }

            var state = (Queued: sink.Queued, sink.Played);
            while (marks.Count > 0 && marks.Peek().Sample <= state.Played)
            {
                var args = new SpeechWordEventArgs(id, marks.Peek().Word.Start, marks.Dequeue().Word.Length);
                Post(() => { if (!ct.IsCancellationRequested) WordStarted?.Invoke(this, args); });
            }
            if (!more && state.Queued == 0) return;
            if (state != last || paused || state.Queued == 0) { last = state; progress.Restart(); }
            else if (progress.Elapsed > StallLimit) throw new IOException("Audio device stopped responding");
            ct.WaitHandle.WaitOne(15);
        }

        void Mark()
        {
            foreach (var m in current.Words) marks.Enqueue((written + m.Sample, m.Word));
        }
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        if (_context is null) action();
        else _context.Post(_ => { if (!_disposed) action(); }, null);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _cancel.Cancel();
            // Zwolnienie modeli dopiero po zakończeniu bieżącej syntezy; bez czekania na wątku interfejsu.
            _tail = _tail.ContinueWith(_ =>
            {
                foreach (var m in _models.Values) m.Dispose();
                _models.Clear();
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Kończy się po zwolnieniu modeli (testy).</summary>
    internal Task Completion => _tail;
}
