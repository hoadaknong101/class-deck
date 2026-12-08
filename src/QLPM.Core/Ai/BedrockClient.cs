using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace QLPM.Core.Ai;

/// <summary>
/// Amazon Bedrock bằng API key (Authorization: Bearer). Danh sách mô hình = inference profile hệ thống (mô hình mới như
/// Claude 4 chỉ gọi được qua profile) + mô hình gọi trực tiếp (ON_DEMAND). Gọi bằng Converse API; PDF/Word/Excel/HTML/
/// văn bản gửi nguyên tệp (mô hình đọc cả bảng, hình trong PDF), định dạng khác rút chữ tại chỗ.
/// </summary>
public sealed partial class BedrockClient : IAiClient
{
    public const int MaxDocuments = 5;
    public const long MaxDocumentBytes = 4_500_000;
    public const int MaxImages = 20;
    public const long MaxImageBytes = 3_750_000;
    private static readonly string[] NativeDocuments = ["pdf", "csv", "doc", "docx", "xls", "xlsx", "html", "txt", "md"];

    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly Uri _control, _runtime;

    /// <param name="control">Ghi đè địa chỉ (test). Mặc định https://bedrock.&lt;vùng&gt;.amazonaws.com.</param>
    public BedrockClient(HttpClient http, string region, string apiKey, Uri? control = null, Uri? runtime = null)
    {
        if (!IsValidRegion(region)) throw new AiException($"Vùng AWS \"{region}\" không hợp lệ (vd. us-east-1, ap-southeast-1).");
        if (string.IsNullOrWhiteSpace(apiKey)) throw new AiException("Chưa nhập API key Bedrock.");
        _http = http;
        _apiKey = apiKey.Trim();
        _control = control ?? new Uri($"https://bedrock.{region}.amazonaws.com/");
        _runtime = runtime ?? new Uri($"https://bedrock-runtime.{region}.amazonaws.com/");
    }

    public string Provider => AiProviders.Bedrock;
    public bool SendsDataOffMachine => true;

    public static bool IsValidRegion(string? region) => region is not null && RegionPattern().IsMatch(region);

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        var models = new List<AiModelInfo>();
        string? next = null;
        int pages = 0;
        do
        {
            string url = "inference-profiles?type=SYSTEM_DEFINED&maxResults=1000" + (next is null ? "" : "&nextToken=" + Uri.EscapeDataString(next));
            var page = await SendAsync(HttpMethod.Get, new Uri(_control, url), null, ct).ConfigureAwait(false);
            foreach (var p in page["inferenceProfileSummaries"]?.AsArray() ?? [])
            {
                if ((string?)p?["status"] is { } status && status != "ACTIVE") continue;
                if ((string?)p?["inferenceProfileId"] is not { Length: > 0 } id) continue;
                models.Add(new AiModelInfo(id, (string?)p["inferenceProfileName"] ?? id, "profile " + id));
            }
            next = (string?)page["nextToken"];
        } while (next is { Length: > 0 } && ++pages < 10);

        var foundation = await SendAsync(HttpMethod.Get, new Uri(_control, "foundation-models?byOutputModality=TEXT&byInferenceType=ON_DEMAND"), null, ct)
            .ConfigureAwait(false);
        foreach (var m in foundation["modelSummaries"]?.AsArray() ?? [])
        {
            if ((string?)m?["modelLifecycle"]?["status"] is { } status && status != "ACTIVE") continue;
            if ((string?)m?["modelId"] is not { Length: > 0 } id) continue;
            if (m["inferenceTypesSupported"]?.AsArray().Select(t => (string?)t).Contains("ON_DEMAND") == false) continue;
            if (m["outputModalities"]?.AsArray().Select(t => (string?)t).Contains("TEXT") == false) continue;
            string name = $"{(string?)m["providerName"]} {(string?)m["modelName"]}".Trim();
            models.Add(new AiModelInfo(id, name.Length > 0 ? name : id, id));
        }
        return models.DistinctBy(m => m.Id).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct)
    {
        var body = BuildConverse(request);
        var uri = new Uri(_runtime, "model/" + Uri.EscapeDataString(request.Model) + "/converse");
        var reply = await SendAsync(HttpMethod.Post, uri, body, ct).ConfigureAwait(false);
        string text = string.Concat((reply["output"]?["message"]?["content"]?.AsArray() ?? [])
            .Select(c => (string?)c?["text"]).Where(t => t is not null));
        if (text.Length == 0) throw new AiException("Bedrock không trả lời chữ nào (stopReason: " + (string?)reply["stopReason"] + ").");
        return new AiReply(text, (string?)reply["stopReason"] == "max_tokens");
    }

    /// <summary>Thân yêu cầu Converse (public để test kiểm hình dạng).</summary>
    public static JsonObject BuildConverse(AiRequest request)
    {
        var messages = new JsonArray();
        int docs = 0, images = 0;
        foreach (var m in request.Messages)
        {
            var content = new JsonArray();
            foreach (var a in m.Attachments ?? [])
            {
                string ext = a.Extension == "jpg" ? "jpeg" : a.Extension;
                if (DocumentText.IsImage(a))
                {
                    if (++images > MaxImages) throw new AiException($"Bedrock nhận tối đa {MaxImages} ảnh mỗi lần.");
                    if (a.Bytes.Length > MaxImageBytes) throw new AiException($"{a.FileName}: ảnh lớn hơn 3,75 MB.");
                    content.Add(new JsonObject { ["image"] = new JsonObject { ["format"] = ext, ["source"] = new JsonObject { ["bytes"] = Convert.ToBase64String(a.Bytes) } } });
                }
                else if (NativeDocuments.Contains(ext) && a.Bytes.Length <= MaxDocumentBytes && docs < MaxDocuments)
                {
                    docs++;
                    // Tên trung tính (tên tệp có thể chứa lời nhắc chèn vào); tên thật đi trong phần chữ.
                    content.Add(new JsonObject { ["document"] = new JsonObject
                    {
                        ["format"] = ext, ["name"] = $"TaiLieu{docs}",
                        ["source"] = new JsonObject { ["bytes"] = Convert.ToBase64String(a.Bytes) },
                    } });
                    content.Add(new JsonObject { ["text"] = $"(TaiLieu{docs} là tệp \"{a.FileName}\")" });
                }
                else
                {
                    content.Add(new JsonObject { ["text"] = $"<tai_lieu ten=\"{a.FileName}\">\n{DocumentText.Extract(a)}\n</tai_lieu>" });
                }
            }
            // Converse yêu cầu khối chữ không rỗng.
            content.Add(new JsonObject { ["text"] = string.IsNullOrWhiteSpace(m.Text) ? "(xem tài liệu đính kèm)" : m.Text });
            messages.Add(new JsonObject { ["role"] = m.Role == ChatRole.User ? "user" : "assistant", ["content"] = content });
        }
        var body = new JsonObject
        {
            ["messages"] = messages,
            ["inferenceConfig"] = new JsonObject { ["maxTokens"] = request.MaxTokens },
        };
        if (request.Temperature is { } t) body["inferenceConfig"]!["temperature"] = t;
        if (!string.IsNullOrWhiteSpace(request.System)) body["system"] = new JsonArray(new JsonObject { ["text"] = request.System });
        return body;
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, Uri uri, JsonObject? body, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(method, uri);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        // Gửi kèm Content-Length (không chunked): một số máy chủ/proxy từ chối thân chunked.
        if (body is not null) message.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await _http.SendAsync(message, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new AiException("Không kết nối được tới AWS (" + uri.Host + "): " + ex.Message, ex); }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException) { throw new AiException("Bedrock trả lời quá lâu.", ex); }
        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new AiException(Describe(response.StatusCode, text));
            try { return JsonNode.Parse(text) ?? new JsonObject(); }
            catch (JsonException ex) { throw new AiException("Bedrock trả về dữ liệu lạ.", ex); }
        }
    }

    /// <summary>Lỗi AWS thành câu GV hiểu được.</summary>
    internal static string Describe(HttpStatusCode status, string body)
    {
        string detail = "";
        try { detail = (string?)JsonNode.Parse(body)?["message"] ?? (string?)JsonNode.Parse(body)?["Message"] ?? ""; }
        catch (JsonException) { detail = OllamaClient.Short(body); }
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden when detail.Contains("model", StringComparison.OrdinalIgnoreCase)
                => "Tài khoản chưa được cấp quyền dùng mô hình này (mở Bedrock > Model access trên AWS Console). " + detail,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                => "API key sai, đã hết hạn, khác vùng AWS hoặc không có quyền Bedrock. " + detail,
            HttpStatusCode.NotFound => "Không có mô hình này ở vùng đã chọn. " + detail,
            HttpStatusCode.TooManyRequests => "Bedrock đang giới hạn số yêu cầu, thử lại sau ít phút. " + detail,
            HttpStatusCode.BadRequest when detail.Contains("on-demand", StringComparison.OrdinalIgnoreCase)
                => "Mô hình này phải gọi qua inference profile: chọn mục có chữ \"profile\" trong danh sách. " + detail,
            _ => $"Bedrock báo lỗi {(int)status}: {detail}",
        };
    }

    [GeneratedRegex(@"^[a-z]{2}(-gov|-iso[a-z]*)?-[a-z]+-\d{1,2}$")] private static partial Regex RegionPattern();
}
