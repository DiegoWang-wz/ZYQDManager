using ZYQDManager.Services;

namespace ZYQDManager.Utilities;

/// <summary>
/// 列表 UI 快照：顶栏返回时按 key 取回，否则取 localStorage 里记住的筛选条件。
/// </summary>
public static class ListUiStateStore
{
    public static class Keys
    {
        public const string Sir = "/sir";
        public const string Quotation = "/quotation";
        public const string QuotationBase = "/quotation-base";
        public const string CotractPi = "/contract";
        public const string CotractBase = "/contract-base";
        public const string CotractPacking = "/contract-pk";
        public const string DomesticPacking = "/contract-nx-pk";
        public const string DomesticContract = "/contract-nx";
        public const string Project = "/project-list";
        public const string MotorProject = "/project";
        public const string Personnel = "/personnel";
    }

    public static PagedListUiState? Take(LastListReturnService store, string listKey)
        => store.TakeIfMatch(listKey);

    /// <summary>返回快照优先，其次 localStorage 里记住的筛选条件。</summary>
    public static Task<PagedListUiState?> TakeOrDefaultAsync(LastListReturnService store, string listKey)
        => store.TakeOrDefaultAsync(listKey);

    public static void Capture(LastListReturnService store, string listKey, PagedListUiState snap)
        => store.Capture(listKey, snap);
}
