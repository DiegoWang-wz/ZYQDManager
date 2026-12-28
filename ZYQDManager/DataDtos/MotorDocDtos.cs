using System.Text.Encodings.Web;
using System.Text.Json;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.DataDtos;

/// <summary>
/// 规格书 / 承认书参数表的字段代码。
/// 页面读写统一走常量，避免拼写不一致导致“保存后读不出来”。
/// </summary>
public static class MotorDocKeys
{
    public const string ProductName = "productName";
    public const string PartCode = "partCode";
    public const string Customer = "customer";
    public const string Company = "company";

    public const string InputVoltage = "inputVoltage";
    public const string RatedTorque = "ratedTorque";
    public const string Speed = "speed";
    public const string RatedPower = "ratedPower";
    public const string Noise = "noise";

    public const string RadioFrequency = "radioFrequency";
    public const string RadioMode = "radioMode";
    public const string Protocol = "protocol";
    public const string RfDistance = "rfDistance";
    public const string SmartModule = "smartModule";
    public const string Function = "function";

    public const string PowerSupply = "powerSupply";
    public const string PowerSupplyOther = "powerSupplyOther";
    public const string InternalBattery = "internalBattery";
    public const string BatteryType = "batteryType";
    public const string BatteryCapacity = "batteryCapacity";
    public const string BatteryEndurance = "batteryEndurance";
    public const string RechargePort = "rechargePort";
    public const string FastCharge = "fastCharge";

    public const string MotorHead = "motorHead";
    public const string Shaft = "shaft";
    public const string MotorLength = "motorLength";
    public const string MotorWeight = "motorWeight";
    public const string SurfacePrint = "surfacePrint";

    public const string Cord = "cord";
    public const string CordCertified = "cordCertified";
    public const string CordColor = "cordColor";
    public const string CordType = "cordType";
    public const string CordPlug = "cordPlug";
    public const string CordLength = "cordLength";

    public const string ProtectionTime = "protectionTime";
    public const string WorkingTemp = "workingTemp";
    public const string Applications = "applications";
    public const string UsageEnv = "usageEnv";
    public const string IpDegree = "ipDegree";
    public const string Certification = "certification";
    public const string SpecialFunction = "specialFunction";
    public const string OtherRequirement = "otherRequirement";
    public const string CustomizableFunctions = "customizableFunctions";
    public const string Warranty = "warranty";

    public const string Esd = "esd";
    public const string InterfaceDim = "interfaceDim";
    public const string CustomerParts = "customerParts";
    public const string CustomerLoad = "customerLoad";

    /// <summary>第四部分两张图的 URL，图片文件由 MotorImageService 落盘。</summary>
    public const string OverallDrawing = "overallDrawing";
    public const string ControlDiagram = "controlDiagram";
}

/// <summary>
/// 规格书 / 承认书的扩展内容。
/// 参数表、工况等按字段代码存 Fields（字典），配件/包装/操作说明等结构性内容用列表承载。
/// 整体序列化后写入规格书 / 承认书的 ExtraJson 列，由 MotorDocService 负责读写。
/// </summary>
public class MotorDocExtra
{
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>变更履历表 ECN List</summary>
    public List<MotorChangeLogRow> ChangeLog { get; set; } = new();

    /// <summary>三、选配配件</summary>
    public List<MotorPartRow> Accessories { get; set; } = new();

    /// <summary>五、产品附件</summary>
    public List<MotorPartRow> Attachments { get; set; } = new();

    /// <summary>六、包装</summary>
    public List<MotorPackageRow> Packages { get; set; } = new();

    /// <summary>七、产品操作说明（小节代码 → 内容）</summary>
    public Dictionary<string, string> Operations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>样品检验结果（仅承认书）</summary>
    public List<MotorSampleCheckRow> SampleChecks { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static MotorDocExtra FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return CreateDefault();
        try
        {
            var obj = JsonSerializer.Deserialize<MotorDocExtra>(json, JsonOptions);
            return obj is null ? CreateDefault() : Normalize(obj);
        }
        catch
        {
            return CreateDefault();
        }
    }

    /// <summary>补齐固定行，避免老数据缺行导致页面塌陷。</summary>
    public static MotorDocExtra Normalize(MotorDocExtra e)
    {
        e.Fields ??= new(StringComparer.OrdinalIgnoreCase);
        e.Operations ??= new(StringComparer.OrdinalIgnoreCase);
        e.ChangeLog ??= new();
        e.Accessories ??= new();
        e.Attachments ??= new();
        e.Packages ??= new();
        e.SampleChecks ??= new();

        foreach (var name in DefaultAccessories)
            if (!e.Accessories.Any(x => string.Equals(x.Name, name, StringComparison.Ordinal)))
                e.Accessories.Add(new MotorPartRow { Name = name });
        foreach (var name in DefaultAttachments)
            if (!e.Attachments.Any(x => string.Equals(x.Name, name, StringComparison.Ordinal)))
                e.Attachments.Add(new MotorPartRow { Name = name });
        foreach (var name in DefaultPackages)
            if (!e.Packages.Any(x => string.Equals(x.Name, name, StringComparison.Ordinal)))
                e.Packages.Add(new MotorPackageRow { Name = name });
        foreach (var (code, name) in DefaultSampleChecks)
            if (!e.SampleChecks.Any(x => string.Equals(x.Code, code, StringComparison.Ordinal)))
                e.SampleChecks.Add(new MotorSampleCheckRow { Code = code, Name = name });

        return e;
    }

    public static MotorDocExtra CreateDefault() => Normalize(new MotorDocExtra());

    public static readonly string[] DefaultAccessories = ["遥控器 Remote", "皇冠 Crown", "转轮 Drive Adaptor", "电池棒 Battery Wand"];

    public static readonly string[] DefaultAttachments = ["标签Label", "说明书 Manual", "其它 Other"];

    public static readonly string[] DefaultPackages = ["内包装 Inner Package", "外箱 Master Carton", "唛头 Shipping Mark", "托盘 Pallet", "托唛 Pallet Shipping Mark"];

    public static readonly (string Code, string Name)[] DefaultSampleChecks =
    [
        ("appearance", "外观 Appearance"),
        ("dimension", "尺寸 Dimension"),
        ("performance", "功性能 Performance capabilities"),
        ("reliability", "可靠性 Reliability"),
        ("other", "其它 Others"),
        ("spec", "附产品规格书 Attach the product specification sheet")
    ];
}

public class MotorChangeLogRow
{
    public string? Date { get; set; }
    public string? Rev { get; set; }
    public string? By { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
}

public class MotorPartRow
{
    public string? No { get; set; }
    public string? Name { get; set; }
    public string? Type { get; set; }
    public string? Photo { get; set; }
    public string? Remark { get; set; }
}

public class MotorPackageRow
{
    public string? Name { get; set; }
    public string? Drawing { get; set; }
    public string? Size { get; set; }
    public string? Material { get; set; }
    public string? Qty { get; set; }
}

public class MotorSampleCheckRow
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    /// <summary>PASS / FAIL / 空</summary>
    public string? Result { get; set; }
    public string? Remark { get; set; }
}

/// <summary>规格书 / 承认书返回包装</summary>
public class MotorDocPayload
{
    public required string DocGuid { get; init; }
    public required string ProjectGuid { get; init; }
    public string? VersionNo { get; init; }
    public string? Status { get; init; }
    public MotorDocExtra Extra { get; init; } = MotorDocExtra.CreateDefault();
}

/// <summary>
/// 规格书 / 承认书保存结果（原随内存版仓库定义，接库后独立在此）。
/// Created=true 表示这次是新建并生成了 DocGuid。
/// </summary>
public class MotorSheetSaveResult
{
    public string ProjectGuid { get; set; } = "";
    public string DocGuid { get; set; } = "";
    public string VersionNo { get; set; } = "";
    public bool Created { get; set; }
}

/// <summary>
/// 同一项目、同一版本下三份单据的定位信息。
/// 左侧时间线用它决定「能不能点」以及跳到哪个 DocGuid。
/// </summary>
public class MotorVersionDocs
{
    public string? LxDocGuid { get; set; }
    public string? LxStatus { get; set; }

    public string? GgDocGuid { get; set; }
    public string? GgStatus { get; set; }

    public string? CrDocGuid { get; set; }
    public string? CrStatus { get; set; }

    /// <summary>版本当前流程节点 1..7，8 = 已归档，0 = 未回填，见 <see cref="Utilities.MotorNode"/>。</summary>
    public int CurrentNode { get; set; }

    /// <summary>版本自身状态：InProgress / ReadyToArchive / Archived，归档按钮靠它判断是否已归档。</summary>
    public string? VersionStatus { get; set; }

    /// <summary>项目业务员（立项人）：立项单/承认书只有他能改，回传签字版、归档也只允许他本人或管理员。</summary>
    public string? OwnerEmpNo { get; set; }

    public string? OwnerName { get; set; }

    /// <summary>项目当前研发工程师：规格书只有他能改；研发经理只审批，不看编辑入口。</summary>
    public string? EngineerEmpNo { get; set; }

    public string? EngineerName { get; set; }

    /// <summary>版本研发经理（节点 3 提交审批时指定，节点 5 沿用）；未指派时为空。</summary>
    public string? ManagerEmpNo { get; set; }

    public string? ManagerName { get; set; }

    /// <summary>
    /// 版本行本身，带七个流程的 21 列留痕（Node{n}EmpNo / Done / DoneTime）。
    /// 页面上的「流程记录」直接渲染它，不再另查一次库。
    /// </summary>
    public ProjectVersionModel? Version { get; set; }

    /// <summary>七个节点负责人工号→姓名，流程记录表直接显示姓名。</summary>
    public Dictionary<string, string> NodeNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 本项目所有版本的版本行（含七个节点的 21 列留痕），按创建顺序。
    /// 流程记录按版本分组展示整条历史，不能只拿当前版本那一行。
    /// </summary>
    public List<ProjectVersionModel> Versions { get; set; } = [];

    /// <summary>本项目所有版本的流转记录，页面按 DocVersion 分组后翻译成业务节点名。</summary>
    public List<ApprovalFlowModel> ExtraFlows { get; set; } = [];

    /// <summary>
    /// 本项目所有版本的流程日志（T_ZYQD_ProjectFlowLog），按版本 + 序号排好。
    /// 「流程记录」表直接渲染这份数据，不再从流水倒推，也就不存在把操作人认错的问题。
    /// </summary>
    public List<ProjectFlowLogModel> FlowLogs { get; set; } = [];

    public static bool Has(string? docGuid) => !string.IsNullOrWhiteSpace(docGuid);
}

/// <summary>
/// 一屏三单（立项单 / 规格书 / 承认书）打开或切换时所需的全量数据。
/// 由 <see cref="Services.MotorDocService.GetBundleAsync"/> 一次取齐，
/// 三个单据组件共用同一份：
/// 1. 同一版本的三张单据只查一轮库，切换时不重复查询；
/// 2. 同一渲染树里的多个子组件不会并发使用同一个 scoped DbContext。
/// </summary>
public class MotorDocBundle
{
    /// <summary>三单所属项目。</summary>
    public string? ProjectGuid { get; set; }

    /// <summary>三单所属版本号。</summary>
    public string? VersionNo { get; set; }

    public MotorLxModel? Lx { get; set; }
    public MotorGgModel? Gg { get; set; }
    public MotorCrModel? Cr { get; set; }

    /// <summary>三单定位 + 版本流程节点 + 流程留痕，时间线 / 翻页箭头 / 审批指派共用。</summary>
    public MotorVersionDocs Docs { get; set; } = new();

    /// <summary>版本下拉的版本号（按立项单口径，最新在前）。</summary>
    public List<string> VersionNos { get; set; } = [];

    /// <summary>版本下拉的版本行（含归档等状态）。</summary>
    public List<ProjectVersionModel> Versions { get; set; } = [];

    /// <summary>项目表上的当前版本号，用于下拉标注「当前版本」。</summary>
    public string? CurrentVersionNo { get; set; }

    /// <summary>
    /// 本版本最近一次退回记录（含原因），由父组件一次查回，
    /// 三个单据组件直接读它，避免并发使用同一个 DbContext 报错。
    /// </summary>
    public ApprovalFlowModel? LatestReject { get; set; }

    /// <summary>三份单据都不存在（版本刚建、还没有任何单据）。</summary>
    public bool IsEmpty => Lx is null && Gg is null && Cr is null;

    /// <summary>某个 DocGuid 是否落在本 bundle 的三份单据里（判断「同版本切换，不用重查」）。</summary>
    public bool ContainsDocGuid(string? docGuid)
        => !string.IsNullOrWhiteSpace(docGuid)
           && (SameDoc(Lx?.DocGuid, docGuid) || SameDoc(Gg?.DocGuid, docGuid) || SameDoc(Cr?.DocGuid, docGuid));

    private static bool SameDoc(string? a, string? b)
        => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 一个流程节点的完成记录（对应 T_ZYQD_ProjectVersion 的 Node{n}Done / EmpNo / DoneTime）。
/// 归档后查档与单据页的「流程记录」都用它。
/// </summary>
public class MotorFlowRecord
{
    /// <summary>节点号 1..7，见 <see cref="Utilities.MotorNode"/>。</summary>
    public int Node { get; set; }

    /// <summary>流程名，取 MotorNode.Title（「待谁做什么」口径）。</summary>
    public string Title { get; set; } = "";

    public bool Done { get; set; }

    public string? EmpNo { get; set; }

    /// <summary>负责人姓名，按工号实时解析账号中心；查不到时为 null，页面回退显示工号。</summary>
    public string? EmpName { get; set; }

    public DateTime? DoneTime { get; set; }

    /// <summary>负责人展示名：优先姓名，其次工号，都没有就空着。</summary>
    public string OwnerText => EmpName ?? EmpNo ?? "";

    /// <summary>完成时间统一显示到秒，库里本来就是 DATETIME2。</summary>
    public string DoneTimeText => DoneTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "";

    /// <summary>完成情况的中文文案。</summary>
    public string StateText => Done ? "已完成" : "未完成";
}

/// <summary>
/// 规格书 / 承认书提交审批前的必填校验。
/// 范围：一、二节参数逐项必填，第四节两张图必传，第六节包装每行「尺寸 / 材质 / 数量」必填；
/// 三（选配配件）、五（产品附件）、七（操作说明）以及 ⑨ 自定义功能不强制。
/// 电池相关的行只在产品带电池时才要求（输入电源勾了锂电池，或 内置锂电 = 是）。
/// 返回的标签按页面顺序排列，直接拼进提示里。
/// </summary>
public static class MotorDocRequired
{
    public static List<string> Missing(MotorDocExtra extra)
    {
        var fields = extra.Fields ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();

        string Get(string key) => fields.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";
        bool HasAny(params string[] keys) => keys.Any(k => Get(k).Length > 0);
        void Need(string label, params string[] keys)
        {
            if (!HasAny(keys)) missing.Add(label);
        }

        var builtInBattery = MotorProjectOptions.Same(Get(MotorDocKeys.InternalBattery), MotorProjectOptions.YesNo[0]);
        var hasBattery = builtInBattery
                         || Get(MotorDocKeys.PowerSupply).Contains("Li-onBattery", StringComparison.OrdinalIgnoreCase);

        // ===== 一、产品功性能要求及参数规格表 =====
        Need("输入电压", MotorDocKeys.InputVoltage, MotorDocKeys.InputVoltage + "Other");
        Need("额定扭矩", MotorDocKeys.RatedTorque);
        Need("运行速度", MotorDocKeys.Speed);
        Need("额定功率", MotorDocKeys.RatedPower);
        Need("运行噪音", MotorDocKeys.Noise);
        Need("遥控频率", MotorDocKeys.RadioFrequency);
        Need("遥控协议", MotorDocKeys.Protocol);
        Need("遥控技术", MotorDocKeys.RadioMode);
        Need("RF信号距离", MotorDocKeys.RfDistance);
        Need("智能模块", MotorDocKeys.SmartModule);
        Need("功能", MotorDocKeys.Function, "functionOther");
        Need("输入电源", MotorDocKeys.PowerSupply, MotorDocKeys.PowerSupplyOther);
        Need("内置锂电", MotorDocKeys.InternalBattery);
        if (builtInBattery)
        {
            Need("内置锂电节数", "batteryCells");
            Need("内置锂电容量", "batteryMah");
        }
        if (hasBattery)
        {
            Need("电池续航性能", MotorDocKeys.BatteryEndurance);
            Need("电池类型", MotorDocKeys.BatteryType, "batteryTypeOther");
            Need("电池额定容量", MotorDocKeys.BatteryCapacity);
            Need("电池续航测试负载", "batteryTestLoad");
            Need("电池续航测试工作制", "batteryTestDuty");
            Need("电池续航测试运行高度", "batteryTestHeight");
            Need("电池续航测试可充电次数", "batteryTestCycles");
        }
        Need("充电方式", MotorDocKeys.RechargePort);
        Need("兼容QC协议快充", MotorDocKeys.FastCharge);
        Need("行程头", MotorDocKeys.MotorHead);
        Need("输出轴", MotorDocKeys.Shaft);
        Need("线材型号", MotorDocKeys.Cord);
        Need("线材认证", MotorDocKeys.CordCertified);
        Need("线材颜色", MotorDocKeys.CordColor, "cordColorOther");
        Need("线材类型", MotorDocKeys.CordType, "cordTypeOther");
        Need("线材是否带插头", MotorDocKeys.CordPlug, "cordPlugOther");
        Need("线材长度", MotorDocKeys.CordLength, "cordLengthOther");
        Need("外管直径", "tubeDiameter");
        Need("外管颜色", "tubeColor");
        Need("外管长度限制", "tubeLengthLimit");
        Need("长度", MotorDocKeys.MotorLength);
        Need("产品重量", MotorDocKeys.MotorWeight);
        Need("持续运行时间", MotorDocKeys.ProtectionTime);
        Need("产品应用场合", MotorDocKeys.Applications);
        Need("丝印或镭雕图纸", MotorDocKeys.SurfacePrint);
        Need("认证要求", MotorDocKeys.Certification, "certificationOther");
        Need("质保期限", MotorDocKeys.Warranty);
        Need("产品特殊功能", MotorDocKeys.SpecialFunction);
        Need("客户特殊要求", MotorDocKeys.OtherRequirement);

        // ===== 二、产品使用工况 =====
        Need("使用环境", MotorDocKeys.UsageEnv, "usageOther");
        Need("IP等级", MotorDocKeys.IpDegree, "ipOther");
        Need("工作温度", MotorDocKeys.WorkingTemp);
        Need("静电防护等级", MotorDocKeys.Esd);
        Need("客户配套件", MotorDocKeys.CustomerParts);
        Need("客户组装接口尺寸", MotorDocKeys.InterfaceDim);
        Need("客户使用载荷", MotorDocKeys.CustomerLoad);

        // ===== 四、产品尺寸图 =====
        Need("外形尺寸图", MotorDocKeys.OverallDrawing);
        Need("电控系统图", MotorDocKeys.ControlDiagram);

        // ===== 六、包装：每行尺寸 / 材质 / 内含数量 =====
        foreach (var row in extra.Packages ?? new List<MotorPackageRow>())
        {
            var name = string.IsNullOrWhiteSpace(row.Name) ? "包装" : row.Name!.Trim();
            var parts = new List<string>();
            if (string.IsNullOrWhiteSpace(row.Size)) parts.Add("尺寸");
            if (string.IsNullOrWhiteSpace(row.Material)) parts.Add("材质");
            if (string.IsNullOrWhiteSpace(row.Qty)) parts.Add("数量");
            if (parts.Count > 0) missing.Add($"{name}（{string.Join(" / ", parts)}）");
        }

        return missing;
    }
}
