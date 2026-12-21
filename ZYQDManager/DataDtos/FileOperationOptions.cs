namespace ZYQDManager.DataDtos;

public sealed class FileOperationOptions
{
    public const string SectionName = "FileOperation";
    public const string HttpClientName = "FileOperation";

    public string BaseUrl { get; set; } = "http://192.168.3.246:16751";
    public string Code { get; set; } = "JC0bbda95ce3c44c779a10d1a890c3c8a6";

    /// <summary>
    /// 老接口（EncodeFile / decodeFile）的 saltCode 用；3.246 的本地加解密接口只认 fileSrc + Code，
    /// 保留这一项是为了还能切回老服务，代码里已经不再发送。
    /// </summary>
    public string Salt { get; set; } = "330624";

    /// <summary>
    /// 中转目录根：待加解密的文件先落到这里，再把绝对路径交给解密服务。
    /// 必须是解密服务所在机器（3.246）能访问到的本地路径。
    /// </summary>
    public string ShareRoot { get; set; } = @"D:\JC_CRC32_WEB\File";

    public string UploadFolder { get; set; } = "";

    public string ResolvedBaseUrl()
    {
        var url = (BaseUrl ?? "").Trim().TrimEnd('/');
        return url.Length == 0 ? "http://192.168.3.246:16751" : url;
    }

    public string UploadFullPath(string fileName)
        => string.IsNullOrWhiteSpace(UploadFolder)
            ? Path.Combine((ShareRoot ?? "").Trim(), fileName)
            : Path.Combine((ShareRoot ?? "").Trim(), UploadFolder.Trim(), fileName);
}

/// <summary>
/// 解密服务（3.246 本地文件加解密接口）的一次调用结果。
/// 服务统一返回 { success, message, encrypted }，网络异常 / 解析失败时 Success = false 且 TransportFailed = true。
/// </summary>
public sealed class FileOpResult
{
    public bool Success { get; init; }

    public string Message { get; init; } = "";

    /// <summary>操作后文件是否处于加密状态；服务在部分错误场景不返回，此时为 null。</summary>
    public bool? Encrypted { get; init; }

    /// <summary>请求根本没拿到可解析的响应（服务没起、超时、返回非 JSON 等）。</summary>
    public bool TransportFailed { get; init; }

    public static FileOpResult Ok(string message, bool? encrypted = null)
        => new() { Success = true, Message = message, Encrypted = encrypted };

    public static FileOpResult Fail(string message, bool? encrypted = null, bool transportFailed = false)
        => new() { Success = false, Message = message, Encrypted = encrypted, TransportFailed = transportFailed };
}
