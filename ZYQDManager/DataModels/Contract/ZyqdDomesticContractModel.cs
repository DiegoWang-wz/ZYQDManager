using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ZYQDManager.DataModels;

/// <summary>
/// 内销合同抬头，表 T_ZYQD_Cotract_Domestic。
/// 与客户 PI 不同，抬头和明细分两张表（明细见 <see cref="ZyqdDomesticContractItemModel"/>），
/// 抬头一行就是一张合同，列表/查询不需要按 Guid 分组。
/// </summary>
[Table("T_ZYQD_Cotract_Domestic")]
public class ZyqdDomesticContractModel
{
    [Key]
    public int Id { get; set; }

    [Column("Guid")]
    public string? DocumentGuid { get; set; }

    /// <summary>合同编号，形如 JC-ZY20260605-客户简称。</summary>
    public string? ContractNo { get; set; }

    public string? ClientNo { get; set; }
    public string? ClientName { get; set; }
    public string? ClientAddress { get; set; }
    public string? ClientTel { get; set; }

    /// <summary>需方代表（签章栏左侧），选客户时从 CRM 联系人带出。</summary>
    public string? ClientContact { get; set; }

    /// <summary>供方代表（签章栏右侧），按填写人自动带出。</summary>
    public string? SignPerson { get; set; }

    /// <summary>合同履行地，默认浙江新昌县。</summary>
    public string? PerformancePlace { get; set; }

    /// <summary>签订日期，存 yyyy-MM-dd 字符串，与客户 PI 的 DATE 字段口径一致。</summary>
    [Column("SignDate")]
    public string? SignDate { get; set; }

    /// <summary>付款条件，从可选列表选择。</summary>
    public string? PaymentTerm { get; set; }

    /// <summary>供货期条款文本，默认「签订合同起45天内完成生产。」</summary>
    public string? DeliveryTerm { get; set; }

    /// <summary>价税合计（含税合计之和）。</summary>
    public double TotalInclTax { get; set; }

    /// <summary>金额合计（不含税）。</summary>
    public double TotalExclTax { get; set; }

    /// <summary>税额合计。</summary>
    public double TotalTax { get; set; }

    public string? Remark { get; set; }

    /// <summary>单据状态，预留：草稿 / 已确认。</summary>
    public string? Status { get; set; }

    /// <summary>需求人（工号），列表按此做数据权限过滤。</summary>
    public string? Person { get; set; }

    public DateTime? CreateTime { get; set; }
    public DateTime? UpdateTime { get; set; }
    public string? CreatePerson { get; set; }
    public string? UpdatePerson { get; set; }

    public string? deleteSigh { get; set; }
    public DateTime? deleteTime { get; set; }
    public string? deletePerson { get; set; }
}
