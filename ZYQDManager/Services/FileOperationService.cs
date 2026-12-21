using System.Text.Json;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;

namespace ZYQDManager.Services;

/// <summary>
/// 本地文件加解密：调用 3.246 的 FileOperation 服务（EncodeLocalFile / DecodeLocalFile），
/// 参数只有 fileSrc（该机器上的绝对路径）+ Code，返回 { success, message, encrypted }。
/// 因为接口是「按路径原地加解密」，待处理的文件必须先落到解密服务能访问的目录（见 FileOperation:ShareRoot）。
/// </summary>
public class FileOperationService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly FileOperationOptions _opt;

    public FileOperationService(IHttpClientFactory httpFactory, IOptions<FileOperationOptions> options)
    {
        _httpFactory = httpFactory;
        _opt = options.Value;
    }

    public FileOperationOptions Options => _opt;

    /// <summary>原地加密：文件已加密时服务直接返回成功，不会重复加密。</summary>
    public Task<FileOpResult> EncodeFileAsync(string filePath, CancellationToken ct = default)
        => PostAsync("/FileOperation/EncodeLocalFile", filePath, ct);

    /// <summary>原地解密：文件未加密时服务直接返回成功，不会报错。</summary>
    public Task<FileOpResult> DecodeFileAsync(string filePath, CancellationToken ct = default)
        => PostAsync("/FileOperation/DecodeLocalFile", filePath, ct);

    public async Task<byte[]> ReadDecryptedPdfAsync(string pdfPath, ILogger? log = null, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(pdfPath, ct);
        if (LooksLikePdf(bytes))
            return bytes;

        var local = await DecodeFileAsync(pdfPath, ct);
        log?.LogInformation("本地 PDF 解密 {Path} => success={Success} {Msg}", pdfPath, local.Success, local.Message);
        bytes = await File.ReadAllBytesAsync(pdfPath, ct);
        if (LooksLikePdf(bytes))
            return bytes;

        // 本地路径解不开（站点与解密服务不同机，或路径不在服务可见范围）时，复制到中转目录再试一次
        var sharePath = _opt.UploadFullPath("pi-" + Guid.NewGuid().ToString("N") + ".pdf");
        var dir = Path.GetDirectoryName(sharePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.Copy(pdfPath, sharePath, true);
        try
        {
            var share = await DecodeFileAsync(sharePath, ct);
            log?.LogInformation("中转目录 PDF 解密 {Path} => success={Success} {Msg}", sharePath, share.Success, share.Message);
            bytes = await File.ReadAllBytesAsync(sharePath, ct);
            if (!LooksLikePdf(bytes))
                throw new InvalidOperationException(
                    "PDF 解密后仍无法打开（可能仍被公司加密）。解密返回：" + (share.Message ?? local.Message));
            return bytes;
        }
        finally
        {
            try { File.Delete(sharePath); } catch { /* ignore */ }
        }
    }

    public static bool LooksLikePdf(byte[] bytes)
        => bytes.Length >= 5
           && bytes[0] == (byte)'%'
           && bytes[1] == (byte)'P'
           && bytes[2] == (byte)'D'
           && bytes[3] == (byte)'F';

    /// <summary>
    /// 只把文件写到中转目录（UploadFullPath），不做加解密，返回实际落盘的完整路径。
    /// 用来确认「解密服务那台机器能不能看到这个文件」：路径是站点进程所在机器的路径，
    /// 站点不在 246 时写进去的是本机目录，246 会报「文件不存在」。
    /// </summary>
    public async Task<string> SaveToShareAsync(
        Stream content,
        string originalFileName,
        CancellationToken ct = default)
    {
        if (content is null)
            throw new InvalidOperationException("文件为空");

        var safeName = SanitizeFileName(originalFileName);
        var sharePath = _opt.UploadFullPath("upload-" + Guid.NewGuid().ToString("N") + "-" + safeName);
        var dir = Path.GetDirectoryName(sharePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await using (var fs = new FileStream(sharePath, FileMode.Create, FileAccess.Write, FileShare.None))
            await content.CopyToAsync(fs, ct);

        if (!File.Exists(sharePath) || new FileInfo(sharePath).Length == 0)
            throw new InvalidOperationException("写入中转目录失败或文件为空：" + sharePath);

        return sharePath;
    }

    /// <summary>中转目录根（不含文件名），页面上直接展示，方便对照 246 上的目录。</summary>
    public string ShareFolderPath()
    {
        var root = (_opt.ShareRoot ?? "").Trim();
        var sub = (_opt.UploadFolder ?? "").Trim();
        if (sub.Length == 0) return root;
        return Path.Combine(root, sub);
    }

    /// <summary>
    /// 上传的文件先写到中转目录，再让解密服务按路径原地解密，最后读回字节并清理临时文件。
    /// 解密失败时仍然把文件原样返回，由页面提示「下载的可能是加密文件」。
    /// </summary>
    public async Task<(byte[] Bytes, FileOpResult Result)> DecryptUploadAsync(
        Stream content,
        string originalFileName,
        CancellationToken ct = default)
    {
        if (content is null)
            throw new InvalidOperationException("文件为空");

        var safeName = SanitizeFileName(originalFileName);
        var shareName = "decode-" + Guid.NewGuid().ToString("N") + "-" + safeName;
        var sharePath = _opt.UploadFullPath(shareName);
        var dir = Path.GetDirectoryName(sharePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await using (var fs = new FileStream(sharePath, FileMode.Create, FileAccess.Write, FileShare.None))
            await content.CopyToAsync(fs, ct);

        if (!File.Exists(sharePath) || new FileInfo(sharePath).Length == 0)
            throw new InvalidOperationException("写入中转目录失败或文件为空：" + sharePath);

        try
        {
            var before = await File.ReadAllBytesAsync(sharePath, ct);
            var result = await DecodeFileAsync(sharePath, ct);
            var after = await File.ReadAllBytesAsync(sharePath, ct);

            if (after.Length == 0)
                throw new InvalidOperationException("解密后文件为空。服务返回：" + result.Message);

            if (!result.Success)
                return (after, result);

            // 内容完全没变时补一句提示，仍允许下载（文件可能本来就没加密）
            if (before.Length == after.Length && before.AsSpan().SequenceEqual(after))
                return (after, FileOpResult.Ok(
                    (result.Message ?? "").Trim() + "（文件内容未变化，可能本就未加密）", result.Encrypted));

            return (after, result);
        }
        finally
        {
            try { File.Delete(sharePath); } catch { /* ignore */ }
        }
    }

    private static string SanitizeFileName(string? name)
    {
        var n = Path.GetFileName(name ?? "").Trim();
        if (n.Length == 0)
            n = "file.bin";
        foreach (var c in Path.GetInvalidFileNameChars())
            n = n.Replace(c, '_');
        if (n.Length > 80)
        {
            var ext = Path.GetExtension(n);
            var stem = Path.GetFileNameWithoutExtension(n);
            n = stem[..Math.Min(60, stem.Length)] + ext;
        }
        return n;
    }

    /// <summary>
    /// 新接口只要 fileSrc + Code；老接口的 saltCode 已不再发送（见 FileOperationOptions.Salt）。
    /// </summary>
    private async Task<FileOpResult> PostAsync(string relativePath, string filePath, CancellationToken ct)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(_opt.Code ?? ""), "Code");
            content.Add(new StringContent(filePath), "fileSrc");

            var http = _httpFactory.CreateClient(FileOperationOptions.HttpClientName);
            using var resp = await http.PostAsync(relativePath, content, ct);
            var body = (await resp.Content.ReadAsStringAsync(ct)).Trim();

            if (!resp.IsSuccessStatusCode)
                return FileOpResult.Fail(
                    $"HTTP {(int)resp.StatusCode} {body}".Trim(), transportFailed: true);

            return ParseResult(body);
        }
        catch (Exception ex)
        {
            return FileOpResult.Fail(ex.Message, transportFailed: true);
        }
    }

    /// <summary>
    /// 解析 { success, message, encrypted }；服务异常时可能返回纯文本，按失败处理并把原文带出来。
    /// </summary>
    private static FileOpResult ParseResult(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return FileOpResult.Fail("解密服务返回空内容", transportFailed: true);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return FileOpResult.Fail(body, transportFailed: true);

            var success = TryGet(root, "success", out var s)
                          && s.ValueKind == JsonValueKind.True;

            var message = TryGet(root, "message", out var m) && m.ValueKind == JsonValueKind.String
                ? (m.GetString() ?? "")
                : "";

            bool? encrypted = null;
            if (TryGet(root, "encrypted", out var e))
            {
                if (e.ValueKind == JsonValueKind.True) encrypted = true;
                else if (e.ValueKind == JsonValueKind.False) encrypted = false;
            }

            return success
                ? FileOpResult.Ok(message, encrypted)
                : FileOpResult.Fail(message.Length == 0 ? body : message, encrypted);
        }
        catch (JsonException)
        {
            return FileOpResult.Fail(body, transportFailed: true);
        }
    }

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        foreach (var p in root.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
