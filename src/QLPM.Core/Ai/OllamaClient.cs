using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Serialization;

namespace QLPM.Core.Ai;

/// <summary>
/// Ollama chạy trên chính máy GV (API /api/tags, /api/chat). Chỉ nhận địa chỉ loopback để số liệu không rời máy.
/// Tài liệu được rút chữ tại chỗ (<see cref="DocumentText"/>); ảnh gửi kèm cho mô hình đọc được ảnh.
/// </summary>
public sealed class OllamaClient : IAiClient
{
    public const string DefaultUrl = "http://127.0.0.1:11434";
    private readonly HttpClient _http;
    private readonly Uri _base;

    private OllamaClient(HttpClient http, Uri baseUri)
    {
        _http = http;
        _base = baseUri;
    }

    public string Provider => AiProviders.Ollama;
    public bool SendsDataOffMachine => false;

    /// <returns>null + mã lỗi: not-configured, bad-url, not-local.</returns>
    public static OllamaClient? Create(string? url, HttpClient http, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(url)) { error = "not-configured"; return null; }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) { error = "bad-url"; return null; }
        if (!uri.IsLoopback) { error = "not-local"; return null; }
        return new OllamaClient(http, uri);
    }

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        var tags = await SendAsync(() => _http.GetFromJsonAsync<TagsResponse>(new Uri(_base, "/api/tags"), ct)).ConfigureAwait(false);
        return (tags?.Models ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new AiModelInfo(m.Name!, m.Name!, m.Details?.ParameterSize))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct)
    {
        var messages = new List<WireMessage>();
        if (!string.IsNullOrWhiteSpace(request.System)) messages.Add(new WireMessage("system", request.System, null));
        foreach (var m in request.Messages) messages.Add(ToWire(m));
        int chars = messages.Sum(m => m.Content.Length);
        // Ollama mặc định chỉ nhớ 2–4 nghìn token và cắt im lặng phần đầu: đặt đủ chỗ cho tài liệu + câu trả lời.
        int context = Math.Clamp(chars / 3 + request.MaxTokens + 512, 8192, 65536);
        var body = new ChatRequest(request.Model, messages, false, new ChatOptions(request.MaxTokens, context, request.Temperature));
        var response = await SendAsync(async () =>
        {
            // Gửi kèm Content-Length (không chunked): proxy/máy chủ tương thích Ollama không phải lúc nào cũng nhận chunked.
            using var content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var r = await _http.PostAsync(new Uri(_base, "/api/chat"), content, ct).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode)
            {
                string detail = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw new AiException((int)r.StatusCode == 404
                    ? $"Ollama chưa có mô hình \"{request.Model}\". Chạy: ollama pull {request.Model}"
                    : $"Ollama báo lỗi {(int)r.StatusCode}: {Short(detail)}");
            }
            return await r.Content.ReadFromJsonAsync<ChatResponse>(ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
        string text = response?.Message?.Content ?? "";
        if (text.Length == 0) throw new AiException("Ollama không trả lời.");
        return new AiReply(text, response!.DoneReason == "length");
    }

    private static WireMessage ToWire(ChatMessage m)
    {
        var text = new StringBuilder(m.Text);
        List<string>? images = null;
        foreach (var a in m.Attachments ?? [])
        {
            if (DocumentText.IsImage(a)) (images ??= []).Add(Convert.ToBase64String(a.Bytes));
            else text.Append($"\n\n<tai_lieu ten=\"{a.FileName}\">\n{DocumentText.Extract(a)}\n</tai_lieu>");
        }
        return new WireMessage(m.Role == ChatRole.User ? "user" : "assistant", text.ToString(), images);
    }

    private async Task<T> SendAsync<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException || ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            throw new AiException($"Không kết nối được Ollama tại {_base}. Ollama đã được cài và đang chạy chưa?", ex);
        }
        catch (HttpRequestException ex) { throw new AiException("Ollama báo lỗi: " + ex.Message, ex); }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            throw new AiException("Ollama trả lời quá lâu. Máy không có GPU nên chọn mô hình nhỏ hơn.", ex);
        }
    }

    internal static string Short(string s) => s.Length > 300 ? s[..300] + "…" : s;

    private sealed record TagsResponse([property: JsonPropertyName("models")] List<TagModel>? Models);
    private sealed record TagModel([property: JsonPropertyName("name")] string? Name, [property: JsonPropertyName("details")] TagDetails? Details);
    private sealed record TagDetails([property: JsonPropertyName("parameter_size")] string? ParameterSize);

    private sealed record WireMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("images"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? Images);

    private sealed record ChatOptions(
        [property: JsonPropertyName("num_predict")] int NumPredict,
        [property: JsonPropertyName("num_ctx")] int NumCtx,
        [property: JsonPropertyName("temperature"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Temperature);

    private sealed record ChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] List<WireMessage> Messages,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("options")] ChatOptions Options);

    private sealed record ChatResponse(
        [property: JsonPropertyName("message")] WireMessage? Message,
        [property: JsonPropertyName("done_reason")] string? DoneReason);
}
