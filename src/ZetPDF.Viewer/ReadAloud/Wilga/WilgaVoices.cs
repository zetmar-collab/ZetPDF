using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ZetPDF.Viewer.ReadAloud.Wilga;

/// <summary>Głos Wilgi: opis dla interfejsu, język modelu i numer głosu w modelu.</summary>
internal sealed record WilgaVoice(SpeechVoice Voice, string Language, int Index);

/// <summary>Pliki głosów dołączone do programu: <c>voices\wilga\{pl,en}\{config.json,frontend.wasm,model.onnx}</c>.</summary>
internal static class WilgaVoices
{
    private static readonly (string Language, string Culture)[] Languages = { ("pl", "pl-PL"), ("en", "en-US") };

    /// <summary>ONNX Runtime korzysta z bibliotek Visual C++ z systemu; starsze wydania mogą zakończyć proces.</summary>
    private static readonly Version MinimumRuntime = new(14, 40);
    private static readonly string[] RuntimeFiles = { "msvcp140.dll", "msvcp140_1.dll", "vcruntime140.dll", "vcruntime140_1.dll" };

    public static string DefaultRoot => Path.Combine(AppContext.BaseDirectory, "voices", "wilga");

    /// <summary>Głosy z kompletnymi plikami; głos domyślny języka jest pierwszy. Uszkodzony opis języka pomija ten język.</summary>
    public static IReadOnlyList<WilgaVoice> Find(string root)
    {
        var result = new List<WilgaVoice>();
        foreach (var (language, culture) in Languages)
        {
            var dir = Path.Combine(root, language);
            if (!File.Exists(Path.Combine(dir, "model.onnx")) || !File.Exists(Path.Combine(dir, "frontend.wasm"))) continue;
            try
            {
                using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "config.json")));
                var names = config.RootElement.GetProperty("voices").EnumerateArray().Select(v => v.GetString()!).ToList();
                var first = config.RootElement.GetProperty("default_voice").GetString();
                var info = CultureInfo.GetCultureInfo(culture);
                result.AddRange(names
                    .Select((n, i) => new WilgaVoice(new SpeechVoice(char.ToUpperInvariant(n[0]) + n[1..] + " – Wilga", info, Bundled: true), language, i))
                    .OrderBy(v => names[v.Index] == first ? 0 : 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // brak lub uszkodzenie config.json
            }
        }
        return result;
    }

    /// <summary>Czy system ma biblioteki Visual C++ potrzebne modelowi (bez nich zostają głosy systemowe).</summary>
    public static bool RuntimeAvailable()
    {
        foreach (var file in RuntimeFiles)
        {
            var path = Path.Combine(Environment.SystemDirectory, file);
            if (!File.Exists(path)) return false;
            var v = FileVersionInfo.GetVersionInfo(path);
            if (new Version(v.FileMajorPart, v.FileMinorPart) < MinimumRuntime) return false;
        }
        return true;
    }
}
