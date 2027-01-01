using System.Text.Json;

namespace ZYQDManager.DataDtos;

public sealed class CentralApiOptions
{
    public const string SectionName = "CentralApi";
    public const string AppSystemKey = "ZYQDManager";
    public const string HttpClientName = "CentralApi";

    /// <summary>开票汇总页路由（与 JcCommonApi Controls 键一致）</summary>
    public const string InvoiceKpRoute = "/invoice-kp";

    /// <summary>项目管理路由</summary>
    public const string ProjectRoute = "/project";

    /// <summary>检测报告管理路由</summary>
    public const string SirRoute = "/sir";

    public string BaseUrl { get; set; } = "";
    public bool IgnoreSslCertificateErrors { get; set; } = true;
    public string ApiResourceRoot { get; set; } = "api/zh";

    /// <summary>
    /// 调试用通用密码：配置非空时，登录页输入工号 + 该密码可直接登录（跳过 JcCommonApi 密码校验，
    /// 改走 sso-login 取登录态与权限），不用于正式环境；留空即关闭。
    /// </summary>
    public string DebugMasterPassword { get; set; } = "";

    public string Relative(string pathAfterRoot)
    {
        var root = (ApiResourceRoot ?? "api/zh").Trim('/').Trim();
        var sub = (pathAfterRoot ?? "").TrimStart('/').Trim();
        return string.IsNullOrEmpty(sub) ? root : $"{root}/{sub}";
    }

    public static string NormalizeControlKey(string? route)
    {
        var s = (route ?? "").Trim();
        if (s.Length == 0) return "";
        return s.Trim('/').ToLowerInvariant();
    }
}

public sealed class JcCommonApiEnvelope<T>
{
    public int Code { get; set; }
    public string Message { get; set; } = "";
    public T? Data { get; set; }
}

public sealed class LoginRequestDto
{
    public string EmpNo { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class LoginResponseDataDto
{
    public string Token { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public string EmpNo { get; set; } = "";
}

public sealed class StoredCentralAuth
{
    public string Token { get; set; } = "";
    public string EmpNo { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public string Role { get; set; } = "";

    /// <summary>页面路由 → 权限（键已规范化为小写去斜杠，如 invoice-kp）</summary>
    public Dictionary<string, ControlPermissionApiDto> Controls { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ControlPermissionApiDto
{
    public bool Visible { get; set; }
    public bool Disabled { get; set; }
}

public sealed class CentralAdminSelfApiDto
{
    public bool CanManageUsers { get; set; }
    public bool IsSuperAdmin { get; set; }
    public string[] ManagedSystems { get; set; } = [];
}

public sealed class SystemPermissionsForSystemApiDto
{
    public string EmpNo { get; set; } = "";
    public string SystemName { get; set; } = "";
    public JsonElement Permissions { get; set; }
}

public sealed class UserSummaryApiDto
{
    public string EmpNo { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class UserDetailApiDto
{
    public string EmpNo { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public Dictionary<string, SystemPermissionEntryApiDto> SystemPermissions { get; set; } = new();
    public Dictionary<string, JsonElement> UserInformation { get; set; } = new();
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class SystemPermissionEntryApiDto
{
    public string Role { get; set; } = "";
    /// <summary>本系统是否启用；缺省 true（旧数据无字段视为已启用）。</summary>
    public bool Enabled { get; set; } = true;
    public Dictionary<string, ControlPermissionApiDto>? Controls { get; set; }
}

public sealed class SetSystemEnabledRequestDto
{
    public bool Enabled { get; set; }
}

/// <summary>本人自助切换身份（业务员 / 检测员 / 研发工程师）。</summary>
public sealed class SelfRoleRequestDto
{
    public string Role { get; set; } = "";
    public Dictionary<string, ControlPermissionApiDto>? Controls { get; set; }
}

public sealed class CreateCentralUserRequestDto
{
    public string EmpNo { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Password { get; set; } = "";
    public Dictionary<string, SystemPermissionEntryApiDto> SystemPermissions { get; set; } = new();
    public bool IsActive { get; set; }
}

public sealed class UpdateCentralUserRequestDto
{
    public string? Password { get; set; }
    public string? DisplayName { get; set; }
    public bool? IsActive { get; set; }
}

public sealed class UserProfileDto
{
    public long Id { get; set; }
    public string EmpNo { get; set; } = "";
    public string? Department { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
}

public sealed class ZyqdUserInformationDto
{
    public string? Department { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }

    /// <summary>英文名（个人信息页左侧展示等）</summary>
    public string? EnglishName { get; set; }

    /// <summary>可查看全部客户（合同基础数据 / 项目等按客户过滤的数据）；管理员始终为 true。</summary>
    public bool ViewAllCustomers { get; set; }

    /// <summary>可查看全部 PI/CI。null 表示旧数据，回退到 <see cref="ViewAllCustomers"/>。</summary>
    public bool? ViewAllPiCi { get; set; }

    /// <summary>可查看全部装箱单。null 表示旧数据，回退到 <see cref="ViewAllCustomers"/>。</summary>
    public bool? ViewAllPacking { get; set; }

    /// <summary>
    /// 可查看项目管理下的全部项目。null 表示旧数据，按 false 处理（保持原有按角色/负责人的可见范围）。
    /// 管理员 / 销售经理始终可见全部，不依赖此开关。
    /// </summary>
    public bool? ViewAllProjects { get; set; }

    /// <summary>中文报价签名名称（替代旧表 T_ZYQD_Quotation_signature.signature）</summary>
    public string? Signature { get; set; }

    /// <summary>中文报价签名图片路径（一般为 /Img/...）</summary>
    public string? SignatureUrl { get; set; }

    /// <summary>英文报价签名名称</summary>
    public string? SignatureEn { get; set; }

    /// <summary>英文报价签名图片路径</summary>
    public string? SignatureUrlEn { get; set; }
}

public sealed class JoinSystemRequestDto
{
    public string EmpNo { get; set; } = "";
    public string Password { get; set; } = "";
    public string SystemName { get; set; } = CentralApiOptions.AppSystemKey;
    public string DisplayName { get; set; } = "";
    public ZyqdUserInformationDto? UserInformation { get; set; }
    /// <summary>自助注册角色：仅 operator / inspector，不可为 admin。</summary>
    public string Role { get; set; } = "operator";
    public Dictionary<string, ControlPermissionApiDto>? Controls { get; set; }
}

public sealed class JoinSystemResponseDataDto
{
    public string EmpNo { get; set; } = "";
    public bool Created { get; set; }
    public bool PermissionAdded { get; set; }
    public string Role { get; set; } = "";
    public bool IsActive { get; set; }
}

public sealed class VerifyUserEmailRequestDto
{
    public string EmpNo { get; set; } = "";
    public string SystemName { get; set; } = CentralApiOptions.AppSystemKey;
    public string Email { get; set; } = "";
}

public sealed class ResetPasswordRequestDto
{
    public string EmpNo { get; set; } = "";
    public string SystemName { get; set; } = CentralApiOptions.AppSystemKey;
    public string Email { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public sealed class ChangePasswordRequestDto
{
    public string OldPassword { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public sealed class UserInformationForSystemApiDto
{
    public string EmpNo { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string SystemName { get; set; } = "";
    public JsonElement Information { get; set; }
}

public sealed class SaveUserInformationRequestDto
{
    public ZyqdUserInformationDto Information { get; set; } = new();
    public string? DisplayName { get; set; }
}

public sealed class CustomerOptionDto
{
    public string Code { get; set; } = "";
    public string? Name { get; set; }
    public string Label =>
        string.IsNullOrWhiteSpace(Name) || string.Equals(Name, Code, StringComparison.OrdinalIgnoreCase)
            ? Code
            : $"{Code} {Name}";
}

public sealed class ManagedUserRowDto
{
    public string EmpNo { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsActive { get; set; }
    public string Role { get; set; } = "";
    public bool ViewAllCustomers { get; set; }
    public bool ViewAllPiCi { get; set; }
    public bool ViewAllPacking { get; set; }
    public bool ViewAllProjects { get; set; }
    public bool CanViewInvoiceKp { get; set; }
    public string? Department { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? EnglishName { get; set; }
    public string? Signature { get; set; }
    public string? SignatureUrl { get; set; }
    public string? SignatureEn { get; set; }
    public string? SignatureUrlEn { get; set; }
    public List<CustomerOptionDto> Customers { get; set; } = new();
    public string DataScopeText
    {
        get
        {
            var parts = new List<string>();
            if (ViewAllCustomers) parts.Add("全部客户");
            if (ViewAllPiCi) parts.Add("全部PI/CI");
            if (ViewAllPacking) parts.Add("全部装箱");
            if (ViewAllProjects) parts.Add("全部项目");
            return parts.Count == 0 ? "已分配/本人" : string.Join("、", parts);
        }
    }
    public string CustomersText =>
        ViewAllCustomers
            ? "全部"
            : Customers.Count == 0
                ? "未分配"
                : string.Join("、", Customers.Select(x => x.Code));
}

/// <summary>报价签名下拉项（人员档案中/英签名汇总，替代旧 T_ZYQD_Quotation_signature）</summary>
public sealed class QuotationSignatureOptionDto
{
    public string EmpNo { get; set; } = "";
    /// <summary>cn / en</summary>
    public string Kind { get; set; } = "cn";
    public string Signature { get; set; } = "";
    public string SignatureUrl { get; set; } = "";
    public string Key => $"{EmpNo}|{Kind}";
    public string Label => Kind == "en"
        ? $"{Signature}（英文）"
        : $"{Signature}（中文）";
}

public sealed class SaveManagedUserDto
{
    public string EmpNo { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Password { get; set; }
    public string Role { get; set; } = "operator";
    public bool IsActive { get; set; }
    public bool ViewAllCustomers { get; set; }
    public bool ViewAllPiCi { get; set; }
    public bool ViewAllPacking { get; set; }
    public bool ViewAllProjects { get; set; }
    public bool CanViewInvoiceKp { get; set; }
    public string? Department { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? EnglishName { get; set; }
    public string? Signature { get; set; }
    public string? SignatureUrl { get; set; }
    public string? SignatureEn { get; set; }
    public string? SignatureUrlEn { get; set; }
    public List<CustomerOptionDto> Customers { get; set; } = new();
    public bool IsCreate { get; set; }
}
