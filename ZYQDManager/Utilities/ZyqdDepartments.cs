namespace ZYQDManager.Utilities;

/// <summary>
/// 遮阳系统部门选项（自助注册 / 个人信息 / 人员管理 / 立项单选研发工程师共用）。
/// 人员档案里存的是这里的原文，改名字要连带改库里的 department 值。
/// </summary>
public static class ZyqdDepartments
{
    /// <summary>组织架构树里的节点名（部门文本统一存节点名，按树做权限匹配）。</summary>
    public const string Sales = "遮阳驱动销售部";
    public const string RdOne = "遮阳驱动研发一部";
    public const string RdTwo = "遮阳驱动研发二部";
    public const string Engineering = "遮阳驱动工程部";

    /// <summary>研发条线的根部门：研发一部 / 研发二部（其下级科室也属于研发条线）。</summary>
    public static readonly string[] Rd =
    [
        RdOne,
        RdTwo,
    ];

    /// <summary>组织架构表为空时的兜底部门选项。</summary>
    public static readonly string[] All =
    [
        Sales,
        RdOne,
        RdTwo,
        Engineering,
    ];

    /// <summary>
    /// 部门名归一化：去掉空白与「遮阳驱动」/「遮阳」前缀后再比较。
    /// 历史值「遮阳研发一部」与节点名「遮阳驱动研发一部」归一化后都是「研发一部」。
    /// </summary>
    public static string Normalize(string? department)
    {
        var s = (department ?? "").Trim().Replace(" ", "").Replace("　", "");
        if (s.StartsWith("遮阳驱动", StringComparison.Ordinal)) s = s[4..];
        else if (s.StartsWith("遮阳", StringComparison.Ordinal)) s = s[2..];
        return s;
    }

    /// <summary>
    /// 是否研发条线部门：节点名归一化后以「研发一部」「研发二部」开头即算，
    /// 因此「遮阳驱动研发一部」「遮阳研发一部电子科」都归为研发条线。
    /// </summary>
    public static bool IsRd(string? department)
    {
        var key = Normalize(department);
        if (key.Length == 0) return false;
        return key.StartsWith("研发一部", StringComparison.OrdinalIgnoreCase)
               || key.StartsWith("研发二部", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 保存人员部门时原样保存组织树节点名（不再回写成旧写法）。
    /// 仅做首尾空白清理；空值返回空串。
    /// </summary>
    public static string CanonicalForSave(string? department)
        => (department ?? "").Trim();

    /// <summary>自助注册 / 新建人员默认角色：研发部门检测员，销售部及其它业务员。</summary>
    public static string DefaultRole(string? department)
        => IsRd(department) ? AppRoles.Inspector : AppRoles.Operator;

    /// <summary>
    /// 下拉选项：固定项在前；当前值不在列表里时一并带上，
    /// 避免历史数据（比如已撤销的「遮阳研发部」）一打开编辑就被清空。
    /// </summary>
    public static IEnumerable<string> Options(string? current)
        => Options(current, null);

    /// <summary>
    /// 下拉选项：传入组织架构表里的部门名时，以表里的部门为主（按树形顺序），
    /// 固定项仅作兜底；当前值不在列表里时仍一并带上。
    /// </summary>
    public static IEnumerable<string> Options(string? current, IEnumerable<string>? dynamicAll)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var source = dynamicAll is null ? All : dynamicAll.Where(x => !string.IsNullOrWhiteSpace(x));

        foreach (var name in source)
        {
            if (seen.Add(name))
                yield return name;
        }

        // 组织架构为空时退回固定选项
        if (seen.Count == 0)
        {
            foreach (var name in All)
            {
                if (seen.Add(name))
                    yield return name;
            }
        }

        var extra = (current ?? "").Trim();
        if (extra.Length > 0 && seen.Add(extra))
            yield return extra;
    }
}
