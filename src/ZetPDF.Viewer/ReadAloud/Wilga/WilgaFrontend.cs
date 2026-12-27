using System.Text;
using System.Text.Json;
using Wasmtime;

namespace ZetPDF.Viewer.ReadAloud.Wilga;

/// <summary>Fonemy jednej wypowiedzi: identyfikatory i akcenty dla modelu.</summary>
internal sealed record WilgaPhonemes(long[] Ids, long[] Stress);

/// <summary>
/// Moduł wymowy Wilgi (oryginalny WebAssembly autorów): liczby, daty, skróty i reguły wymowy. Działa w piaskownicy
/// Wasmtime bez żadnych importów (brak dostępu do plików i sieci). Nie jest bezpieczny wątkowo.
/// </summary>
internal sealed class WilgaFrontend : IDisposable
{
    private readonly Engine _engine = new();
    private readonly Module _module;
    private readonly bool _normalizes;
    private Store? _store;
    private Memory _memory = null!;
    private Func<int, int> _alloc = null!;
    private Action<int> _free = null!;
    private Instance _instance = null!;

    public WilgaFrontend(string path)
    {
        try
        {
            _module = Module.FromFile(_engine, path);
            _normalizes = _module.Exports.Any(e => e.Name == "normalize");
            Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Start()
    {
        _store?.Dispose();
        _store = new Store(_engine);
        _instance = new Instance(_store, _module);
        _memory = _instance.GetMemory("memory") ?? throw new InvalidDataException("frontend.wasm: memory");
        _alloc = _instance.GetFunction<int, int>("alloc") ?? throw new InvalidDataException("frontend.wasm: alloc");
        _free = _instance.GetAction<int>("free_string") ?? throw new InvalidDataException("frontend.wasm: free_string");
    }

    /// <summary>Tekst z liczbami i skrótami zapisanymi słowami (angielski moduł robi to dopiero w <see cref="Phonemize"/>).</summary>
    public string Normalize(string text)
    {
        if (!_normalizes) return text;
        using var json = Call("normalize", text);
        return json is not null && json.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? text : text;
    }

    /// <summary>Fonemy albo null, gdy tekstu nie da się wymówić.</summary>
    public WilgaPhonemes? Phonemize(string text)
    {
        using var json = Call("phonemize", text);
        if (json is null || !json.RootElement.TryGetProperty("ids", out var ids)) return null;
        return new WilgaPhonemes(Longs(ids), Longs(json.RootElement.GetProperty("stress")));
        static long[] Longs(JsonElement e) => e.EnumerateArray().Select(v => v.GetInt64()).ToArray();
    }

    private JsonDocument? Call(string name, string text)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            int input = _alloc(bytes.Length);
            bytes.CopyTo(_memory.GetSpan((uint)input, bytes.Length));
            int output = _instance.GetFunction<int, int, int>(name)!(input, bytes.Length);
            var result = _memory.ReadNullTerminatedString((uint)output);
            _free(output);
            return JsonDocument.Parse(result);
        }
        catch (WasmtimeException)
        {
            // Pułapka w module zostawia go w nieznanym stanie: nowa instancja, a ten fragment zostaje pominięty.
            Start();
            return null;
        }
    }

    public void Dispose()
    {
        _store?.Dispose();
        _module?.Dispose();
        _engine.Dispose();
    }
}
