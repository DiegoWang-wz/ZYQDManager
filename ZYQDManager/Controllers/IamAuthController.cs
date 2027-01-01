using Microsoft.AspNetCore.Mvc;
using ZYQDManager.Services;

namespace ZYQDManager.Controllers;

/// <summary>
/// IAM 统一认证 OAuth2 回调入口。
/// 对应 IAM 应用登记的回调地址：/api/IamAuth/Callback_ZYQDPortal
/// 流程：code → IAM 换 token → 取用户工号 → JcCommonApi 换本系统登录态 → 写一次性票据 → 跳转 /sso-login。
/// </summary>
[ApiController]
[Route("api/[controller]/[action]")]
public class IamAuthController : ControllerBase
{
    private readonly IamAuthService _iamAuth;
    private readonly SsoLoginService _ssoLogin;
    private readonly IamSsoTicketStore _tickets;
    private readonly ILogger<IamAuthController> _logger;

    public IamAuthController(
        IamAuthService iamAuth,
        SsoLoginService ssoLogin,
        IamSsoTicketStore tickets,
        ILogger<IamAuthController> logger)
    {
        _iamAuth = iamAuth;
        _ssoLogin = ssoLogin;
        _tickets = tickets;
        _logger = logger;
    }

    /// <summary>
    /// GET /api/IamAuth/Callback_ZYQDPortal?code=xxx&amp;state=xyz&amp;locale=zh
    /// 兼容旧路径 /Wecom_IAM_Auth2CallbackC/Callback_ZYQDPortal（IAM 门户沿用旧回调地址时无需改配置）。
    /// 成功：302 跳转 /sso-login?ticket=xxx；失败：返回可读的文本提示。
    /// </summary>
    [HttpGet]
    [HttpGet("/Wecom_IAM_Auth2CallbackC/Callback_ZYQDPortal")]
    public async Task<IActionResult> Callback_ZYQDPortal(
        string? code, string? state, string? locale, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Content("错误：未找到授权码(code)参数", "text/plain; charset=utf-8");

        var iam = await _iamAuth.AuthenticateAsync(code, ct);
        if (!iam.Success)
        {
            _logger.LogWarning("IAM 单点登录认证失败：{Error}", iam.ErrorMessage);
            return Content("IAM 单点登录失败：" + iam.ErrorMessage, "text/plain; charset=utf-8");
        }

        var login = await _ssoLogin.LoginByEmpNoAsync(iam.EmpNo, ct, iam.DisplayName);
        if ((!login.Success || login.Auth is null) && login.NotFound)
        {
            // CentralUsers 无此工号：不直接报错，跳注册页并把工号、姓名带过去预填
            _logger.LogInformation("IAM 单点登录：CentralUsers 无工号 {EmpNo}，跳转注册页", iam.EmpNo);
            var url = "/login?panel=register&empNo=" + Uri.EscapeDataString(iam.EmpNo)
                      + (string.IsNullOrWhiteSpace(iam.DisplayName)
                          ? ""
                          : "&name=" + Uri.EscapeDataString(iam.DisplayName));
            return Redirect(url);
        }

        if (!login.Success || login.Auth is null)
        {
            _logger.LogWarning("IAM 单点登录换取本系统登录态失败，empNo={EmpNo}，error={Error}",
                iam.EmpNo, login.ErrorMessage);
            return Content("IAM 单点登录失败：" + login.ErrorMessage, "text/plain; charset=utf-8");
        }

        var ticket = _tickets.Create(login.Auth);
        return Redirect("/sso-login?ticket=" + Uri.EscapeDataString(ticket));
    }
}
