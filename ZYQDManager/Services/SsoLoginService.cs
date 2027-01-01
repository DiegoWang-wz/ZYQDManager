using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

public sealed class SsoLoginResult
{
    public bool Success { get; set; }
    public StoredCentralAuth? Auth { get; set; }
    public string ErrorMessage { get; set; } = "";

    /// <summary>账号管理系统中不存在该工号（JcCommonApi 返回 code=404），调用方引导去注册。</summary>
    public bool NotFound { get; set; }
}

/// <summary>
/// IAM 单点登录落地：拿到 IAM 返回的工号后，向 JcCommonApi 的 auth/sso-login 换取本系统登录态。
/// 账号是否存在、是否启用、角色与页面权限全部以 JcCommonApi 的 CentralUsers 为准（新系统的人员表）。
/// </summary>
public class SsoLoginService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpFactory;
    private readonly CentralApiOptions _api;
    private readonly IamOptions _iam;
    private readonly ILogger<SsoLoginService> _logger;

    public SsoLoginService(
        IHttpClientFactory httpFactory,
        IOptions<CentralApiOptions> options,
        IOptions<IamOptions> iamOptions,
        ILogger<SsoLoginService> logger)
    {
        _httpFactory = httpFactory;
        _api = options.Value;
        _iam = iamOptions.Value;
        _logger = logger;
    }

    public async Task<SsoLoginResult> LoginByEmpNoAsync(string? empNo, CancellationToken ct = default,
        string? displayName = null)
    {
        var result = new SsoLoginResult();
        var code = (empNo ?? "").Trim();
        if (code.Length == 0)
        {
            result.ErrorMessage = "IAM 未返回有效工号";
            return result;
        }

        if (string.IsNullOrWhiteSpace(_api.BaseUrl))
        {
            result.ErrorMessage = "未配置账号管理系统地址（CentralApi:BaseUrl）";
            return result;
        }

        var secret = (_iam.SsoSharedSecret ?? "").Trim();
        if (secret.Length == 0)
        {
            result.ErrorMessage = "未配置单点登录共享密钥（Iam:SsoSharedSecret）";
            return result;
        }

        try
        {
            var http = _httpFactory.CreateClient(CentralApiOptions.HttpClientName);
            using var resp = await http.PostAsJsonAsync(_api.Relative("auth/sso-login"), new SsoLoginRequestDto
            {
                EmpNo = code,
                SystemName = CentralApiOptions.AppSystemKey,
                Secret = secret,
                DisplayName = (displayName ?? "").Trim()
            }, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body) || body.TrimStart().StartsWith('<'))
            {
                if ((int)resp.StatusCode == 404)
                    result.ErrorMessage = "单点登录接口尚未发布到 JcCommonApi，请先更新并重启该服务";
                else
                    result.ErrorMessage = $"单点登录失败（HTTP {(int)resp.StatusCode}）";
                return result;
            }

            JcCommonApiEnvelope<SsoLoginResponseDataDto>? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<JcCommonApiEnvelope<SsoLoginResponseDataDto>>(body, JsonOptions);
            }
            catch (JsonException)
            {
                result.ErrorMessage = "无法解析单点登录响应";
                return result;
            }

            if (parsed is null)
            {
                result.ErrorMessage = "无法解析单点登录响应";
                return result;
            }

            if (parsed.Code != 200 || parsed.Data is null || string.IsNullOrWhiteSpace(parsed.Data.Token))
            {
                result.ErrorMessage = string.IsNullOrWhiteSpace(parsed.Message) ? "单点登录失败" : parsed.Message;
                // CentralUsers 里没有这个工号：不当作失败，交给回调跳注册页
                result.NotFound = parsed.Code == 404;
                return result;
            }

            var data = parsed.Data;
            var storedEmpNo = string.IsNullOrWhiteSpace(data.EmpNo) ? code : data.EmpNo.Trim();

            // 权限由 JcCommonApi 直接随响应下发；仍走同一解析规则保持与密码登录一致
            var (role, controls) = CentralPermissionParser.Parse(data.Permissions);
            if (string.IsNullOrWhiteSpace(role))
            {
                result.ErrorMessage = "该账号无权登录遮阳系统（未开通或已禁用本系统权限，请联系管理员）";
                return result;
            }

            result.Success = true;
            result.Auth = new StoredCentralAuth
            {
                Token = data.Token,
                EmpNo = storedEmpNo,
                ExpiresAtUtc = data.ExpiresAtUtc,
                Role = role,
                Controls = controls
            };
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "调用 JcCommonApi 单点登录失败，empNo={EmpNo}", code);
            result.ErrorMessage = "单点登录请求失败：" + ex.Root().Message;
            return result;
        }
    }
}

public sealed class SsoLoginResponseDataDto
{
    public string Token { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public string EmpNo { get; set; } = "";
    public JsonElement Permissions { get; set; }
}
