namespace ZYQDManager.Utilities;

/// <summary>
/// 项目管理的「特殊化规则」集中配置。
///
/// 后续再出现按部门 / 按人员定制的可视范围、流转规则，
/// 统一加在这个文件里，不要在 Service 或页面里散落工号，
/// 方便一眼看出系统里哪些地方是特殊化的。
/// </summary>
public static class ProjectSpecialSettings
{
    /// <summary>
    /// 一个研发部门的研发经理组。
    /// </summary>
    /// <param name="Department">部门全称，与 T_ZYQD_Employee.Department（账号中心同步）一致。</param>
    /// <param name="ManagerEmpNos">该部门全体研发经理工号，按顺序排列。</param>
    public sealed record RdManagerTeam(string Department, string[] ManagerEmpNos);

    /// <summary>
    /// 研发部门 → 研发经理组。
    /// 组内经理可以看到「销售提交给本部门工程师」的全部项目（立项单 / 规格书 / 承认书）。
    /// </summary>
    public static readonly IReadOnlyList<RdManagerTeam> RdManagerTeams =
    [
        new("遮阳研发一部", ["105033", "104503"]), // 刘涛、刘钒帆
        new("遮阳研发二部", ["100190", "103403"])  // 章浙康、刘喜阳
    ];

    /// <summary>研发部门清单：销售小组的阅读范围只放这两个部门的项目。</summary>
    public static readonly IReadOnlyList<string> RdDepartments =
        RdManagerTeams.Select(t => t.Department).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>一个销售小组：组内成员共享「提交给研发一部 / 二部」的立项单阅读权。</summary>
    public sealed record SalesTeam(string Name, string[] MemberEmpNos);

    /// <summary>
    /// 销售小组。组内成员可以看到「本组任何人提交给研发一部 / 二部」的全部立项单；
    /// 本组以外的人仍然只看自己提交的。
    /// </summary>
    public static readonly IReadOnlyList<SalesTeam> SalesTeams =
    [
        new("销售一组", ["112403", "117667", "117053", "119087"]), // 吕贞娜、姚银蝶、俞玉芳、蒋婷
        new("销售二组", ["117068", "118793", "116762"])            // 郭灵灵、孙影、俞桉嘉
    ];

    /// <summary>返回该工号负责的研发部门；不是任何部门的研发经理时返回空。</summary>
    public static IReadOnlyList<string> DepartmentsOfManager(string? empNo)
    {
        var me = (empNo ?? "").Trim();
        if (me.Length == 0) return [];

        return RdManagerTeams
            .Where(t => t.ManagerEmpNos.Any(x => Same(x, me)))
            .Select(t => t.Department)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>返回该工号所在销售小组的全部成员（含本人）；不属于任何小组时返回空。</summary>
    public static IReadOnlyList<string> SalesPeersOf(string? empNo)
    {
        var me = (empNo ?? "").Trim();
        if (me.Length == 0) return [];

        var team = SalesTeams.FirstOrDefault(t => t.MemberEmpNos.Any(x => Same(x, me)));
        return team?.MemberEmpNos ?? [];
    }

    /// <summary>返回指定部门的研发经理工号（按配置顺序，第一位可作为主审批人）。</summary>
    public static IReadOnlyList<string> ManagersOfDepartment(string? department)
    {
        var dept = (department ?? "").Trim();
        if (dept.Length == 0) return [];

        var team = RdManagerTeams.FirstOrDefault(t => Same(t.Department, dept));
        return team?.ManagerEmpNos ?? [];
    }

    /// <summary>该工号是否指定部门的研发经理。</summary>
    public static bool IsManagerOfDepartment(string? empNo, string? department)
        => ManagersOfDepartment(department).Any(x => Same(x, empNo));

    // ==================== 报价单可视范围 ====================

    /// <summary>
    /// 报价列表「只能看自己做的」角色：业务员（operator）。
    /// 研发经理、销售经理、管理员、检测员等其它角色看全部。
    ///
    /// 用严格等值判断，角色为空时不收紧 —— 登录信息还没取到就把列表清空，比多看一眼更糟。
    /// </summary>
    public static bool QuotationOwnerOnly(string? role)
        => Same(role, AppRoles.Operator);

    private static bool Same(string? a, string? b)
        => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}
