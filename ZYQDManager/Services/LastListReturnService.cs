using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 列表 UI 快照：内存槽位仅供顶栏「返回」恢复一次；
/// 同时把筛选条件持久化到 localStorage，让下次从菜单进入列表也能沿用。
/// </summary>
public sealed class LastListReturnService
{
    private const string MemoryKeyPrefix = "zyqd:list-fields:";

    private readonly LocalStorageHelper _storage;
    private string? _listKey;
    private PagedListUiState? _state;
    private bool _pendingRestore;
    private Task _persistTask = Task.CompletedTask;

    public LastListReturnService(LocalStorageHelper storage)
    {
        _storage = storage;
    }

    public void Capture(string listKey, PagedListUiState state)
    {
        var key = NormalizeKey(listKey);
        if (key.Length == 0 || state is null) return;
        _listKey = key;
        _state = Clone(state);

        // 写 localStorage 是 JS interop，只能异步；串行排队避免后写被先写覆盖
        _persistTask = PersistChainAsync(_persistTask, key, state);
    }

    /// <summary>顶栏「返回」即将导航前回写标记。</summary>
    public void MarkReturning() => _pendingRestore = true;

    /// <summary>非返回导航时取消待恢复，避免菜单进列表误用旧快照。</summary>
    public void CancelPendingRestore() => _pendingRestore = false;

    /// <summary>若正从返回进入且 key 匹配，取出快照并清空；否则返回 null。</summary>
    public PagedListUiState? TakeIfMatch(string listKey)
    {
        if (!_pendingRestore) return null;
        var key = NormalizeKey(listKey);
        if (key.Length == 0 || !string.Equals(_listKey, key, StringComparison.OrdinalIgnoreCase))
            return null;

        _pendingRestore = false;
        var snap = _state;
        _state = null;
        _listKey = null;
        return snap;
    }

    /// <summary>
    /// 优先返回顶栏「返回」带的完整快照（含条件值）；
    /// 否则读 localStorage 里记住的筛选字段，只恢复空的条件框，不恢复输入值。
    /// </summary>
    public async Task<PagedListUiState?> TakeOrDefaultAsync(string listKey)
    {
        var snap = TakeIfMatch(listKey);
        if (snap is not null) return snap;

        // 等未完成的写入落盘，防止刚切换页面时读到旧值
        try { await _persistTask.ConfigureAwait(false); }
        catch { /* 持久化失败不影响列表加载 */ }

        var key = NormalizeKey(listKey);
        if (key.Length == 0) return null;
        try
        {
            var saved = await _storage.GetAsync<PagedListUiState?>(MemoryKeyPrefix + key)
                .ConfigureAwait(false);
            if (saved is null) return null;
            saved.Page = 0;
            return saved;
        }
        catch
        {
            // localStorage 不可用（预渲染 / 连接断开）时按无记忆处理
            return null;
        }
    }

    private async Task PersistChainAsync(Task previous, string key, PagedListUiState state)
    {
        try { await previous.ConfigureAwait(false); }
        catch { /* 前一次写入失败不阻断后续写入 */ }

        try
        {
            await _storage.SetAsync(MemoryKeyPrefix + key, new PagedListUiState
            {
                // 只记「加了哪些筛选字段」：值全部丢掉，页码也不记
                Page = 0,
                PageSize = state.PageSize,
                FilterColumn = null,
                Keyword = null,
                DateStart = null,
                DateEnd = null,
                Extra = StripFilterValues(state.Extra),
                Flag1 = state.Flag1,
                Flag2 = state.Flag2,
            }).ConfigureAwait(false);
        }
        catch
        {
            // 记忆是附加功能，写不进去也不能影响列表
        }
    }

    /// <summary>
    /// Extra 里按 \u001e 分条件、\u001f 分字段与值；这里只留字段名。
    /// 有些页的 Extra 前面还带单据类型 \u001d 前缀，需要逐段保留。
    /// </summary>
    private static string? StripFilterValues(string? extra)
    {
        if (string.IsNullOrWhiteSpace(extra)) return null;

        var sections = extra.Split('\u001d');
        for (var s = 0; s < sections.Length; s++)
        {
            var conditions = sections[s].Split('\u001e');
            for (var i = 0; i < conditions.Length; i++)
            {
                var field = conditions[i].Split('\u001f')[0];
                conditions[i] = field.Length == 0 ? "" : field;
            }
            sections[s] = string.Join('\u001e', conditions);
        }
        return string.Join('\u001d', sections);
    }

    private static string NormalizeKey(string? listKey)
    {
        var k = (listKey ?? "").Trim();
        if (k.Length == 0) return "";
        return k.StartsWith('/') ? k : "/" + k;
    }

    private static PagedListUiState Clone(PagedListUiState s) => new()
    {
        Page = s.Page,
        PageSize = s.PageSize,
        FilterColumn = s.FilterColumn,
        Keyword = s.Keyword,
        DateStart = s.DateStart,
        DateEnd = s.DateEnd,
        Extra = s.Extra,
        Flag1 = s.Flag1,
        Flag2 = s.Flag2,
    };
}
