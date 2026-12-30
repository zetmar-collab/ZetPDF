using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using ZetPDF.Viewer.ReadAloud.Wilga;

namespace ZetPDF.Viewer.ReadAloud.Export;

/// <summary>Synteza mowy do pamięci (16 bitów, mono), bez głośników. Używana z jednego wątku.</summary>
public interface ISpeechRecorder : IDisposable
{
    int SampleRate { get; }
    void Speak(string text, Action<short[]> output, CancellationToken ct);
}

/// <summary>Głosy, którymi można nagrywać; w testach podmieniane w DI.</summary>
public interface ISpeechRecorderFactory
{
    IReadOnlyList<SpeechVoice> Voices { get; }
    /// <param name="rate">Tempo −10..10, jak w czytaniu na głos.</param>
    ISpeechRecorder Create(SpeechVoice voice, int rate);
}

/// <summary>Głosy Wilga dołączone do programu i głosy SAPI 5 z systemu.</summary>
public sealed class SpeechRecorderFactory : ISpeechRecorderFactory
{
    private readonly string _root;
    private readonly Lazy<(IReadOnlyList<WilgaVoice> Wilga, IReadOnlyList<SpeechVoice> All)> _voices;

    public SpeechRecorderFactory() : this(WilgaVoices.DefaultRoot) { }

    internal SpeechRecorderFactory(string wilgaRoot)
    {
        _root = wilgaRoot;
        _voices = new(() =>
        {
            var wilga = WilgaVoices.RuntimeAvailable() ? WilgaVoices.Find(wilgaRoot) : Array.Empty<WilgaVoice>();
            var all = wilga.Select(v => v.Voice).ToList();
            try
            {
                using var synth = new SpeechSynthesizer();
                all.AddRange(synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => new SpeechVoice(v.VoiceInfo.Name, v.VoiceInfo.Culture)));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // brak SAPI: zostają głosy dołączone
            return (wilga, all);
        });
    }

    public IReadOnlyList<SpeechVoice> Voices => _voices.Value.All;

    public ISpeechRecorder Create(SpeechVoice voice, int rate) =>
        _voices.Value.Wilga.FirstOrDefault(v => v.Voice == voice) is { } wilga ? new WilgaRecorder(_root, wilga, rate) : new SystemRecorder(voice.Name, rate);

    private sealed class WilgaRecorder : ISpeechRecorder
    {
        private readonly WilgaModel _model;
        private readonly WilgaVoice _voice;
        private readonly float _speed;

        public WilgaRecorder(string root, WilgaVoice voice, int rate)
        {
            _model = new WilgaModel(root, voice.Language);
            _voice = voice;
            _speed = WilgaSpeechEngine.SpeedFor(rate);
        }

        public int SampleRate => _model.SampleRate;

        public void Speak(string text, Action<short[]> output, CancellationToken ct)
        {
            foreach (var span in WilgaText.Split(text, _voice.Language))
            {
                ct.ThrowIfCancellationRequested();
                if (_model.Synthesize(text, span, _voice.Index, _speed, ct) is { } audio)
                    output(Array.ConvertAll(audio.Samples, s => (short)(Math.Clamp(s, -1f, 1f) * short.MaxValue)));
            }
        }

        public void Dispose() => _model.Dispose();
    }

    private sealed class SystemRecorder : ISpeechRecorder
    {
        private readonly SpeechSynthesizer _synth = new();

        public SystemRecorder(string voice, int rate)
        {
            _synth.SelectVoice(voice);
            _synth.Rate = Math.Clamp(rate, -10, 10);
        }

        public int SampleRate => 22050;

        public void Speak(string text, Action<short[]> output, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var pcm = new MemoryStream();
            _synth.SetOutputToAudioStream(pcm, new SpeechAudioFormatInfo(SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            _synth.Speak(text);
            _synth.SetOutputToNull();
            output(MemoryMarshal.Cast<byte, short>(pcm.GetBuffer().AsSpan(0, (int)pcm.Length & ~1)).ToArray());
        }

        public void Dispose() => _synth.Dispose();
    }
}
