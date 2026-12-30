using System.Globalization;
using System.Text;
using ZetPDF.Core.Contracts;
using ZetPDF.Rendering;
using ZetPDF.TestData;
using ZetPDF.Viewer.ReadAloud;
using ZetPDF.Viewer.ReadAloud.Export;

namespace ZetPDF.Viewer.Tests;

[Collection(PdfiumCollection.Name)]
public class AudioExportTests
{
    /// <summary>Ton zamiast mowy: 10 ms na znak. Zapamiętuje wypowiedzi i na życzenie przerywa.</summary>
    private sealed class Tone : ISpeechRecorderFactory
    {
        public List<string> Spoken { get; } = new();
        public int StopAfter { get; set; } = int.MaxValue;
        public int Rate { get; init; } = 24000;
        public CancellationTokenSource Cancel { get; set; } = new();
        public IReadOnlyList<SpeechVoice> Voices { get; } = new[] { new SpeechVoice("Ton", CultureInfo.GetCultureInfo("pl-PL")) };
        public ISpeechRecorder Create(SpeechVoice voice, int rate) => new Recorder(this);

        private sealed class Recorder(Tone owner) : ISpeechRecorder
        {
            public int SampleRate => owner.Rate;
            public void Speak(string text, Action<short[]> output, CancellationToken ct)
            {
                var samples = Enumerable.Range(0, text.Length * owner.Rate / 100).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / owner.Rate))).ToArray();
                output(samples[..(samples.Length / 2)]);
                if (owner.Spoken.Count >= owner.StopAfter) owner.Cancel.Cancel();
                ct.ThrowIfCancellationRequested();
                output(samples[(samples.Length / 2)..]);
                owner.Spoken.Add(text);
            }
            public void Dispose() { }
        }
    }

    private static string NewDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ZetPDF żółć audio " + Guid.NewGuid().ToString("N"))).FullName;

    private static AudioExportOptions Options(Tone t, AudioFormat format, AudioSplit split = AudioSplit.Chapters) => new() { Voice = t.Voices[0], Format = format, Split = split, SkipHeadersAndFooters = false };

    [Fact]
    public async Task Chapters_become_separate_wav_files_with_correct_length()
    {
        var tone = new Tone();
        var dir = NewDir();
        try
        {
            var result = await new AudioExportService(new PdfiumRenderer(), tone).ExportAsync(SamplePdfFactory.WithBookmarks(3), Options(tone, AudioFormat.Wav), dir, "książka");
            Assert.Equal(3, result.Files.Count);
            Assert.Equal(result.Files.OrderBy(f => f), Directory.GetFileSystemEntries(dir).OrderBy(f => f)); // folder roboczy zniknął
            Assert.All(result.Files, f =>
            {
                var b = File.ReadAllBytes(f);
                Assert.Equal("RIFF", Encoding.ASCII.GetString(b, 0, 4));
                Assert.Equal(b.Length - 44, BitConverter.ToInt32(b, 40));
                Assert.Equal(24000, BitConverter.ToInt32(b, 24));
            });
            Assert.StartsWith("01 ", Path.GetFileName(result.Files[0]));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(24000)]
    [InlineData(22050)]
    public async Task Mp3_has_valid_frames_and_the_duration_of_the_speech(int rate)
    {
        if (!Mp3Encoder.IsAvailable()) return; // Windows N bez kodera
        var tone = new Tone { Rate = rate };
        var dir = NewDir();
        try
        {
            var result = await new AudioExportService(new PdfiumRenderer(), tone).ExportAsync(SamplePdfFactory.Text(2), Options(tone, AudioFormat.Mp3, AudioSplit.None), dir, "umowa");
            var b = File.ReadAllBytes(Assert.Single(result.Files));
            Assert.Equal("ID3", Encoding.ASCII.GetString(b, 0, 3));
            double seconds = Mp3Seconds(b);
            Assert.InRange(seconds, result.Duration.TotalSeconds - 0.2, result.Duration.TotalSeconds + 0.3);
            Assert.InRange(result.Duration.TotalSeconds, tone.Spoken.Sum(s => s.Length) / 100.0, tone.Spoken.Sum(s => s.Length) / 100.0 + 1.1);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Długość z nagłówków kolejnych ramek MPEG-1 Layer III.</summary>
    private static double Mp3Seconds(byte[] b)
    {
        int i = 10 + (b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9]);
        int[] kbps = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }, hz = { 44100, 48000, 32000 };
        double seconds = 0;
        while (i + 4 <= b.Length)
        {
            Assert.True(b[i] == 0xFF && (b[i + 1] & 0xFE) == 0xFA, $"no frame at {i} of {b.Length}: {Convert.ToHexString(b, i, Math.Min(24, b.Length - i))}; start {Convert.ToHexString(b, 10 + (b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9]), 12)}");
            int rate = hz[b[i + 2] >> 2 & 3];
            i += 144 * kbps[b[i + 2] >> 4] * 1000 / rate + (b[i + 2] >> 1 & 1);
            seconds += 1152.0 / rate;
        }
        return seconds;
    }

    [Fact]
    public async Task Interrupted_recording_resumes_without_repeating_or_losing_text()
    {
        var dir = NewDir();
        try
        {
            var pdf = SamplePdfFactory.Text(40);
            var whole = new Tone();
            var full = await new AudioExportService(new PdfiumRenderer(), whole).ExportAsync(pdf, Options(whole, AudioFormat.Wav, AudioSplit.None), Path.Combine(dir, "całe"), "umowa");
            Assert.True(whole.Spoken.Count > 4, whole.Spoken.Count.ToString());

            var tone = new Tone { StopAfter = 3 };
            var service = new AudioExportService(new PdfiumRenderer(), tone);
            var options = Options(tone, AudioFormat.Wav, AudioSplit.None);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExportAsync(pdf, options, dir, "umowa", null, tone.Cancel.Token));
            Assert.Empty(Directory.GetFiles(dir));
            tone.StopAfter = int.MaxValue;
            tone.Cancel = new CancellationTokenSource();
            var result = await service.ExportAsync(pdf, options, dir, "umowa");
            Assert.True(result.Resumed);
            Assert.False(full.Resumed);
            Assert.Equal(whole.Spoken, tone.Spoken);
            Assert.Equal(await File.ReadAllBytesAsync(full.Files[0]), await File.ReadAllBytesAsync(result.Files[0]));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static PageText Page(int index, params string[] lines)
    {
        var text = new StringBuilder();
        var chars = new List<TextChar>();
        for (int l = 0; l < lines.Length; l++)
        {
            double y = 800 - 700.0 * l / Math.Max(1, lines.Length - 1);
            for (int c = 0; c < lines[l].Length; c++) { text.Append(lines[l][c]); chars.Add(new TextChar(lines[l][c], new PdfRect(50 + c * 6, y, 55 + c * 6, y + 10), 10, false)); }
            text.Append("\r\n");
            chars.Add(new TextChar('\r', default, 10, true));
            chars.Add(new TextChar('\n', default, 10, true));
        }
        return new PageText(index, text.ToString(), chars);
    }

    [Fact]
    public void Repeated_headers_footers_and_page_numbers_are_skipped_but_body_stays()
    {
        var pages = Enumerable.Range(1, 5).Select(i => Page(i - 1, "Regulamin sklepu", $"Akapit {(char)('a' + i)} zaczyna się tutaj.", "Zwykła treść.", $"Zdanie {(char)('k' + i)} kończy stronę.", $"Strona {i} z 5")).ToList();
        var text = Assert.Single(AudioText.Chapters(AudioText.WithoutHeadersAndFooters(pages), BookmarkNode.NoChildren, AudioSplit.None, "x")).Text;
        Assert.DoesNotContain("Regulamin", text);
        Assert.DoesNotContain("Strona", text);
        Assert.Contains("Akapit b zaczyna", text);
        Assert.Contains("Zdanie p kończy", text);
        Assert.Equal(5, text.Split("Zwykła treść.").Length - 1);
    }

    [Fact]
    public void Chapter_starting_in_the_middle_of_a_page_begins_at_its_heading()
    {
        var pages = new[] { Page(0, "Wstęp", "Tekst wstępu.", "Rozdział A", "Tekst A."), Page(1, "Dalej A.", "Rozdział B", "Tekst B.") };
        double heading = pages[0].Chars[pages[0].Text.IndexOf("Rozdział", StringComparison.Ordinal)].Box.Top, second = pages[1].Chars[pages[1].Text.IndexOf("Rozdział", StringComparison.Ordinal)].Box.Top;
        var bookmarks = new[] { new BookmarkNode("B", 1, BookmarkNode.NoChildren, new PdfPoint(0, second)), new BookmarkNode("A", 0, BookmarkNode.NoChildren, new PdfPoint(0, heading)) };
        var chapters = AudioText.Chapters(pages, bookmarks, AudioSplit.Chapters, "Książka");
        Assert.Equal(new[] { ("Książka", "Wstęp Tekst wstępu."), ("A", "Rozdział A Tekst A. Dalej A."), ("B", "Rozdział B Tekst B.") }, chapters.Select(c => (c.Title, c.Text)));
    }

    [Fact]
    public async Task Bundled_voice_records_real_speech()
    {
        var root = WilgaSpeechTests.Root();
        if (root is null) return;
        var factory = new SpeechRecorderFactory(root);
        var dir = NewDir();
        try
        {
            var options = new AudioExportOptions { Voice = factory.Voices.First(v => v.Bundled), Format = Mp3Encoder.IsAvailable() ? AudioFormat.Mp3 : AudioFormat.Wav, Split = AudioSplit.None };
            var result = await new AudioExportService(new PdfiumRenderer(), factory).ExportAsync(SamplePdfFactory.Text(1), options, dir, "mowa");
            Assert.InRange(result.Duration.TotalSeconds, 3, 300);
            Assert.True(new FileInfo(result.Files[0]).Length > 10_000);
        }
        finally { Directory.Delete(dir, true); }
    }
}
