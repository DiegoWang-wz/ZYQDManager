using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;

namespace ZYQDManager.Services;

public class ClientAliasService
{
    private readonly SqlServerDbContext _db;
    private readonly DbContextOptions<SqlServerDbContext> _options;

    public ClientAliasService(SqlServerDbContext db, DbContextOptions<SqlServerDbContext> options)
    {
        _db = db;
        _options = options;
    }

    /// <summary>
    /// 校验物料客户号是否与付款客户同属一个归属客户（或其本人）。
    /// 使用独立的 DbContext，避免与页面其它异步加载并发访问同一上下文。
    /// </summary>
    public async Task<bool> IsSameFamilyAsync(
        string? billClientNo, string? productClientNo, CancellationToken ct = default)
    {
        var bill = CotractPiTypes.NormalizeClientNo(billClientNo);
        var prod = CotractPiTypes.NormalizeClientNo(productClientNo);
        if (bill.Length == 0 || prod.Length == 0) return true;
        if (string.Equals(bill, prod, StringComparison.OrdinalIgnoreCase)) return true;

        await using var db = new SqlServerDbContext(_options);
        var pair = new[] { bill, prod };
        var aliases = await db.ClientAliases.AsNoTracking()
            .Where(a => a.ClientNo != null && a.MasterClientNo != null
                        && (a.deleteSigh == null || a.deleteSigh != "X")
                        && pair.Contains(a.ClientNo))
            .Select(a => new { a.ClientNo, a.MasterClientNo })
            .ToListAsync(ct);

        string MasterOf(string no)
        {
            var hit = aliases.FirstOrDefault(a =>
                string.Equals((a.ClientNo ?? "").Trim(), no, StringComparison.OrdinalIgnoreCase));
            return hit is null || string.IsNullOrWhiteSpace(hit.MasterClientNo)
                ? no
                : (hit.MasterClientNo ?? "").Trim();
        }

        return string.Equals(MasterOf(bill), MasterOf(prod), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 批量解析客户号：如果客户有别名映射，返回主客户号（MasterClientNo）；
    /// 没有映射则返回原客户号。
    /// 返回字典：key = 原始客户号, value = 解析后的主客户号
    /// </summary>
    public async Task<Dictionary<string, string>> ResolveMasterClientNosAsync(
        IEnumerable<string?> clientNos, CancellationToken ct = default)
    {
        var list = clientNos
            .Select(x => CotractPiTypes.NormalizeClientNo(x))
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in list)
            result[c] = c; // 默认返回自身

        if (list.Count == 0)
            return result;

        var aliases = await _db.ClientAliases.AsNoTracking()
            .Where(a => a.ClientNo != null && a.MasterClientNo != null
                        && (a.deleteSigh == null || a.deleteSigh != "X")
                        && list.Contains(a.ClientNo))
            .Select(a => new { a.ClientNo, a.MasterClientNo })
            .ToListAsync(ct);

        foreach (var a in aliases)
        {
            var key = (a.ClientNo ?? "").Trim();
            var master = (a.MasterClientNo ?? "").Trim();
            if (key.Length == 0 || master.Length == 0) continue;
            result[key] = master;
        }

        return result;
    }

    /// <summary>
    /// 从 Excel 导入客户别名对应关系。
    /// 列：序号 | 客户编号 | 客户名称 | 国家 | 归属客户编号
    /// 国家列忽略。
    /// 返回 (成功条数, 跳过条数, 错误信息)
    /// </summary>
    public async Task<(int Ok, int Skip, string? Error)> ImportFromExcelAsync(
        string excelPath, string? operatorName, CancellationToken ct = default)
    {
        if (!File.Exists(excelPath))
            return (0, 0, "文件不存在：" + excelPath);

        try
        {
            using var wb = new XLWorkbook(excelPath);
            var ws = wb.Worksheets.First();
            var rows = ws.RowsUsed().ToList();
            if (rows.Count == 0)
                return (0, 0, "Excel 为空");

            // 第一行是表头，从第二行开始读
            var dataRows = rows.Skip(1).ToList();

            var ok = 0;
            var skip = 0;
            var now = DateTime.Now;
            var op = (operatorName ?? "").Trim();

            // 先读已有的，避免重复
            var existing = await _db.ClientAliases.AsNoTracking()
                .Where(a => a.deleteSigh == null || a.deleteSigh != "X")
                .Select(a => new { a.ClientNo, a.MasterClientNo })
                .ToListAsync(ct);
            var existingSet = new HashSet<string>(
                existing.Select(e => (e.ClientNo ?? "").Trim() + "|" + (e.MasterClientNo ?? "").Trim()),
                StringComparer.OrdinalIgnoreCase);

            foreach (var row in dataRows)
            {
                var clientNo = row.Cell(2).GetString().Trim();
                var clientName = row.Cell(3).GetString().Trim();
                var masterClientNo = row.Cell(5).GetString().Trim();

                if (string.IsNullOrWhiteSpace(clientNo) || string.IsNullOrWhiteSpace(masterClientNo))
                {
                    skip++;
                    continue;
                }

                var key = clientNo + "|" + masterClientNo;
                if (existingSet.Contains(key))
                {
                    skip++;
                    continue;
                }

                _db.ClientAliases.Add(new ZyqdClientAliasModel
                {
                    ClientNo = clientNo,
                    ClientName = string.IsNullOrWhiteSpace(clientName) ? null : clientName,
                    MasterClientNo = masterClientNo,
                    Remark = null,
                    CreatePerson = op.Length == 0 ? null : op,
                    CreateTime = now,
                    UpdatePerson = op.Length == 0 ? null : op,
                    UpdateTime = now,
                    deleteSigh = "N"
                });

                existingSet.Add(key);
                ok++;
            }

            await _db.SaveChangesAsync(ct);
            return (ok, skip, null);
        }
        catch (Exception ex)
        {
            return (0, 0, ex.Message);
        }
    }

    /// <summary>分页查询客户别名列表</summary>
    /// <param name="customerScope">非空时：只返回 ClientNo 或 MasterClientNo 在集合内的记录</param>
    public async Task<(List<ZyqdClientAliasModel> Rows, int Total)> QueryPageAsync(
        string? keyword, int skip, int take,
        HashSet<string>? customerScope = null,
        CancellationToken ct = default)
    {
        var q = _db.ClientAliases.AsNoTracking()
            .Where(x => x.deleteSigh == null || x.deleteSigh != "X");

        if (customerScope != null && customerScope.Count > 0)
        {
            q = q.Where(x =>
                (x.ClientNo != null && customerScope.Contains(x.ClientNo))
                || (x.MasterClientNo != null && customerScope.Contains(x.MasterClientNo)));
        }

        var kw = (keyword ?? "").Trim();
        if (kw.Length > 0)
        {
            q = q.Where(x =>
                (x.ClientNo != null && x.ClientNo.Contains(kw))
                || (x.ClientName != null && x.ClientName.Contains(kw))
                || (x.MasterClientNo != null && x.MasterClientNo.Contains(kw))
                || (x.Remark != null && x.Remark.Contains(kw)));
        }

        var total = await q.CountAsync(ct);
        var rows = await q
            .OrderBy(x => x.MasterClientNo)
            .ThenBy(x => x.ClientNo == x.MasterClientNo ? 0 : 1)
            .ThenBy(x => x.ClientNo)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

        return (rows, total);
    }

    /// <summary>单条详情</summary>
    public Task<ZyqdClientAliasModel?> GetAsync(int id, CancellationToken ct = default)
        => _db.ClientAliases.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (x.deleteSigh == null || x.deleteSigh != "X"), ct);

    /// <summary>不分页查询（导出用），筛选条件与分页查询一致</summary>
    public async Task<List<ZyqdClientAliasModel>> QueryAllAsync(
        string? keyword, HashSet<string>? customerScope = null, CancellationToken ct = default)
    {
        var q = _db.ClientAliases.AsNoTracking()
            .Where(x => x.deleteSigh == null || x.deleteSigh != "X");

        if (customerScope != null && customerScope.Count > 0)
        {
            q = q.Where(x =>
                (x.ClientNo != null && customerScope.Contains(x.ClientNo))
                || (x.MasterClientNo != null && customerScope.Contains(x.MasterClientNo)));
        }

        var kw = (keyword ?? "").Trim();
        if (kw.Length > 0)
        {
            q = q.Where(x =>
                (x.ClientNo != null && x.ClientNo.Contains(kw))
                || (x.ClientName != null && x.ClientName.Contains(kw))
                || (x.MasterClientNo != null && x.MasterClientNo.Contains(kw))
                || (x.Remark != null && x.Remark.Contains(kw)));
        }

        return await q
            .OrderBy(x => x.MasterClientNo)
            .ThenBy(x => x.ClientNo == x.MasterClientNo ? 0 : 1)
            .ThenBy(x => x.ClientNo)
            .ToListAsync(ct);
    }

    /// <summary>生成导出 Excel</summary>
    public static byte[] BuildExcel(IReadOnlyList<ZyqdClientAliasModel> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("客户从属关系");
        string[] titles = { "序号", "客户编号", "客户名称", "归属客户编号", "备注", "创建时间", "修改人", "修改时间" };
        for (var i = 0; i < titles.Length; i++)
            ws.Cell(1, i + 1).Value = titles[i];
        var header = ws.Range(1, 1, 1, titles.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        header.Style.Font.FontColor = XLColor.White;

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var row = i + 2;
            ws.Cell(row, 1).Value = i + 1;
            ws.Cell(row, 2).Value = r.ClientNo ?? "";
            ws.Cell(row, 3).Value = r.ClientName ?? "";
            ws.Cell(row, 4).Value = r.MasterClientNo ?? "";
            ws.Cell(row, 5).Value = r.Remark ?? "";
            ws.Cell(row, 6).Value = r.CreateTime?.ToString("yyyy-MM-dd HH:mm") ?? "";
            ws.Cell(row, 7).Value = r.UpdatePerson ?? "";
            ws.Cell(row, 8).Value = r.UpdateTime?.ToString("yyyy-MM-dd HH:mm") ?? "";
        }

        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>新增或更新</summary>
    public async Task<(bool Ok, string? Msg, int Id)> SaveAsync(
        ZyqdClientAliasModel model, string? operatorName, CancellationToken ct = default)
    {
        var op = (operatorName ?? "").Trim();
        var clientNo = (model.ClientNo ?? "").Trim();
        var masterClientNo = (model.MasterClientNo ?? "").Trim();
        var clientName = string.IsNullOrWhiteSpace(model.ClientName) ? null : model.ClientName.Trim();
        var remark = string.IsNullOrWhiteSpace(model.Remark) ? null : model.Remark.Trim();

        if (clientNo.Length == 0)
            return (false, "请输入客户编号", 0);
        if (masterClientNo.Length == 0)
            return (false, "请输入归属客户编号", 0);

        // 检查重复（同一客户+同一归属不能重复）
        var dup = await _db.ClientAliases
            .FirstOrDefaultAsync(x =>
                x.ClientNo == clientNo
                && x.MasterClientNo == masterClientNo
                && (x.deleteSigh == null || x.deleteSigh != "X")
                && x.Id != model.Id, ct);
        if (dup != null)
            return (false, "该客户编号与归属客户编号的关系已存在", dup.Id);

        var now = DateTime.Now;

        if (model.Id > 0)
        {
            var exist = await _db.ClientAliases
                .FirstOrDefaultAsync(x => x.Id == model.Id, ct);
            if (exist == null)
                return (false, "记录不存在", 0);

            exist.ClientNo = clientNo;
            exist.ClientName = clientName;
            exist.MasterClientNo = masterClientNo;
            exist.Remark = remark;
            exist.UpdatePerson = op.Length == 0 ? null : op;
            exist.UpdateTime = now;
        }
        else
        {
            _db.ClientAliases.Add(new ZyqdClientAliasModel
            {
                ClientNo = clientNo,
                ClientName = clientName,
                MasterClientNo = masterClientNo,
                Remark = remark,
                CreatePerson = op.Length == 0 ? null : op,
                CreateTime = now,
                UpdatePerson = op.Length == 0 ? null : op,
                UpdateTime = now,
                deleteSigh = "N"
            });
        }

        await _db.SaveChangesAsync(ct);
        var id = model.Id > 0 ? model.Id : (await _db.ClientAliases
            .FirstAsync(x => x.ClientNo == clientNo && x.MasterClientNo == masterClientNo
                && (x.deleteSigh == null || x.deleteSigh != "X"), ct)).Id;
        return (true, null, id);
    }

    /// <summary>删除（软删）</summary>
    public async Task<(bool Ok, string? Msg)> DeleteAsync(
        int id, string? operatorName, CancellationToken ct = default)
    {
        var row = await _db.ClientAliases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row == null)
            return (false, "记录不存在");

        row.deleteSigh = "X";
        row.UpdatePerson = (operatorName ?? "").Trim();
        row.UpdateTime = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }
}
