namespace ZYQDManager.DataDtos;

/// <summary>内销合同列表查询参数：多条件 AND 叠加，权限按 Person 过滤。</summary>
public sealed class DomesticContractQueryDto
{
    public string FilterColumn { get; set; } = "合同编号";
    public string? Keyword { get; set; }

    /// <summary>多条件筛选，有值时优先使用；为空时回退到单条件口径。</summary>
    public List<ListFilterCondition>? Filters { get; set; }

    public DateTime? DateStart { get; set; }
    public DateTime? DateEnd { get; set; }

    public bool ViewAll { get; set; }
    public string? ViewerEmpNo { get; set; }

    public string? SortLabel { get; set; }
    public bool SortDescending { get; set; } = true;
}

/// <summary>内销合同列表可筛字段，Key/Label 同为中文表头名。</summary>
public static class DomesticContractFilterFields
{
    public static readonly (string Key, string Label)[] All =
    [
        ("合同编号", "合同编号"),
        ("客户编号", "客户编号"),
        ("客户名称", "客户名称"),
        ("需方代表", "需方代表"),
        ("需求人", "需求人"),
        ("创建日期", "创建日期"),
        ("修改人", "修改人"),
        ("修改时间", "修改时间")
    ];

    public static bool IsDateFilter(string? filterColumn)
        => filterColumn is "创建日期" or "修改时间";
}

/// <summary>
/// 内销合同页面的可选值。模板里标注「做选项」的列（名称 / 单位 / 付款条件）从这里取，
/// 后续要调整只改这一处，不用翻模板。
/// </summary>
public static class DomesticContractOptions
{
    public const string PerformancePlace = "浙江新昌县";
    public const string DeliveryTerm = "签订合同起45天内完成生产。";

    public static readonly IReadOnlyList<string> Units = ["台", "套", "件", "只", "个", "米", "卷", "箱", "根"];

    public static readonly IReadOnlyList<string> Names =
        ["管状电机", "外置电机", "遥控器", "配件", "控制系统"];

    public static readonly IReadOnlyList<string> PaymentTerms =
    [
        "30%定金，70%款到发货",
        "100%款到发货",
        "预付全款",
        "货到付款",
        "月结30天",
        "月结60天"
    ];

    public const string DefaultPaymentTerm = "30%定金，70%款到发货";

    /// <summary>税率下拉：显示 13%，落库 0.13。</summary>
    public static readonly IReadOnlyList<(double Value, string Label)> TaxRates =
    [
        (0.13, "13%"),
        (0.09, "9%"),
        (0.06, "6%"),
        (0.03, "3%"),
        (0.01, "1%"),
        (0, "0%")
    ];
}
