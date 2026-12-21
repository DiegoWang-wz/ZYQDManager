using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZYQDManager.Services;

/// <summary>OA 下发接口的公共配置。</summary>
public sealed class OaApiOptions
{
    public const string SectionName = "OaApi";
    public const string HttpClientName = "OaApi";

    public string BaseUrl { get; set; } = "http://192.168.3.160:38000";
}

public sealed record OaUploadResult(bool Ok, string? DocId, string? Message, string? Raw = null);

public sealed record OaCreateFlowResult(
    bool Ok, string? Message, string? Raw, string? Lcbh = null, string? WorkflowNum = null);

/// <summary>OA 流程创建请求，字段名必须与接口约定完全一致。</summary>
public sealed class OaCreateFlowRequest
{
    [JsonPropertyName("lcbt")]
    public string Lcbt { get; set; } = "";

    [JsonPropertyName("isNextFlow")]
    public string IsNextFlow { get; set; } = "1";

    [JsonPropertyName("SQR")]
    public string SQR { get; set; } = "";

    [JsonPropertyName("SQRQ")]
    public string SQRQ { get; set; } = "";

    [JsonPropertyName("BZ")]
    public string BZ { get; set; } = "";

    [JsonPropertyName("FJ")]
    public string FJ { get; set; } = "";

    [JsonPropertyName("XSDDH")]
    public string XSDDH { get; set; } = "";

    [JsonPropertyName("zxdw1")]
    public string Zxdw1 { get; set; } = "0";

    [JsonPropertyName("cj")]
    public string Cj { get; set; } = "4";

    [JsonPropertyName("GGSM")]
    public string GGSM { get; set; } = "";
}

/// <summary>装箱单 OA 下发：上传附件拿 docid，再创建 OA 流程。</summary>
public class OaDispatchService
{
    private const string UploadPath = "jc_cn_hq/OA_ALL/API_u1rSc";
    private const string CreatePath = "jc_cn_hq/OA_ALL/API_hoEbQ";
    // 与 Postman 中 form-data 文件字段一致：.xlsx 使用标准 Excel MIME，
    // 不再用 application/octet-stream。
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    static OaDispatchService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private readonly IHttpClientFactory _factory;
    private readonly ILogger<OaDispatchService> _logger;

    public OaDispatchService(IHttpClientFactory factory, ILogger<OaDispatchService> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    /// <summary>上传 Excel，返回接口给的 docid。</summary>
    public async Task<OaUploadResult> UploadFileAsync(
        byte[] fileBytes, string fileName, string userCode, CancellationToken ct = default)
    {
        if (fileBytes.Length == 0) return new(false, null, "导出的 Excel 文件为空", null);

        try
        {
            var client = _factory.CreateClient(OaApiOptions.HttpClientName);
            client.DefaultRequestHeaders.ExpectContinue = false;

            // MultipartFormDataContent 序列化 header 时会把中文文件名里的非 ASCII 字符
            // 替换成 '?'（wire 上变成 filename="123231???.xlsx"），OA 保存附件失败。
            // 改为手工拼 multipart 字节：文件名按 UTF-8 写入并在 Content-Type 声明 charset=UTF-8，
            // 让网关按 UTF-8 解 filename（不声明时按 ISO-8859-1 解，中文会乱码）。
            var rawFileName = fileName
                .Replace("\"", "_")
                .Replace("\\", "_")
                .Replace("\r", "")
                .Replace("\n", "");
            var (body, contentType) = BuildMultipartBody(fileBytes, rawFileName, userCode ?? "");
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

            // 诊断：把整个请求头完整打印到 console，便于和 Apifox 成功请求逐项对比。
            Console.WriteLine("===== OA UPLOAD REQUEST =====");
            Console.WriteLine($"POST {client.BaseAddress}{UploadPath}");
            Console.WriteLine("--- HTTP request headers ---");
            foreach (var h in client.DefaultRequestHeaders)
                Console.WriteLine($"{h.Key}: {string.Join(", ", h.Value)}");
            Console.WriteLine($"Content-Type: {contentType}");
            Console.WriteLine("--- part[0] file ---");
            Console.WriteLine($"Content-Disposition: form-data; name=\"file\"; filename=\"{rawFileName}\"; " +
                              $"filename*=UTF-8''{Uri.EscapeDataString(rawFileName)}");
            Console.WriteLine($"Content-Type: {ExcelContentType}");
            Console.WriteLine($"file bytes: {fileBytes.Length}");
            Console.WriteLine("--- part[1] userCode ---");
            Console.WriteLine("Content-Disposition: form-data; name=\"userCode\"");
            Console.WriteLine("Content-Type: (none)");
            Console.WriteLine($"userCode value: {userCode}");
            Console.WriteLine("--- raw multipart body head (first 600 bytes, UTF-8) ---");
            Console.WriteLine(Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 600)));
            Console.WriteLine("===== END REQUEST =====");

            using var response = await client.PostAsync(UploadPath, content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            Console.WriteLine($"===== OA UPLOAD RESPONSE status={(int)response.StatusCode} =====");
            Console.WriteLine($"response headers: {response.Headers}");
            Console.WriteLine(text);
            Console.WriteLine("===== END RESPONSE =====");
            if (!response.IsSuccessStatusCode)
                return new(false, null, $"HTTP {(int)response.StatusCode}", text);

            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var ok = !root.TryGetProperty("apistatus", out var status) || IsTrue(status);
                var docId = OptionalString(root, "docid");
                var message = OptionalString(root, "apimsg");

                if (!ok)
                    return new(false, docId,
                        string.IsNullOrWhiteSpace(message) ? "OA 附件上传失败" : message, text);
                if (string.IsNullOrWhiteSpace(docId))
                    return new(false, null,
                        string.IsNullOrWhiteSpace(message) ? "OA 上传未返回 docid" : message, text);

                return new(true, docId, message, text);
            }
            catch (JsonException)
            {
                return new(false, null, "OA 上传返回内容不是 JSON", text);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OA upload failed, userCode={UserCode}, fileName={FileName}", userCode, fileName);
            return new(false, null, "OA 附件上传异常：" + ex.Message, null);
        }
    }

    /// <summary>
    /// 手工拼 multipart/form-data 请求体。不能交给 MultipartFormDataContent 序列化，
    /// 它会在 header 里把非 ASCII 文件名替换成 '?'。
    /// 文件名按 UTF-8 写入，并在 Content-Type 上声明 charset=UTF-8：
    /// 网关（iPaaS/Netty/Servlet 容器）靠这个 charset 决定如何解 part 头的 filename，
    /// 不声明时按 ISO-8859-1 解，中文必乱码。另外补一条 RFC 5987 的 filename* 兜底。
    /// </summary>
    private static (byte[] Body, string ContentType) BuildMultipartBody(
        byte[] fileBytes, string fileName, string userCode)
    {
        var utf8 = new UTF8Encoding(false);
        var boundary = "----OAUploadBoundary" + Guid.NewGuid().ToString("N");
        using var ms = new MemoryStream();

        void WriteBytes(byte[] bytes) => ms.Write(bytes, 0, bytes.Length);

        void WriteLine(string s) => WriteBytes(utf8.GetBytes(s + "\r\n"));

        // 文件字段：filename 写 UTF-8 字节，另附 filename*=UTF-8''<百分号编码>。
        var rfc5987Name = Uri.EscapeDataString(fileName);
        WriteLine($"--{boundary}");
        WriteLine($"Content-Disposition: form-data; name=\"file\"; filename=\"{fileName}\"; " +
                  $"filename*=UTF-8''{rfc5987Name}");
        WriteLine($"Content-Type: {ExcelContentType}");
        WriteLine("");
        ms.Write(fileBytes, 0, fileBytes.Length);
        WriteLine("");

        // 文本字段：不带 Content-Type，与 Apifox/Postman 一致。
        WriteLine($"--{boundary}");
        WriteLine("Content-Disposition: form-data; name=\"userCode\"");
        WriteLine("");
        var userBytes = utf8.GetBytes(userCode ?? "");
        ms.Write(userBytes, 0, userBytes.Length);
        WriteLine("");

        WriteLine($"--{boundary}--");

        return (ms.ToArray(), $"multipart/form-data; boundary={boundary}; charset=UTF-8");
    }

    /// <summary>创建 OA 流程。</summary>
    public async Task<OaCreateFlowResult> CreateFlowAsync(
        OaCreateFlowRequest request, CancellationToken ct = default)
    {
        try
        {
            var client = _factory.CreateClient(OaApiOptions.HttpClientName);
            var json = JsonSerializer.Serialize(request, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            Console.WriteLine("===== OA CREATE FLOW REQUEST =====");
            Console.WriteLine($"POST {client.BaseAddress}{CreatePath}");
            Console.WriteLine("--- HTTP request headers ---");
            foreach (var h in client.DefaultRequestHeaders)
                Console.WriteLine($"{h.Key}: {string.Join(", ", h.Value)}");
            Console.WriteLine($"Content-Type: application/json; charset=utf-8");
            Console.WriteLine("--- body ---");
            Console.WriteLine(json);
            Console.WriteLine("===== END REQUEST =====");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var response = await client.PostAsync(CreatePath, content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();
            Console.WriteLine($"OA create flow elapsed: {sw.ElapsedMilliseconds} ms");
            Console.WriteLine($"===== OA CREATE FLOW RESPONSE status={(int)response.StatusCode} =====");
            Console.WriteLine($"response headers: {response.Headers}");
            Console.WriteLine(text);
            Console.WriteLine("===== END RESPONSE =====");
            if (!response.IsSuccessStatusCode)
                return new(false, $"创建流程失败（{(int)response.StatusCode}）：{text}", text);

            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;

                var ok = true;
                if (root.TryGetProperty("apistatus", out var status))
                    ok = IsTrue(status);
                else if (root.TryGetProperty("result", out var result))
                    ok = IsTrue(result);
                else if (root.TryGetProperty("success", out var success))
                    ok = IsTrue(success);
                else if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number)
                    ok = code.GetInt32() == 200;

                var message = OptionalString(root, "apimsg")
                              ?? OptionalString(root, "msg")
                              ?? OptionalString(root, "message");
                // workflow_num 才是 OA 页面显示的流程编号；为空时回退到 lcbh / lcb。
                var lcbh = OptionalString(root, "lcbh") ?? OptionalString(root, "lcb");
                var workflowNum = OptionalString(root, "workflow_num");
                return new(ok, message, text, lcbh, workflowNum);
            }
            catch (JsonException)
            {
                // 接口可能只返回纯文本；HTTP 200 即认为成功，原文留给排查。
                return new(true, text, text);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OA create flow failed, title={Title}", request.Lcbt);
            return new(false, "创建流程异常：" + ex.Message, null);
        }
    }

    private static bool IsTrue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => string.Equals(element.GetString(), "true", StringComparison.OrdinalIgnoreCase)
                                || element.GetString() == "1",
        JsonValueKind.Number => element.TryGetInt32(out var value) && value == 1,
        _ => false
    };

    private static string? OptionalString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element)) return null;
        if (element.ValueKind == JsonValueKind.Null) return null;
        if (element.ValueKind == JsonValueKind.String) return element.GetString();
        return element.ToString();
    }
}
