using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Services;

namespace ZetPDF.Viewer.ReadAloud.Export;

public enum AudioFormat { Mp3, Wav }

public sealed record AudioExportOptions
{
    public AudioFormat Format { get; init; } = AudioFormat.Mp3;
    public AudioSplit Split { get; init; } = AudioSplit.Chapters;
    public required SpeechVoice Voice { get; init; }
    public int Rate { get; init; }
    public bool SkipHeadersAndFooters { get; init; } = true;
    /// <summary>Strony od 0; null = wszystkie.</summary>
    public IReadOnlyList<int>? Pages { get; init; }
}

/// <param name="Resumed">Część nagrania pochodzi z przerwanej wcześniej konwersji.</param>
public sealed record AudioExportResult(IReadOnlyList<string> Files, bool Resumed, TimeSpan Duration);

/// <summary>
/// Nagrywa dokument syntezatorem do plików MP3 lub WAV. Postęp leży w folderze wyników w podfolderze „.zetpdf-audio-…”: surowy dźwięk bieżącego
/// rozdziału i lista gotowych. Ponowne uruchomienie z tym samym dokumentem, ustawieniami i folderem zaczyna od miejsca przerwania;
/// po ukończeniu podfolder znika.
/// </summary>
public sealed class AudioExportService
{
    private const int Mp3Bitrate = 64000;
    private static readonly TimeSpan ChapterGap = TimeSpan.FromSeconds(1);
    private readonly IPdfRenderer _renderer;
    private readonly ISpeechRecorderFactory _speech;

    public AudioExportService(IPdfRenderer renderer, ISpeechRecorderFactory speech)
    {
        _renderer = renderer;
        _speech = speech;
    }

    public IReadOnlyList<SpeechVoice> Voices => _speech.Voices;

    internal sealed class State
    {
        /// <summary>Gotowe pliki kolejnych rozdziałów (sama nazwa).</summary>
        public List<string> Files { get; set; } = new();
        /// <summary>Porcje bieżącego rozdziału zapisane w pliku PCM i jego długość po ostatniej z nich.</summary>
        public int Chunks { get; set; }
        public long PcmBytes { get; set; }
        public double Seconds { get; set; }
    }

    public Task<AudioExportResult> ExportAsync(byte[] pdf, AudioExportOptions options, string folder, string baseName, IProgress<OperationProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => RunAsync(pdf, options, folder, baseName, progress, ct), ct);

    private async Task<AudioExportResult> RunAsync(byte[] pdf, AudioExportOptions options, string folder, string baseName, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (options.Format == AudioFormat.Mp3 && !Mp3Encoder.IsAvailable()) throw new NotSupportedException("No MP3 encoder.").WithMessageKey("Viewer.Audio.Error.NoMp3");
        var chapters = await ReadAsync(pdf, options, baseName, ct).ConfigureAwait(false);
        if (chapters.Count == 0) throw new InvalidOperationException("No text to record.").WithMessageKey("Viewer.Audio.Error.NoText");

        Directory.CreateDirectory(folder);
        var work = Path.Combine(folder, ".zetpdf-audio-" + Key(pdf, options, baseName));
        Directory.CreateDirectory(work);
        var stateFile = Path.Combine(work, "state.json");
        var pcmFile = Path.Combine(work, "part.pcm");
        var state = Load(stateFile);
        // Gotowy plik usunięty przez użytkownika: nagranie od tego rozdziału.
        int intact = state.Files.TakeWhile(f => File.Exists(Path.Combine(folder, f))).Count();
        if (intact < state.Files.Count || intact > chapters.Count) state = new State { Files = state.Files.Take(Math.Min(intact, chapters.Count)).ToList() };
        bool resumed = state.Files.Count > 0 || state.Chunks > 0;

        double total = chapters.Sum(c => (double)c.Text.Length), done = chapters.Take(state.Files.Count).Sum(c => (double)c.Text.Length);
        using var recorder = _speech.Create(options.Voice, options.Rate);
        for (int index = state.Files.Count; index < chapters.Count; index++)
        {
            var chapter = chapters[index];
            var chunks = chapter.Chunks();
            using (var pcm = new FileStream(pcmFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                if (pcm.Length < state.PcmBytes || state.Chunks > chunks.Count) { state.Chunks = 0; state.PcmBytes = 0; }
                pcm.SetLength(state.PcmBytes); // porcja przerwana w połowie idzie od nowa
                pcm.Position = state.PcmBytes;
                double spoken = chunks.Take(state.Chunks).Sum(c => (double)c.Length);
                while (state.Chunks < chunks.Count)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new OperationProgress(Math.Min(0.99, (done + spoken) / total), chapter.Title));
                    recorder.Speak(chunks[state.Chunks], s => pcm.Write(MemoryMarshal.AsBytes(s.AsSpan())), ct);
                    pcm.Flush(flushToDisk: false);
                    spoken += chunks[state.Chunks].Length;
                    state.Chunks++;
                    state.PcmBytes = pcm.Length;
                    Save(stateFile, state);
                }
                pcm.Write(new byte[(int)(recorder.SampleRate * ChapterGap.TotalSeconds) * 2]);
                pcm.Position = 0;
                double seconds = pcm.Length / 2.0 / recorder.SampleRate;
                var name = FileName(chapter.Title, index, chapters.Count, options.Format, folder);
                Finish(pcm, recorder.SampleRate, chapter.Title, baseName, index + 1, chapters.Count, options, Path.Combine(work, "part" + Path.GetExtension(name)), Path.Combine(folder, name), ct);
                state = new State { Files = state.Files.Append(name).ToList(), Seconds = state.Seconds + seconds };
                Save(stateFile, state);
            }
            done += chapter.Text.Length;
        }
        foreach (var f in new[] { stateFile, pcmFile }) File.Delete(f);
        try { Directory.Delete(work); } // tylko pusty; cudzy plik w środku zostaje
        catch (IOException) { }
        progress?.Report(new OperationProgress(1, null));
        return new AudioExportResult(state.Files.Select(f => Path.Combine(folder, f)).ToList(), resumed, TimeSpan.FromSeconds(state.Seconds));
    }

    private async Task<IReadOnlyList<AudioChapter>> ReadAsync(byte[] pdf, AudioExportOptions options, string title, CancellationToken ct)
    {
        using var doc = await _renderer.OpenAsync(pdf, null, ct).ConfigureAwait(false);
        var pages = new List<PageText>();
        foreach (int p in options.Pages ?? Enumerable.Range(0, doc.PageCount).ToList())
        {
            ct.ThrowIfCancellationRequested();
            pages.Add(await doc.GetPageTextAsync(p, ct).ConfigureAwait(false));
        }
        IReadOnlyList<PageText> texts = options.SkipHeadersAndFooters ? AudioText.WithoutHeadersAndFooters(pages) : pages;
        var bookmarks = options.Split == AudioSplit.None ? BookmarkNode.NoChildren : await doc.GetBookmarksAsync(ct).ConfigureAwait(false);
        return AudioText.Chapters(texts, bookmarks, options.Split, title);
    }

    private static void Finish(Stream pcm, int rate, string title, string album, int track, int tracks, AudioExportOptions options, string temp, string path, CancellationToken ct)
    {
        try
        {
            if (options.Format == AudioFormat.Mp3)
            {
                var raw = temp + ".raw.mp3"; // zapis Media Foundation rozpoznaje format po rozszerzeniu
                Mp3Encoder.Encode(pcm, rate, raw, Mp3Bitrate, ct);
                using (var output = File.Create(temp))
                using (var input = File.OpenRead(raw))
                {
                    output.Write(Id3(title, album, track, tracks, options.Voice.Bundled ? options.Voice.Name + ", CC BY-NC 4.0" : options.Voice.Name));
                    SkipId3(input);
                    input.CopyTo(output);
                }
                File.Delete(raw);
            }
            else
            {
                if (pcm.Length > uint.MaxValue - 100) throw new InvalidOperationException("WAV is limited to 4 GB.").WithMessageKey("Viewer.Audio.Error.WavTooLong");
                using var output = File.Create(temp);
                output.Write(WavHeader(pcm.Length, rate));
                pcm.CopyTo(output);
            }
            File.Move(temp, path); // ten sam dysk: plik pojawia się od razu cały
        }
        finally
        {
            foreach (var f in new[] { temp, temp + ".raw.mp3" }) if (File.Exists(f)) File.Delete(f);
        }
    }

    internal static byte[] WavHeader(long length, int rate)
    {
        var h = new byte[44];
        void Text(int at, string s) => Encoding.ASCII.GetBytes(s, 0, 4, h, at);
        void Int(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at), v);
        Text(0, "RIFF"); Int(4, (uint)(length + 36)); Text(8, "WAVE"); Text(12, "fmt "); Int(16, 16);
        h[20] = 1; h[22] = 1; Int(24, (uint)rate); Int(28, (uint)rate * 2); h[32] = 2; h[34] = 16;
        Text(36, "data"); Int(40, (uint)length);
        return h;
    }

    /// <summary>Znacznik ID3v2.3: tytuł, album (dokument), numer ścieżki, głos.</summary>
    private static byte[] Id3(string title, string album, int track, int tracks, string voice)
    {
        using var frames = new MemoryStream();
        void Frame(string id, string value)
        {
            var data = new byte[] { 1 }.Concat(Encoding.Unicode.GetPreamble()).Concat(Encoding.Unicode.GetBytes(value)).ToArray();
            frames.Write(Encoding.ASCII.GetBytes(id));
            frames.Write(new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, (byte)0, (byte)0 });
            frames.Write(data);
        }
        Frame("TIT2", title);
        Frame("TALB", album);
        Frame("TRCK", $"{track}/{tracks}");
        Frame("TPE1", voice);
        int n = (int)frames.Length;
        return Encoding.ASCII.GetBytes("ID3").Concat(new byte[] { 3, 0, 0, (byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127) }).Concat(frames.ToArray()).ToArray();
    }

    /// <summary>Koder Windows zaczyna plik własnym znacznikiem (tylko długość i nazwa kodera); dwa znaczniki naraz mylą odtwarzacze.</summary>
    private static void SkipId3(Stream input)
    {
        var h = new byte[10];
        if (input.ReadAtLeast(h, 10, throwOnEndOfStream: false) == 10 && h[0] == 'I' && h[1] == 'D' && h[2] == '3') input.Position = 10 + (h[6] << 21 | h[7] << 14 | h[8] << 7 | h[9]);
        else input.Position = 0;
    }

    private static string FileName(string title, int index, int count, AudioFormat format, string folder)
    {
        var clean = new string(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray()).Trim(' ', '.');
        if (clean.Length > 80) clean = clean[..80].Trim();
        if (clean.Length == 0) clean = (index + 1).ToString(CultureInfo.InvariantCulture);
        var prefix = count > 1 ? (index + 1).ToString("D" + Math.Max(2, count.ToString(CultureInfo.InvariantCulture).Length), CultureInfo.InvariantCulture) + " " : string.Empty;
        var ext = format == AudioFormat.Mp3 ? ".mp3" : ".wav";
        var name = prefix + clean + ext;
        for (int i = 2; File.Exists(Path.Combine(folder, name)); i++) name = $"{prefix}{clean} ({i}){ext}";
        return name;
    }

    private static string Key(byte[] pdf, AudioExportOptions o, string baseName)
    {
        var settings = $"1|{o.Format}|{o.Split}|{o.Voice.Name}|{o.Rate}|{o.SkipHeadersAndFooters}|{(o.Pages is null ? "*" : string.Join(',', o.Pages))}|{baseName}";
        return Convert.ToHexString(SHA256.HashData(SHA256.HashData(pdf).Concat(Encoding.UTF8.GetBytes(settings)).ToArray()))[..12].ToLowerInvariant();
    }

    private static State Load(string path)
    {
        try { return JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new State(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new State(); }
    }

    private static void Save(string path, State state) => SafeFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(state));
}
