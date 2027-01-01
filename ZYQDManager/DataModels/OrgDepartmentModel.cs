using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ZYQDManager.DataModels;

/// <summary>
/// 组织架构 T_ZYQD_Org：部门 / 子部门树。
/// 人员表 T_ZYQD_Employee.Department 存部门名称，与 Name 保持对齐。
/// </summary>
[Table("T_ZYQD_Org")]
public class OrgDepartmentModel
{
    [Key]
    [Column("Id")]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    [Column("Name")]
    [MaxLength(100)]
    public string Name { get; set; } = "";

    /// <summary>上级部门 Id；为空表示顶级部门。</summary>
    [Column("ParentId")]
    public long? ParentId { get; set; }

    /// <summary>同级排序号（同一 ParentId 下从小到大依次展示）。</summary>
    [Column("SortNo")]
    public int SortNo { get; set; }

    [Column("IsEnabled")]
    public bool IsEnabled { get; set; } = true;

    [Column("DeleteFlag")]
    [MaxLength(1)]
    public string? DeleteFlag { get; set; }

    [Column("CreateTime")]
    public DateTime CreateTime { get; set; }

    [Column("UpdateTime")]
    public DateTime? UpdateTime { get; set; }

    [Column("UpdateEmpNo")]
    [MaxLength(20)]
    public string? UpdateEmpNo { get; set; }
}
