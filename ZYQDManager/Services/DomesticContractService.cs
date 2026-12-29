using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 内销合同（销售合同书）读写。抬头与明细分表存放：
/// 抬头 T_ZYQD_Cotract_Domestic 一行一张合同，明细 T_ZYQD_Cotract_Domestic_Item 按 Guid 挂靠。
/// </summary>
public class DomesticContractService
{
    private readonly SqlServerDbContext _db;

    public DomesticContractService(SqlServerDbContext db)
    {
        _db = db;
    }

    public async Task<(List<ZyqdDomesticContractModel> Rows, int Total)> QueryPageAsync(
        DomesticContractQueryDto query, int skip, int take, CancellationToken ct = default)
    {
        var q = ApplySort(ApplyFilter(_db.DomesticContracts.AsNoTracking(), query), query);

        var total = await q.CountAsync(ct);
        if (take <= 0) take = 20;
        if (skip < 0) skip = 0;

        var rows = await q.Skip(skip).Take(take).ToListAsync(ct);
        return (rows, total);
    }

    public async Task<ZyqdDomesticContractModel?> GetHeaderAsync(string? guid, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0)
            return null;

        return await _db.DomesticContracts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.DocumentGuid == guid && x.deleteSigh != "X", ct);
    }

    public async Task<List<ZyqdDomesticContractItemModel>> GetItemsAsync(string? guid, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0)
            return [];

        return await _db.DomesticContractItems.AsNoTracking()
            .Where(x => x.DocumentGuid == guid)
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);
    }

    public async Task<(ZyqdDomesticContractModel? Header, List<ZyqdDomesticContractItemModel> Items)> GetAsync(
        string? guid, CancellationToken ct = default)
    {
        var header = await GetHeaderAsync(guid, ct);
        if (header is null)
            return (null, []);

        var items = await GetItemsAsync(guid, ct);
        return (header, items);
    }

    /// <summary>列表/编辑页的数据权限：能看全部，或者是本单的需求人。</summary>
    public bool CanAccess(ZyqdDomesticContractModel row, DomesticContractQueryDto query)
    {
        if (query.ViewAll) return true;
        var empNo = (query.ViewerEmpNo ?? "").Trim();
        return empNo.Length > 0
               && !string.IsNullOrWhiteSpace(row.Person)
               && string.Equals(row.Person.Trim(), empNo, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 按模板规则生成合同编号：JC-ZYyyyyMMdd-客户简称，占用则依次加 -1、-2。
    /// 客户简称（CRM 的 new_shortname）是中文时取拼音首字母，如「广东时代」→ GDSD；
    /// 已经是英文/数字的保持原样。
    /// </summary>
    public async Task<string> BuildContractNoAsync(
        string? namePart, string? excludeDocumentGuid = null, CancellationToken ct = default)
    {
        var part = ToContractNoPart(namePart);
        if (part.Length == 0)
            part = "客户";

        var desired = $"JC-ZY{DateTime.Today:yyyyMMdd}-{part}";
        var candidate = desired;
        var n = 0;
        while (await ContractNoExistsAsync(candidate, excludeDocumentGuid, ct))
        {
            n++;
            candidate = $"{desired}-{n}";
        }

        return candidate;
    }

    /// <summary>
    /// 合同编号里的客户简称片段：含中文时取拼音首字母并只保留字母/数字（如「广东时代」→ GDSD，
    /// 「世纪京泰家具（唐山）」→ SJJTJJTS）；不含中文的原样返回。
    /// </summary>
    public static string ToContractNoPart(string? namePart)
    {
        var text = (namePart ?? "").Trim();
        if (text.Length == 0) return "";

        var hasChinese = text.Any(c => c >= 0x4E00 && c <= 0x9FFF);
        if (!hasChinese)
            return text;

        var sb = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            if (TinyPinyin.PinyinHelper.IsChinese(c))
            {
                var py = TinyPinyin.PinyinHelper.GetPinyin(c);
                if (!string.IsNullOrEmpty(py)) sb.Append(char.ToUpperInvariant(py[0]));
            }
            else if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(char.ToUpperInvariant(c));
            }
        }
        return sb.ToString();
    }

    public async Task<bool> ContractNoExistsAsync(
        string? contractNo, string? excludeDocumentGuid = null, CancellationToken ct = default)
    {
        var no = (contractNo ?? "").Trim();
        if (no.Length == 0)
            return false;

        var skip = (excludeDocumentGuid ?? "").Trim();
        var q = _db.DomesticContracts.AsNoTracking()
            .Where(x => x.deleteSigh != "X" && x.ContractNo == no);
        if (skip.Length > 0)
            q = q.Where(x => x.DocumentGuid != skip);

        return await q.AnyAsync(ct);
    }

    public async Task<(bool Ok, string? Message, string? Guid)> SaveAsync(
        ZyqdDomesticContractModel header,
        List<ZyqdDomesticContractItemModel> lines,
        string? empNo,
        bool isCreate,
        CancellationToken ct = default)
    {
        empNo = (empNo ?? "").Trim();
        if (empNo.Length == 0)
            return (false, "无法获取当前登录工号，请重新登录后再保存", null);

        var err = Validate(header, lines);
        if (err is not null)
            return (false, err, header.DocumentGuid);

        header.ClientNo = CotractPiTypes.NormalizeClientNo(header.ClientNo);
        header.ContractNo = (header.ContractNo ?? "").Trim();
        if (header.ContractNo.Length == 0)
            header.ContractNo = await BuildContractNoAsync(header.ClientName, header.DocumentGuid, ct);

        if (await ContractNoExistsAsync(header.ContractNo, header.DocumentGuid, ct))
            return (false, $"合同编号「{header.ContractNo}」已存在，请修改后再保存", header.DocumentGuid);

        DomesticContractCalc.ApplyAll(header, lines);

        var now = DateTime.Now;
        var guid = (header.DocumentGuid ?? "").Trim();
        var isNew = isCreate || guid.Length == 0;

        ZyqdDomesticContractModel? target = null;
        if (!isNew)
            target = await _db.DomesticContracts.FirstOrDefaultAsync(x => x.DocumentGuid == guid, ct);
        if (target is null)
        {
            isNew = true;
            guid = Guid.NewGuid().ToString("N");
        }

        if (isNew)
        {
            target = new ZyqdDomesticContractModel
            {
                DocumentGuid = guid,
                CreateTime = now,
                CreatePerson = empNo,
                Person = string.IsNullOrWhiteSpace(header.Person) ? empNo : header.Person!.Trim()
            };
            _db.DomesticContracts.Add(target);
        }
        else if (string.IsNullOrWhiteSpace(target!.Person))
        {
            target.Person = empNo;
        }

        target.ContractNo = header.ContractNo;
        target.ClientNo = header.ClientNo;
        target.ClientName = header.ClientName;
        target.ClientAddress = header.ClientAddress;
        target.ClientTel = header.ClientTel;
        target.ClientContact = header.ClientContact;
        target.SignPerson = header.SignPerson;
        target.PerformancePlace = header.PerformancePlace;
        target.SignDate = CotractPiTypes.FormatDate(header.SignDate);
        target.PaymentTerm = header.PaymentTerm;
        target.DeliveryTerm = header.DeliveryTerm;
        target.TotalInclTax = header.TotalInclTax;
        target.TotalExclTax = header.TotalExclTax;
        target.TotalTax = header.TotalTax;
        target.Remark = header.Remark;
        target.Status = string.IsNullOrWhiteSpace(header.Status) ? "草稿" : header.Status;
        target.UpdateTime = now;
        target.UpdatePerson = empNo;
        target.deleteSigh = "N";

        var oldItems = await _db.DomesticContractItems
            .Where(x => x.DocumentGuid == guid)
            .ToListAsync(ct);
        if (oldItems.Count > 0)
            _db.DomesticContractItems.RemoveRange(oldItems);

        var order = 0;
        foreach (var line in lines)
        {
            DomesticContractCalc.Apply(line);
            _db.DomesticContractItems.Add(new ZyqdDomesticContractItemModel
            {
                DocumentGuid = guid,
                SortOrder = order++,
                MaterialNo = line.MaterialNo,
                MaterialName = line.MaterialName,
                ClientModel = line.ClientModel,
                Model = line.Model,
                Unit = line.Unit,
                Qty = line.Qty,
                PriceInclTax = line.PriceInclTax,
                AmountInclTax = line.AmountInclTax,
                PriceExclTax = line.PriceExclTax,
                AmountExclTax = line.AmountExclTax,
                TaxRate = line.TaxRate,
                TaxAmount = line.TaxAmount,
                Remark = line.Remark
            });
        }

        await _db.SaveChangesAsync(ct);
        header.DocumentGuid = guid;
        return (true, null, guid);
    }

    public async Task<(bool Ok, string? Message)> DeleteAsync(
        string? guid, string? empNo = null, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0)
            return (false, "单据编号为空");

        var header = await _db.DomesticContracts.FirstOrDefaultAsync(x => x.DocumentGuid == guid, ct);
        if (header is null || header.deleteSigh == "X")
            return (false, "记录不存在或已删除");

        var now = DateTime.Now;
        var person = (empNo ?? "").Trim();
        header.deleteSigh = "X";
        header.deleteTime = now;
        header.deletePerson = person;
        header.UpdateTime = now;
        if (person.Length > 0)
            header.UpdatePerson = person;

        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>复制一张内销合同：内容相同、新 Guid、合同编号按当天规则重新生成。</summary>
    public async Task<(bool Ok, string? Message, string? NewGuid)> CopyAsync(
        string? sourceGuid, string? empNo, CancellationToken ct = default)
    {
        empNo = (empNo ?? "").Trim();
        if (empNo.Length == 0)
            return (false, "无法获取当前登录工号，请重新登录后再复制", null);

        var (header, items) = await GetAsync(sourceGuid, ct);
        if (header is null)
            return (false, "源合同不存在或已被删除", null);

        header.Id = 0;
        header.DocumentGuid = null;
        header.ContractNo = await BuildContractNoAsync(header.ClientName, null, ct);
        header.CreatePerson = null;
        header.CreateTime = null;
        header.UpdatePerson = null;
        header.UpdateTime = null;
        header.deleteSigh = "N";
        header.deleteTime = null;
        header.deletePerson = null;
        header.SignDate = CotractPiTypes.FormatDate(DateTime.Today);

        foreach (var item in items)
            item.Id = 0;

        return await SaveAsync(header, items, empNo, isCreate: true, ct);
    }

    private static string? Validate(ZyqdDomesticContractModel header, List<ZyqdDomesticContractItemModel> lines)
    {
        if (string.IsNullOrWhiteSpace(header.ClientNo))
            return "请填写需方客户编号";
        if (string.IsNullOrWhiteSpace(header.ClientName))
            return "需方客户名称为空，请先确认客户编号能从 CRM 带出资料";
        if (string.IsNullOrWhiteSpace(header.SignDate))
            return "请填写签订日期";
        if (string.IsNullOrWhiteSpace(header.PaymentTerm))
            return "付款条件未从 CRM 带出，请确认客户编号后重新带出";
        if (lines.Count == 0)
            return "请至少添加一行明细";
        for (var i = 0; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i].MaterialName))
                return $"第{i + 1}行名称为空";
            if (lines[i].Qty <= 0)
                return $"第{i + 1}行数量必须大于 0";
        }

        return null;
    }

    private static IQueryable<ZyqdDomesticContractModel> ApplyFilter(
        IQueryable<ZyqdDomesticContractModel> q, DomesticContractQueryDto query)
    {
        q = q.Where(x => x.deleteSigh != "X" && x.DocumentGuid != null && x.DocumentGuid != "");

        if (!query.ViewAll)
        {
            var empNo = (query.ViewerEmpNo ?? "").Trim();
            if (empNo.Length == 0)
                return q.Where(x => false);
            q = q.Where(x => x.Person != null && x.Person == empNo);
        }

        // 多条件逐条 AND 叠加；没有多条件时回退到单条件口径
        if (query.Filters is { Count: > 0 })
        {
            foreach (var f in query.Filters)
                q = ApplyOneCondition(q, f.Column, (f.Keyword ?? "").Trim(), f.DateStart, f.DateEnd);
            return q;
        }

        return ApplyOneCondition(q, query.FilterColumn, (query.Keyword ?? "").Trim(), query.DateStart, query.DateEnd);
    }

    private static IQueryable<ZyqdDomesticContractModel> ApplyOneCondition(
        IQueryable<ZyqdDomesticContractModel> q, string? column, string keyword, DateTime? dateStart, DateTime? dateEnd)
    {
        if (string.Equals(column, "创建日期", StringComparison.Ordinal))
        {
            if (dateStart is { } from)
            {
                var start = from.Date;
                q = q.Where(x => x.CreateTime != null && x.CreateTime >= start);
            }

            if (dateEnd is { } to)
            {
                var end = to.Date.AddDays(1);
                q = q.Where(x => x.CreateTime != null && x.CreateTime < end);
            }

            return q;
        }

        if (string.Equals(column, "修改时间", StringComparison.Ordinal))
        {
            if (dateStart is { } from)
            {
                var start = from.Date;
                q = q.Where(x => x.UpdateTime != null && x.UpdateTime >= start);
            }

            if (dateEnd is { } to)
            {
                var end = to.Date.AddDays(1);
                q = q.Where(x => x.UpdateTime != null && x.UpdateTime < end);
            }

            return q;
        }

        if (keyword.Length == 0)
            return q;

        return column switch
        {
            "合同编号" => q.Where(x => x.ContractNo != null && x.ContractNo.Contains(keyword)),
            "客户编号" => q.Where(x => x.ClientNo != null && (x.ClientNo.Contains(keyword) || x.ClientNo.EndsWith(keyword))),
            "客户名称" => q.Where(x => x.ClientName != null && x.ClientName.Contains(keyword)),
            "需方代表" => q.Where(x => x.ClientContact != null && x.ClientContact.Contains(keyword)),
            "需求人" => q.Where(x => x.Person != null && x.Person.Contains(keyword)),
            "修改人" => q.Where(x => x.UpdatePerson != null && x.UpdatePerson.Contains(keyword)),
            _ => q.Where(x =>
                (x.ContractNo != null && x.ContractNo.Contains(keyword))
                || (x.ClientName != null && x.ClientName.Contains(keyword))
                || (x.ClientNo != null && (x.ClientNo.Contains(keyword) || x.ClientNo.EndsWith(keyword))))
        };
    }

    private static IQueryable<ZyqdDomesticContractModel> ApplySort(
        IQueryable<ZyqdDomesticContractModel> q, DomesticContractQueryDto query)
    {
        var desc = query.SortDescending;
        return query.SortLabel switch
        {
            "ContractNo" => desc ? q.OrderByDescending(x => x.ContractNo) : q.OrderBy(x => x.ContractNo),
            "ClientNo" => desc ? q.OrderByDescending(x => x.ClientNo) : q.OrderBy(x => x.ClientNo),
            "ClientName" => desc ? q.OrderByDescending(x => x.ClientName) : q.OrderBy(x => x.ClientName),
            "ClientContact" => desc ? q.OrderByDescending(x => x.ClientContact) : q.OrderBy(x => x.ClientContact),
            "TotalInclTax" => desc ? q.OrderByDescending(x => x.TotalInclTax) : q.OrderBy(x => x.TotalInclTax),
            "SignDate" => desc ? q.OrderByDescending(x => x.SignDate) : q.OrderBy(x => x.SignDate),
            "Person" => desc ? q.OrderByDescending(x => x.Person) : q.OrderBy(x => x.Person),
            "CreatePerson" => desc ? q.OrderByDescending(x => x.CreatePerson) : q.OrderBy(x => x.CreatePerson),
            "UpdatePerson" => desc ? q.OrderByDescending(x => x.UpdatePerson) : q.OrderBy(x => x.UpdatePerson),
            "UpdateTime" => desc ? q.OrderByDescending(x => x.UpdateTime) : q.OrderBy(x => x.UpdateTime),
            _ => desc ? q.OrderByDescending(x => x.CreateTime) : q.OrderBy(x => x.CreateTime)
        };
    }
}
