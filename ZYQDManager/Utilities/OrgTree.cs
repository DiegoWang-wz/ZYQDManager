using ZYQDManager.DataModels;

namespace ZYQDManager.Utilities;

/// <summary>
/// 组织架构树的内存索引（T_ZYQD_Org 一次性加载）。
/// 部门权限统一按「某节点及其全部下级节点」判断，不再按固定部门文本精确匹配：
/// 以后调整部门树或把人员从父节点挪到子科室，权限范围自动跟着变。
/// </summary>
public sealed class OrgTree
{
    private readonly List<OrgDepartmentModel> _nodes;
    private readonly Dictionary<long, OrgDepartmentModel> _byId;
    private readonly Dictionary<string, OrgDepartmentModel> _byKey;
    private readonly Dictionary<long, List<long>> _children;

    public OrgTree(IEnumerable<OrgDepartmentModel>? nodes)
    {
        _nodes = (nodes ?? [])
            .Where(x => x.DeleteFlag != "X" && !string.IsNullOrWhiteSpace(x.Name))
            .ToList();
        _byId = _nodes.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        _byKey = new Dictionary<string, OrgDepartmentModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in _nodes.OrderByDescending(x => x.IsEnabled).ThenBy(x => x.Id))
        {
            var key = ZyqdDepartments.Normalize(n.Name);
            if (key.Length > 0 && !_byKey.ContainsKey(key))
                _byKey[key] = n;
        }

        _children = _nodes
            .Where(x => x.ParentId is not null)
            .GroupBy(x => x.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());
    }

    public static OrgTree Empty => new([]);

    public IReadOnlyList<OrgDepartmentModel> Nodes => _nodes;

    /// <summary>按部门名解析节点（忽略「遮阳驱动/遮阳」前缀与空白差异）。</summary>
    public OrgDepartmentModel? Find(string? department)
    {
        var key = ZyqdDepartments.Normalize(department);
        if (key.Length == 0) return null;
        return _byKey.TryGetValue(key, out var hit) ? hit : null;
    }

    public long? ResolveId(string? department) => Find(department)?.Id;

    /// <summary>某节点及其全部下级节点的 Id 集合；节点不存在时返回空集。</summary>
    public HashSet<long> SubtreeIds(string? department)
    {
        var root = Find(department);
        if (root is null) return [];

        var result = new HashSet<long> { root.Id };
        var stack = new Stack<long>();
        stack.Push(root.Id);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!_children.TryGetValue(cur, out var kids)) continue;
            foreach (var k in kids)
            {
                if (result.Add(k)) stack.Push(k);
            }
        }
        return result;
    }

    /// <summary>某节点及其全部下级节点的名称集合（含节点自身）。</summary>
    public HashSet<string> SubtreeNames(string? department)
    {
        var ids = SubtreeIds(department);
        return _byId.Values
            .Where(x => ids.Contains(x.Id))
            .Select(x => x.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>department 是否属于 ancestorName 节点及其任意下级节点。</summary>
    public bool Contains(string? ancestorName, string? department)
    {
        var anc = Find(ancestorName);
        var desc = Find(department);
        if (anc is null || desc is null)
        {
            // 组织表里找不到时退回名称归一化比较，兼容历史数据
            var a = ZyqdDepartments.Normalize(ancestorName);
            var d = ZyqdDepartments.Normalize(department);
            return a.Length > 0 && string.Equals(a, d, StringComparison.OrdinalIgnoreCase);
        }

        return SubtreeIds(anc.Name).Contains(desc.Id);
    }
}
