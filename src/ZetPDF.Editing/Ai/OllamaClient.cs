using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZetPDF.Core.Localization;

namespace ZetPDF.Editing.Ai;

/// <summary>Ustawienia asystenta (sekcja „Ai” w settings.json).</summary>
public sealed class AiSettings
{
    public const string Key = "Ai";
    public const string DefaultAddress = "http://localhost:11434";
    public string Address { get; set; } = DefaultAddress;
    /// <summary>Zgoda na serwer poza tym komputerem; bez niej połączenie z takim adresem jest odrzucane, zanim cokolwiek zostanie wysłane.</summary>
    public bool AllowRemote { get; set; }
    public string Model { get; set; } = string.Empty;
    public string TargetLanguage { get; set; } = "pl";
}

/// <summary>
/// Połączenie z Ollamą. Domyślnie wyłącznie z tym komputerem: bez serwera proxy i bez przekierowań, a nazwa hosta musi wskazywać na adres
/// pętli zwrotnej. Treść dokumentów nie trafia do dziennika.
/// </summary>
public sealed class OllamaClient : IDisposable
{
    private readonly HttpClient _http;

    public OllamaClient() : this(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { }

    internal OllamaClient(HttpMessageHandler handler) => _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Adres serwera albo wyjątek z komunikatem, gdy adres jest zły lub prowadzi poza komputer bez zgody użytkownika.</summary>
    internal static Uri Endpoint(AiSettings settings, string path)
    {
        if (!Uri.TryCreate(settings.Address.Trim(), UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https") || root.UserInfo.Length > 0 || root.Query.Length > 0)
            throw new ArgumentException("Invalid Ollama address.").WithMessageKey("Edit.Ai.Error.Address");
        if (!settings.AllowRemote && !IsLocal(root)) throw new InvalidOperationException("Remote AI server is not allowed.").WithMessageKey("Edit.Ai.Error.Remote");
        return new Uri(root.GetLeftPart(UriPartial.Authority) + "/api/" + path);
    }

    /// <summary>„localhost” i adresy pętli zwrotnej. Inne nazwy są obce, nawet jeśli dziś wskazują ten komputer: wpis DNS może się zmienić.</summary>
    public static bool IsLocal(Uri uri) => uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));

    public async Task<IReadOnlyList<string>> GetModelsAsync(AiSettings settings, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint(settings, "tags"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await SendAsync(request, limit.Token, ct).ConfigureAwait(false);
        try
        {
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false));
            return (json?["models"] as JsonArray)?.Select(m => (string?)m?["name"]).OfType<string>().Where(n => n.Length > 0).Order(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new InvalidDataException("Unexpected Ollama response.", ex).WithMessageKey("Edit.Ai.Error.Response"); }
    }

    /// <summary>Odpowiedź modelu; <paramref name="onText"/> dostaje całość dotychczasowego tekstu po każdym fragmencie.</summary>
    /// <param name="format">Schemat JSON odpowiedzi albo null.</param>
    public async Task<string> ChatAsync(AiSettings settings, string system, string user, JsonNode? format = null, Action<string>? onText = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(settings.Model)) throw new InvalidOperationException("No model selected.").WithMessageKey("Edit.Ai.Error.NoModel");
        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["stream"] = true,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = user }),
            ["options"] = new JsonObject { ["temperature"] = 0.1, ["num_ctx"] = ContextTokens },
        };
        if (format is not null) body["format"] = format.DeepClone();
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(settings, "chat")) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await SendAsync(request, ct, ct).ConfigureAwait(false);
        var text = new StringBuilder();
        try
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), Encoding.UTF8);
            bool done = false;
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                var part = JsonNode.Parse(line);
                if ((string?)part?["error"] is { } error) throw new HttpRequestException(error).WithMessageKey("Edit.Ai.Error.Server", error);
                if ((string?)part?["message"]?["content"] is { Length: > 0 } piece)
                {
                    text.Append(piece);
                    onText?.Invoke(WithoutThinking(text.ToString()));
                }
                done = (bool?)part?["done"] == true;
            }
            if (!done) throw new IOException("Ollama closed the connection early.").WithMessageKey("Edit.Ai.Error.Interrupted");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new InvalidDataException("Unexpected Ollama response.", ex).WithMessageKey("Edit.Ai.Error.Response"); }
        catch (HttpIOException ex) { throw new IOException("Ollama closed the connection early.", ex).WithMessageKey("Edit.Ai.Error.Interrupted"); }
        return WithoutThinking(text.ToString()).Trim();
    }

    /// <summary>Okno kontekstu, o które program prosi model; porcje tekstu są do niego dobrane (<see cref="AiService"/>).</summary>
    internal const int ContextTokens = 8192;

    /// <summary>Niektóre modele wypisują rozumowanie w znacznikach think przed odpowiedzią.</summary>
    internal static string WithoutThinking(string text)
    {
        var start = text.TrimStart();
        if (!start.StartsWith("<think>", StringComparison.OrdinalIgnoreCase)) return text;
        int end = start.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? string.Empty : start[(end + 8)..].TrimStart();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct, CancellationToken user)
    {
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
        catch (Exception ex) when ((ex is HttpRequestException or SocketException or OperationCanceledException) && !user.IsCancellationRequested)
        {
            throw new HttpRequestException("Cannot reach Ollama.", ex).WithMessageKey("Edit.Ai.Error.Connection");
        }
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            string detail = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            try { detail = (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))?["error"] ?? detail; }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            throw new HttpRequestException("Ollama error: " + detail).WithMessageKey("Edit.Ai.Error.Server", detail);
        }
    }

    public void Dispose() => _http.Dispose();
}
