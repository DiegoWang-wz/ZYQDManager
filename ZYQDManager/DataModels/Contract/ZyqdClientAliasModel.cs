namespace ZYQDManager.DataModels;

/// <summary>客户别名/重塑编号关系 T_ZYQD_Client_Alias</summary>
public class ZyqdClientAliasModel
{
    public int Id { get; set; }
    /// <summary>实际客户编号（重塑号）</summary>
    public string? ClientNo { get; set; }
    /// <summary>客户名称</summary>
    public string? ClientName { get; set; }
    /// <summary>归属/主客户编号（基础资料按此维度共享）</summary>
    public string? MasterClientNo { get; set; }
    /// <summary>备注</summary>
    public string? Remark { get; set; }
    public string? CreatePerson { get; set; }
    public DateTime? CreateTime { get; set; }
    public string? UpdatePerson { get; set; }
    public DateTime? UpdateTime { get; set; }
    public string? deleteSigh { get; set; }
}
