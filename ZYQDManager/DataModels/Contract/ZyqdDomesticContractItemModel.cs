using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ZYQDManager.DataModels;

/// <summary>
/// 内销合同明细行，表 T_ZYQD_Cotract_Domestic_Item。
/// 一行 = 合同表格里的一行物料；含税/不含税/税额三个金额由界面按数量、含税单价、税率算出后落库。
/// </summary>
[Table("T_ZYQD_Cotract_Domestic_Item")]
public class ZyqdDomesticContractItemModel
{
    [Key]
    public int Id { get; set; }

    /// <summary>所属合同抬头 Guid。</summary>
    [Column("Guid")]
    public string? DocumentGuid { get; set; }

    public int SortOrder { get; set; }

    /// <summary>物料号，来自合同基础数据，用于带出名称/客户型号/型号。</summary>
    public string? MaterialNo { get; set; }

    /// <summary>名称（做选项）。</summary>
    public string? MaterialName { get; set; }

    /// <summary>客户型号，选中物料后自动带出。</summary>
    public string? ClientModel { get; set; }

    /// <summary>型号，选中物料后取基础合同数据的物料 specs（materiaSpecs）带出。</summary>
    public string? Model { get; set; }

    /// <summary>单位（做选项）。</summary>
    public string? Unit { get; set; }

    public double Qty { get; set; }

    /// <summary>含税单价（元/台）。</summary>
    public double PriceInclTax { get; set; }

    /// <summary>含税合计 = 数量 × 含税单价。</summary>
    public double AmountInclTax { get; set; }

    /// <summary>不含税单价 = 含税单价 ÷ (1 + 税率)。</summary>
    public double PriceExclTax { get; set; }

    /// <summary>金额合计（不含税）= 数量 × 不含税单价。</summary>
    public double AmountExclTax { get; set; }

    /// <summary>税率，存小数（0.13 表示 13%）。</summary>
    public double TaxRate { get; set; }

    /// <summary>税额 = 含税合计 − 金额合计。</summary>
    public double TaxAmount { get; set; }

    public string? Remark { get; set; }
}
