namespace ZYQDManager.DataDtos;

/// <summary>IAM 统一认证 OAuth2 配置（appsettings 节 Iam）。</summary>
public sealed class IamOptions
{
    public const string SectionName = "Iam";
    public const string HttpClientName = "Iam";

    public string BaseUrl { get; set; } = "https://iam.jiecang.com";
    public string TokenEndpoint { get; set; } = "";
    public string UserInfoEndpoint { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    /// <summary>可选；配置后换 token 时一并提交 redirect_uri（需与 IAM 应用登记的回调地址一致）。</summary>
    public string RedirectUri { get; set; } = "";

    public bool IgnoreSslCertificateErrors { get; set; } = true;

    /// <summary>调用 JcCommonApi auth/sso-login 的共享密钥，需与 JcCommonApi 的 Sso:SharedSecret 一致。</summary>
    public string SsoSharedSecret { get; set; } = "";

    public string ResolvedTokenEndpoint()
    {
        var url = (TokenEndpoint ?? "").Trim();
        if (url.Length > 0) return url;
        var baseUrl = (BaseUrl ?? "").Trim().TrimEnd('/');
        return baseUrl.Length > 0 ? baseUrl + "/idp/api/v3/oauth2/token" : "";
    }

    public string ResolvedUserInfoEndpoint()
    {
        var url = (UserInfoEndpoint ?? "").Trim();
        if (url.Length > 0) return url;
        var baseUrl = (BaseUrl ?? "").Trim().TrimEnd('/');
        return baseUrl.Length > 0 ? baseUrl + "/idp/api/v3/oauth2/userInfo" : "";
    }
}

/// <summary>JcCommonApi auth/sso-login 请求体。</summary>
public sealed class SsoLoginRequestDto
{
    public string EmpNo { get; set; } = "";
    public string SystemName { get; set; } = CentralApiOptions.AppSystemKey;
    public string Secret { get; set; } = "";

    /// <summary>IAM userInfo 返回的姓名（display_name），用于补全 CentralUsers 中为空的 DisplayName。</summary>
    public string DisplayName { get; set; } = "";
}
