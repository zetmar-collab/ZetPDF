using Microsoft.Extensions.Logging;
using ZetPDF.Viewer.ReadAloud.Wilga;

namespace ZetPDF.Viewer.ReadAloud;

/// <summary>Domyślna fabryka: głosy Wilga z folderu programu i głosy SAPI 5 z systemu, wyjście na domyślne urządzenie audio.</summary>
public sealed class SpeechEngineFactory : ISpeechEngineFactory
{
    private readonly ILogger? _log;
    public SpeechEngineFactory(ILoggerFactory? log = null) => _log = log?.CreateLogger<SpeechEngineFactory>();
    public ISpeechEngine Create() => SpeechEngines.Create(WilgaVoices.DefaultRoot, silent: false, _log);
}

/// <summary>
/// Fabryka bez dźwięku: te same silniki, synteza i zdarzenia słów, ale nic nie trafia do głośników – dla testów
/// z pełnym kontenerem usług i trybu diagnostycznego exe.
/// </summary>
public sealed class SilentSpeechEngineFactory : ISpeechEngineFactory
{
    private readonly ILogger? _log;
    public SilentSpeechEngineFactory(ILoggerFactory? log = null) => _log = log?.CreateLogger<SilentSpeechEngineFactory>();
    public ISpeechEngine Create() => SpeechEngines.Create(WilgaVoices.DefaultRoot, silent: true, _log);
}

internal static class SpeechEngines
{
    /// <summary>Silnik ze wszystkich dostępnych źródeł głosów; bez Wilgi albo bez SAPI działa to drugie.</summary>
    public static ISpeechEngine Create(string wilgaRoot, bool silent, ILogger? log)
    {
        ISpeechEngine? wilga = null, system = null;
        Exception? failure = null;
        var voices = WilgaVoices.Find(wilgaRoot);
        if (voices.Count == 0) log?.LogWarning("Wilga voices not found in {Root}", wilgaRoot);
        else if (!WilgaVoices.RuntimeAvailable()) log?.LogWarning("Wilga voices need Visual C++ Redistributable 14.40 or newer");
        else wilga = new WilgaSpeechEngine(wilgaRoot, voices, rate => silent ? new SilentSink() : new WaveOutSink(rate));
        try { system = silent ? SystemSpeechEngine.CreateSilent(log) : new SystemSpeechEngine(log: log); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
            log?.LogWarning(ex, "System speech unavailable");
        }
        if (wilga is null) return system ?? throw new InvalidOperationException("No speech engine", failure);
        if (system is null) return wilga;
        return new CompositeSpeechEngine(new[] { wilga, system }, system.Voices.Count > 0 ? system : wilga);
    }
}
