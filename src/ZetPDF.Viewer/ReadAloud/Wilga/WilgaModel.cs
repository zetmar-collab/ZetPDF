using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ZetPDF.Viewer.ReadAloud.Wilga;

/// <summary>Początek słowa w dźwięku: numer próbki i fragment tekstu przekazanego do <see cref="WilgaModel.Synthesize"/>.</summary>
internal readonly record struct WordMark(int Sample, TextSpan Word);

internal sealed record WilgaAudio(float[] Samples, IReadOnlyList<WordMark> Words);

/// <summary>Jeden język Wilgi: moduł wymowy i model ONNX. Nie jest bezpieczny wątkowo.</summary>
internal sealed class WilgaModel : IDisposable
{
    private const float Peak = 0.99f;
    private readonly string _language;
    private readonly WilgaFrontend _frontend;
    private readonly InferenceSession _session;
    private readonly int _hop, _maxTokens, _maxFrames, _space;

    public int SampleRate { get; }

    public WilgaModel(string root, string language)
    {
        _language = language;
        var dir = Path.Combine(root, language);
        using (var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "config.json"))))
        {
            var c = config.RootElement;
            SampleRate = c.GetProperty("sample_rate").GetInt32();
            _hop = c.GetProperty("hop").GetInt32();
            _maxTokens = c.GetProperty("max_tokens").GetInt32() - 12;
            _maxFrames = c.GetProperty("max_frames").GetInt32();
            _space = c.GetProperty("symbols").EnumerateArray().Select(s => s.GetString()).ToList().IndexOf("<sp>");
        }
        var frontend = Task.Run(() => new WilgaFrontend(Path.Combine(dir, "frontend.wasm")));
        InferenceSession? session = null;
        try
        {
            // ZetPDF nie zbiera telemetrii: zdarzenia diagnostyczne Windows z ONNX Runtime wyłączone przed użyciem modelu.
            OrtEnv.Instance().DisableTelemetryEvents();
            using var options = new SessionOptions { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) };
            session = new InferenceSession(Path.Combine(dir, "model.onnx"), options);
            _frontend = frontend.GetAwaiter().GetResult();
            _session = session;
        }
        catch
        {
            session?.Dispose();
            _ = frontend.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>Synteza odcinka tekstu; null, gdy nie ma czego przeczytać. <paramref name="speed"/> 1 = naturalnie, więcej = szybciej.</summary>
    public WilgaAudio? Synthesize(string text, TextSpan span, int voice, float speed, CancellationToken ct)
    {
        var spoken = _frontend.Normalize(WilgaText.Clean(text.Substring(span.Start, span.Length)));
        var waves = new List<float[]>();
        var groups = new List<int>(); // początki grup fonemów (słów wymówionych), w próbkach
        int length = 0;
        foreach (var piece in WilgaText.Split(spoken, _language))
            Read(WilgaText.Finished(spoken.Substring(piece.Start, piece.Length)));
        if (length == 0) return null;

        var samples = new float[length];
        int offset = 0;
        foreach (var w in waves) { w.CopyTo(samples, offset); offset += w.Length; }
        float loudest = 0;
        foreach (float s in samples) loudest = Math.Max(loudest, Math.Abs(s));
        if (loudest > Peak) for (int i = 0; i < samples.Length; i++) samples[i] *= Peak / loudest;
        return new WilgaAudio(samples, MarkWords(text, span, groups, length));

        void Read(string piece)
        {
            ct.ThrowIfCancellationRequested();
            if (!WilgaText.HasSpeech(piece)) return;
            if (_frontend.Phonemize(piece) is not { } phones) return;
            if (phones.Ids.Length <= _maxTokens && Run(phones, voice, speed) is { } r)
            {
                int at = length;
                bool newWord = true;
                for (int i = 1; i < phones.Ids.Length - 1; i++) // bez znaczników początku i końca
                {
                    if (phones.Ids[i] == _space) newWord = true;
                    else if (newWord) { groups.Add(at + FramesBefore(r.Durations, i) * _hop); newWord = false; }
                }
                waves.Add(r.Audio);
                length += r.Audio.Length;
                return;
            }
            foreach (var shorter in WilgaText.Shorter(piece)) Read(shorter);
        }
    }

    private static int FramesBefore(long[] durations, int token)
    {
        long sum = 0;
        for (int i = 0; i < token; i++) sum += durations[i];
        return (int)sum;
    }

    private (float[] Audio, long[] Durations)? Run(WilgaPhonemes phones, int voice, float speed)
    {
        int n = phones.Ids.Length;
        NamedOnnxValue Float(string name, float value) => NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(new[] { value }, new[] { 1 }));
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("tokens", new DenseTensor<long>(phones.Ids, new[] { 1, n })),
            NamedOnnxValue.CreateFromTensor("stress", new DenseTensor<long>(phones.Stress, new[] { 1, n })),
            NamedOnnxValue.CreateFromTensor("voice", new DenseTensor<long>(new long[] { voice }, new[] { 1 })),
            Float("speed", speed), Float("pitch_shift", 0), Float("pitch_range", 1),
            NamedOnnxValue.CreateFromTensor("express", new DenseTensor<float>(new[] { 1, 2 })),
        };
        using var output = _session.Run(inputs);
        var durations = output.First(o => o.Name == "durations").AsTensor<long>().ToArray();
        if (durations.Sum() > _maxFrames) return null; // model obciąłby dźwięk
        return (output.First(o => o.Name == "audio").AsTensor<float>().ToArray(), durations);
    }

    /// <summary>
    /// Czas słów. Model zna granice słów wymówionych; słowo z tekstu może dać ich kilka („45” → „czterdzieści pięć”).
    /// Gdy liczby się zgadzają, czasy są dokładne, w przeciwnym razie rozłożone proporcjonalnie do długości tekstu.
    /// </summary>
    private IReadOnlyList<WordMark> MarkWords(string text, TextSpan span, List<int> groups, int length)
    {
        var words = WilgaText.Words(text, span);
        var marks = new List<WordMark>(words.Count);
        if (words.Count == groups.Count)
        {
            for (int i = 0; i < words.Count; i++) marks.Add(new WordMark(groups[i], words[i]));
            return marks;
        }
        var counts = words.Select(w =>
        {
            var alone = _frontend.Normalize(WilgaText.Clean(text.Substring(w.Start, w.Length)));
            return WilgaText.Words(alone, new TextSpan(0, alone.Length)).Count;
        }).ToList();
        if (counts.Sum() == groups.Count && counts.All(c => c > 0))
        {
            for (int i = 0, g = 0; i < words.Count; g += counts[i], i++) marks.Add(new WordMark(groups[g], words[i]));
            return marks;
        }
        foreach (var w in words) marks.Add(new WordMark((int)((long)length * (w.Start - span.Start) / span.Length), w));
        return marks;
    }

    public void Dispose()
    {
        _session.Dispose();
        _frontend.Dispose();
    }
}
