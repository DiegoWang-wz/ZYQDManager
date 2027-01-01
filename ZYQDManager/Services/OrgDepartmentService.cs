using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 组织架构维护（T_ZYQD_Org）：部门 / 子部门树的增删改查与层次计算。
/// </summary>
public class OrgDepartmentService
{
    private readonly SqlServerDbContext _db;

    public OrgDepartmentService(SqlServerDbContext db)
    {
        _db = db;
    }

    public async Task<List<OrgDepartmentModel>> GetAllAsync(CancellationToken ct = default)
    {
        return await _db.OrgDepartments.AsNoTracking()
            .Where(x => x.DeleteFlag != "X")
            .OrderBy(x => x.SortNo)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);
    }

    public async Task<OrgDepartmentModel?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        return await _db.OrgDepartments.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.DeleteFlag != "X", ct);
    }

    /// <summary>组织树内存索引：部门权限按「节点及其全部下级」判断时使用。</summary>
    public async Task<OrgTree> GetTreeAsync(CancellationToken ct = default)
    {
        try
        {
            var list = await GetAllAsync(ct);
            return new OrgTree(list);
        }
        catch
        {
            return OrgTree.Empty;
        }
    }

    public async Task<(bool Ok, string Message)> SaveAsync(
        OrgDepartmentModel input, string? empNo, CancellationToken ct = default)
    {
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) return (false, "部门名称不能为空");
        if (name.Length > 100) return (false, "部门名称不能超过 100 个字符");

        // 上级不能是自己或自己的下级，避免成环
        if (input.ParentId is not null && input.Id > 0)
        {
            if (input.ParentId == input.Id) return (false, "上级部门不能选择自己");
            var all = await GetAllAsync(ct);
            var descendants = CollectDescendantIds(all, input.Id);
            if (input.ParentId is not null && descendants.Contains(input.ParentId.Value))
                return (false, "上级部门不能选择自己的下级部门");
        }

        var duplicate = await _db.OrgDepartments.AsNoTracking()
            .Where(x => x.DeleteFlag != "X" && x.Name == name
                        && ((input.ParentId == null && x.ParentId == null) || x.ParentId == input.ParentId)
                        && x.Id != input.Id)
            .AnyAsync(ct);
        if (duplicate) return (false, "同一上级部门下已存在同名部门");

        var now = DateTime.Now;
        if (input.Id > 0)
        {
            var row = await _db.OrgDepartments
                .FirstOrDefaultAsync(x => x.Id == input.Id && x.DeleteFlag != "X", ct);
            if (row is null) return (false, "部门不存在或已删除");
            var parentChanged = row.ParentId != input.ParentId;
            row.Name = name;
            row.ParentId = input.ParentId;
            row.IsEnabled = input.IsEnabled;
            row.UpdateTime = now;
            row.UpdateEmpNo = empNo;
            if (parentChanged)
                row.SortNo = await NextSortNoAsync(input.ParentId, ct);
        }
        else
        {
            _db.OrgDepartments.Add(new OrgDepartmentModel
            {
                Name = name,
                ParentId = input.ParentId,
                SortNo = await NextSortNoAsync(input.ParentId, ct),
                IsEnabled = input.IsEnabled,
                DeleteFlag = null,
                CreateTime = now,
                UpdateTime = now,
                UpdateEmpNo = empNo
            });
        }

        await _db.SaveChangesAsync(ct);
        return (true, input.Id > 0 ? "已保存" : "已新增");
    }

    private async Task<int> NextSortNoAsync(long? parentId, CancellationToken ct)
    {
        var max = await _db.OrgDepartments.AsNoTracking()
            .Where(x => x.DeleteFlag != "X" && x.ParentId == parentId)
            .MaxAsync(x => (int?)x.SortNo, ct);
        return (max ?? -1) + 1;
    }

    /// <summary>
    /// 同级上移 / 下移一位；direction = -1 上移，+1 下移。
    /// 同 ParentId 下的部门按 SortNo、Id 排序后交换相邻两项的 SortNo。
    /// </summary>
    public async Task<(bool Ok, string Message)> MoveAsync(
        long id, int direction, string? empNo, CancellationToken ct = default)
    {
        if (direction != -1 && direction != 1) return (false, "无效的移动方向");

        var all = await _db.OrgDepartments
            .Where(x => x.DeleteFlag != "X")
            .ToListAsync(ct);
        var current = all.FirstOrDefault(x => x.Id == id);
        if (current is null) return (false, "部门不存在或已删除");

        var siblings = all.Where(x => x.ParentId == current.ParentId)
            .OrderBy(x => x.SortNo)
            .ThenBy(x => x.Id)
            .ToList();
        var index = siblings.FindIndex(x => x.Id == id);
        var targetIndex = index + direction;
        if (targetIndex < 0 || targetIndex >= siblings.Count)
            return (false, direction < 0 ? "已经是同级第一个" : "已经是同级最后一个");

        // 先按当前顺序重排为 0..n-1，再交换相邻两项
        for (var i = 0; i < siblings.Count; i++) siblings[i].SortNo = i;
        (siblings[index].SortNo, siblings[targetIndex].SortNo) =
            (siblings[targetIndex].SortNo, siblings[index].SortNo);

        var now = DateTime.Now;
        siblings[index].UpdateTime = now;
        siblings[index].UpdateEmpNo = empNo;
        siblings[targetIndex].UpdateTime = now;
        siblings[targetIndex].UpdateEmpNo = empNo;

        await _db.SaveChangesAsync(ct);
        return (true, direction < 0 ? "已上移" : "已下移");
    }

    public async Task<(bool Ok, string Message)> DeleteAsync(long id, string? empNo, CancellationToken ct = default)
    {
        var row = await _db.OrgDepartments
            .FirstOrDefaultAsync(x => x.Id == id && x.DeleteFlag != "X", ct);
        if (row is null) return (false, "部门不存在或已删除");

        var hasChildren = await _db.OrgDepartments.AsNoTracking()
            .AnyAsync(x => x.ParentId == id && x.DeleteFlag != "X", ct);
        if (hasChildren) return (false, "请先删除或移走下级部门");

        row.DeleteFlag = "X";
        row.UpdateTime = DateTime.Now;
        row.UpdateEmpNo = empNo;
        await _db.SaveChangesAsync(ct);
        return (true, "已删除");
    }

    /// <summary>
    /// 按部门文本（账号中心历史写法，如「遮阳研发一部」）解析组织节点 Id：
    /// 名称归一化后精确匹配；匹配不到返回 null（页面按文字回退显示）。
    /// </summary>
    public static long? ResolveOrgId(string? department, IEnumerable<OrgDepartmentModel> all)
    {
        var key = ZyqdDepartments.Normalize(department);
        if (key.Length == 0) return null;

        var hit = all
            .Where(x => x.DeleteFlag != "X" && !string.IsNullOrWhiteSpace(x.Name))
            .Where(x => string.Equals(ZyqdDepartments.Normalize(x.Name), key, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.IsEnabled)
            .ThenBy(x => x.Id)
            .FirstOrDefault();
        return hit?.Id;
    }

    /// <summary>某部门及其全部下级部门的 Id 集合。</summary>
    public static HashSet<long> CollectDescendantIds(IEnumerable<OrgDepartmentModel> all, long rootId)
    {
        var result = new HashSet<long> { rootId };
        var byParent = all.Where(x => x.ParentId is not null)
            .GroupBy(x => x.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());

        var stack = new Stack<long>();
        stack.Push(rootId);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!byParent.TryGetValue(cur, out var children)) continue;
            foreach (var c in children)
            {
                if (result.Add(c)) stack.Push(c);
            }
        }

        return result;
    }

    /// <summary>某部门及其全部下级部门的名称集合（子部门递归展开）。</summary>
    public static HashSet<string> CollectDescendantNames(IEnumerable<OrgDepartmentModel> all, long rootId)
    {
        var ids = CollectDescendantIds(all, rootId);
        return all.Where(x => ids.Contains(x.Id))
            .Select(x => x.Name)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
