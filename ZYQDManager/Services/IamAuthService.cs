using System.Text.Json;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

public sealed class IamAuthResult
{
    public bool Success { get; set; }
    public string EmpNo { get; set; } = "";
    /// <summary>IAM userInfo 返回的 display_name（应用属性映射后），未映射时为空。</summary>
    public string DisplayName { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
}

/// <summary>
/// IAM 统一认证 OAuth2 授权码换票 + 取用户信息。
/// 与旧系统 BLL/OAuth2/OAuth2Service 同一套协议：POST 换 token，GET Bearer 取 userInfo。
/// 实测网关（iam.jiecang.com）对 Authorization: Basic base64(client_id:secret) 可通过客户端校验
/// （有效客户端 + 假 code 返回 21013 参数code非法）；
/// 仅提交表单 client_id / client_secret 时返回 21022（授权凭证为空或非法）。
/// 因此先按旧系统同样的方式用 Basic 提交，只有返回 21003（参数client_id非法）或
/// 21022（授权凭证为空或非法）时才回退表单参数重试一次。
/// </summary>
public class IamAuthService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpFactory;
    private readonly IamOptions _options;
    private readonly ILogger<IamAuthService> _logger;

    public IamAuthService(
        IHttpClientFactory httpFactory,
        IOptions<IamOptions> options,
        ILogger<IamAuthService> logger)
    {
        _httpFactory = httpFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IamAuthResult> AuthenticateAsync(string? code, CancellationToken ct = default)
    {
        var result = new IamAuthResult();
        if (string.IsNullOrWhiteSpace(code))
        {
            result.ErrorMessage = "未找到授权码(code)参数";
            return result;
        }

        var tokenEndpoint = _options.ResolvedTokenEndpoint();
        var userInfoEndpoint = _options.ResolvedUserInfoEndpoint();
        if (tokenEndpoint.Length == 0 || userInfoEndpoint.Length == 0)
        {
            result.ErrorMessage = "未配置 IAM 接口地址（Iam:BaseUrl 或 Iam:TokenEndpoint / UserInfoEndpoint）";
            return result;
        }

        if (string.IsNullOrWhiteSpace(_options.ClientId) || string.IsNullOrWhiteSpace(_options.ClientSecret))
        {
            result.ErrorMessage = "未配置 IAM 应用凭证（Iam:ClientId / Iam:ClientSecret）";
            return result;
        }

        try
        {
            var token = await RequestAccessTokenAsync(tokenEndpoint, code.Trim(), ct);
            if (string.IsNullOrWhiteSpace(token.Error))
            {
                var userInfo = await RequestUserInfoAsync(userInfoEndpoint, token.AccessToken, ct);
                if (string.IsNullOrWhiteSpace(userInfo.Error))
                {
                    result.Success = true;
                    result.EmpNo = userInfo.EmpNo;
                    result.DisplayName = userInfo.DisplayName;
                    return result;
                }
                result.ErrorMessage = userInfo.Error;
                return result;
            }

            result.ErrorMessage = token.Error;
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "IAM 单点登录认证异常");
            result.ErrorMessage = "IAM 单点登录发生错误：" + ex.Root().Message;
            return result;
        }
    }

    private async Task<(string AccessToken, string Error)> RequestAccessTokenAsync(
        string tokenEndpoint, string code, CancellationToken ct)
    {
        var http = _httpFactory.CreateClient(IamOptions.HttpClientName);

        // 先按旧系统一致的方式（Authorization: Basic）提交
        var (token, error, errcode) = await PostTokenAsync(http, tokenEndpoint, code, useBasic: true, ct);
        if (string.IsNullOrEmpty(error))
            return (token, "");

        // 网关只认表单参数时（21003 / 21022）回退重试一次
        if (errcode == "21003" || errcode == "21022"
            || error.Contains("client_id", StringComparison.OrdinalIgnoreCase))
        {
            var (token2, error2, _) = await PostTokenAsync(http, tokenEndpoint, code, useBasic: false, ct);
            return (token2, error2);
        }

        return ("", error);
    }

    private async Task<(string AccessToken, string Error, string Errcode)> PostTokenAsync(
        HttpClient http, string tokenEndpoint, string code, bool useBasic, CancellationToken ct)
    {
        var clientId = _options.ClientId.Trim();
        var clientSecret = _options.ClientSecret.Trim();

        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("code", code)
        };
        if (!useBasic)
        {
            form.Add(new KeyValuePair<string, string>("client_id", clientId));
            form.Add(new KeyValuePair<string, string>("client_secret", clientSecret));
        }

        var redirectUri = (_options.RedirectUri ?? "").Trim();
        if (redirectUri.Length > 0)
            form.Add(new KeyValuePair<string, string>("redirect_uri", redirectUri));

        using var req = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(form)
        };
        if (useBasic)
        {
            var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(clientId + ":" + clientSecret));
            req.Headers.TryAddWithoutValidation("Authorization", "Basic " + basic);
        }

        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return ("", $"换 token 失败：HTTP {(int)resp.StatusCode} {Truncate(body)}", "");

        var accessToken = ReadString(body, "access_token");
        if (!string.IsNullOrWhiteSpace(accessToken))
            return (accessToken, "", "");

        var msg = ReadString(body, "msg", "message", "error_description", "error");
        var errcode = ReadString(body, "errcode", "code");
        return ("", "获取 access_token 失败：" + (string.IsNullOrWhiteSpace(msg) ? Truncate(body) : msg), errcode);
    }

    private async Task<(string EmpNo, string DisplayName, string Error)> RequestUserInfoAsync(
        string userInfoEndpoint, string accessToken, CancellationToken ct)
    {
        var http = _httpFactory.CreateClient(IamOptions.HttpClientName);
        using var req = new HttpRequestMessage(HttpMethod.Get, userInfoEndpoint);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);

        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return ("", "", $"获取用户信息失败：HTTP {(int)resp.StatusCode} {Truncate(body)}");

        // 旧接口字段为 user_name，兼容 userName / username / empNo / account
        var empNo = ReadString(body, "user_name", "userName", "username", "empNo", "account");
        if (string.IsNullOrWhiteSpace(empNo))
        {
            var msg = ReadString(body, "msg", "message", "error");
            return ("", "", "获取用户信息失败：" + (string.IsNullOrWhiteSpace(msg) ? Truncate(body) : msg));
        }

        // 应用属性映射后的姓名（IAM 端把源属性 display_name 映射为应用属性 display_name）
        var displayName = ReadString(body, "display_name", "displayName", "name", "real_name");
        return (empNo.Trim(), displayName.Trim(), "");
    }

    private static string ReadString(string body, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            return FindString(doc.RootElement, names);
        }
        catch (JsonException)
        {
            return "";
        }
    }

    private static string FindString(JsonElement root, params string[] names)
    {
        if (root.ValueKind != JsonValueKind.Object) return "";
        foreach (var name in names)
        {
            foreach (var p in root.EnumerateObject())
            {
                if (!p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (p.Value.ValueKind == JsonValueKind.String) return p.Value.GetString() ?? "";
                if (p.Value.ValueKind == JsonValueKind.Number) return p.Value.ToString();
            }
        }

        // 兼容 { data: { user_name: ... } } 包裹
        foreach (var p in root.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Object)
            {
                var nested = FindString(p.Value, names);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }

        return "";
    }

    private static string Truncate(string text)
    {
        var s = (text ?? "").Trim();
        return s.Length <= 300 ? s : s[..300] + "…";
    }
}
