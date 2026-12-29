namespace ZYQDManager.DataDtos;

/// <summary>
/// 立项单列表行（对应 T_ZYQD_Motor_LX 的列表投影）。
/// 只带列表需要的列，避免把 120 多个业务字段整行拉回。
/// </summary>
public sealed class MotorLxListDto
{
    /// <summary>
    /// 立项单自增 Id。列表数据现在按「项目」分页，这个字段只在服务端
    /// 用来挑出当前版本的立项单，不参与界面展示。
    /// </summary>
    public int Id { get; set; }

    public string ProjectGuid { get; set; } = "";
    public string DocGuid { get; set; } = "";

    /// <summary>产品类型（Motor / Remote），「全部」列表据此决定三单路由前缀与流程口径。</summary>
    public string ProductType { get; set; } = "";

    /// <summary>当前版本的规格书 / 承认书标识，列表直接跳转用；没有则为空。</summary>
    public string GgDocGuid { get; set; } = "";
    public string CrDocGuid { get; set; } = "";

    /// <summary>
    /// 当前版本规格书 / 承认书的状态，只在「节点 4」判断该打开规格书还是承认书时使用，
    /// 不参与流程推进（流程只看 <see cref="Node"/>）。
    /// </summary>
    public string? GgStatus { get; set; }
    public string? CrStatus { get; set; }

    public string VersionNo { get; set; } = "";

    public string? Customer { get; set; }
    public string? DemandPerson { get; set; }
    public string? CustomerPartCode { get; set; }

    /// <summary>项目编号（项目主表 ProjectNo），销售经理填写。</summary>
    public string? ProjectNo { get; set; }

    public string? MotorModelSpec { get; set; }
    public string? Description { get; set; }

    /// <summary>项目负责人（取自项目主表，离职移交时改的就是这个字段）。</summary>
    public string? OwnerEmpNo { get; set; }
    public string? OwnerName { get; set; }

    /// <summary>项目当前指派的研发工程师（取自项目主表），用于判定「规格书填写」是不是轮到自己。</summary>
    public string? EngineerEmpNo { get; set; }
    public string? EngineerName { get; set; }

    /// <summary>当前节点待办人工号（指定人节点才有，角色节点为空）。</summary>
    public string? PendingEmpNo { get; set; }

    /// <summary>当前节点待办角色码（研发经理等），与 <see cref="PendingEmpNo"/> 二选一。</summary>
    public string? PendingRole { get; set; }

    /// <summary>
    /// 「当前处理人」列的显示文案：指定人节点用姓名（查不到人时退回工号），
    /// 角色节点用角色名，归档没人则显示「—」。由 <see cref="Utilities.MotorNode.PendingName"/> 统一算好。
    /// </summary>
    public string? PendingName { get; set; }

    /// <summary>
    /// 当前节点是否落在登录人手上（我的待办）：为 true 时列表整行标淡红。
    /// 判定规则见 <see cref="Utilities.MotorNode.IsMine"/>。
    /// </summary>
    public bool IsMyTodo { get; set; }

    /// <summary>
    /// 这一版最后一次流转是不是「退回」：为 true 时当前处理人标成「被退回，重新编写中」，
    /// 让人一眼看出这条是被打回来的，而不是新开工的。
    /// </summary>
    public bool Rejected { get; set; }

    /// <summary>
    /// 流程节点 1..7，8 = 已归档，见 <see cref="Utilities.MotorNode"/>。
    /// 入口跳转、阶段列、待办都从这里取，不再由三张单据的状态反推。
    /// </summary>
    public int Node { get; set; }

    /// <summary>节点中文（待谁做什么），列表阶段列悬停提示用。</summary>
    public string? NodeText { get; set; }

    public string? Status { get; set; }
    public bool IsDraft { get; set; }

    /// <summary>
    /// 当前所处阶段，取值见 <see cref="Utilities.MotorFlow"/> 的 Stage 常量：
    /// 0 立项单 / 1 规格书 / 2 承认书 / 3 归档。
    /// </summary>
    public int Stage { get; set; }

    /// <summary>当前节点中文，例如「待研发经理审批」。</summary>
    public string? StageText { get; set; }

    /// <summary>立项单步骤是否完成（已提交给研发工程师）。</summary>
    public bool StepLxDone { get; set; }

    /// <summary>规格书步骤是否完成（研发经理通过且签字版已回传）。</summary>
    public bool StepGgDone { get; set; }

    /// <summary>承认书步骤是否完成（两级审批通过且签字版已回传）。</summary>
    public bool StepCrDone { get; set; }

    /// <summary>当前版本是否已归档。</summary>
    public bool StepArchived { get; set; }

    /// <summary>该阶段最近一次单据变更时间，用于阶段列的悬停提示。</summary>
    public DateTime? StageTime { get; set; }

    /// <summary>
    /// 进入当前节点的时间（停留时长起点），用于「提醒邮件」里说明卡了多久。
    /// 取版本表 NodeEnterTime；老数据为空时由流程日志或阶段时间兜底。
    /// </summary>
    public DateTime? NodeEnterTime { get; set; }

    public string? UpdatePersonCode { get; set; }
    public string? UpdatePersonName { get; set; }
    public DateTime? UpdateTime { get; set; }
    public string? CreatePersonCode { get; set; }
    public string? CreatePersonName { get; set; }
    public DateTime? CreateTime { get; set; }
}

/// <summary>立项单列表查询条件。</summary>
public sealed class MotorLxQueryDto
{
    /// <summary>过滤字段：Customer / DemandPerson / CustomerPartCode / ProjectNo / MotorModelSpec / Description / OwnerEmpNo。</summary>
    public string FilterColumn { get; set; } = MotorLxFilterColumns.Customer;

    public string? Keyword { get; set; }

    /// <summary>
    /// 多条件筛选（每个条件内部是「字段包含关键字」，条件之间 AND）。
    /// 有值时优先使用；为空时回退到 <see cref="FilterColumn"/> + <see cref="Keyword"/> 的单条件口径。
    /// </summary>
    public List<ListFilterCondition>? Filters { get; set; }
}

/// <summary>列表多条件筛选的一行：字段 + 关键字（日期类字段用 DateStart/DateEnd）。</summary>
public sealed class ListFilterCondition
{
    public string Column { get; set; } = "";

    public string Keyword { get; set; } = "";

    /// <summary>日期类条件的起止（含当天）；文本类条件忽略这两项。</summary>
    public DateTime? DateStart { get; set; }

    public DateTime? DateEnd { get; set; }
}

/// <summary>列表「条件」下拉的可用字段，与 <see cref="MotorLxQueryDto.FilterColumn"/> 一一对应。</summary>
public static class MotorLxFilterColumns
{
    public const string Customer = "Customer";
    public const string DemandPerson = "DemandPerson";
    public const string CustomerPartCode = "CustomerPartCode";
    public const string ProjectNo = "ProjectNo";
    public const string MotorModelSpec = "MotorModelSpec";
    public const string Description = "Description";
    public const string OwnerEmpNo = "OwnerEmpNo";

    public static readonly IReadOnlyList<(string Value, string Label)> All =
    [
        (Customer, "客户"),
        (DemandPerson, "需求人"),
        (CustomerPartCode, "客户产品编号"),
        (ProjectNo, "项目编号"),
        (MotorModelSpec, "产品型号"),
        (Description, "品名"),
        (OwnerEmpNo, "负责人工号")
    ];

    public static bool IsValid(string? value)
        => All.Any(x => string.Equals(x.Value, value, StringComparison.Ordinal));
}
