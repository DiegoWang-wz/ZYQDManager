using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;

namespace ZYQDManager.Services;

public class CotractPiService
{
    private readonly SqlServerDbContext _db;
    private readonly CrmCustomerService _crm;

    public CotractPiService(SqlServerDbContext db, CrmCustomerService crm)
    {
        _db = db;
        _crm = crm;
    }

    public async Task<(List<ZyqdCotractPiModel> Rows, int Total)> QueryPageAsync(
        CotractPiQueryDto query, int skip, int take, CancellationToken ct = default)
    {
        if (query.RequireClientNo && string.IsNullOrWhiteSpace(query.ClientNo))
            return ([], 0);

        var q = ApplyFilter(_db.CotractPis.AsNoTracking(), query);
        var idQuery = q.GroupBy(x => x.DocumentGuid).Select(g => g.Min(x => x.Id));
        var docs = _db.CotractPis.AsNoTracking().Where(x => idQuery.Contains(x.Id));
        docs = ApplySort(docs, query);

        var total = await docs.CountAsync(ct);
        if (take <= 0) take = 20;
        if (skip < 0) skip = 0;

        var rows = await docs
            .Skip(skip)
            .Take(take)
            .Select(x => new ZyqdCotractPiModel
            {
                Id = x.Id,
                DocumentGuid = x.DocumentGuid,
                ClientNo = x.ClientNo,
                ClientName = x.ClientName,
                var6 = x.var6,
                Person = x.Person,
                INVOICE_NO = x.INVOICE_NO,
                var13 = x.var13,
                var14 = x.var14,
                BILL_TO_FOB = x.BILL_TO_FOB,
                BILL_TO_DATE = x.BILL_TO_DATE,
                CreateTime = x.CreateTime,
                CreatePerson = x.CreatePerson,
                UpdateTime = x.UpdateTime,
                UpdatePerson = x.UpdatePerson,
                BILL_TO_PO_REF = x.BILL_TO_PO_REF
            })
            .ToListAsync(ct);

        return (rows, total);
    }

    public async Task<(bool Ok, string? Message)> DeleteByGuidAsync(
        string? guid, string? empNo = null, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0)
            return (false, "单据编号为空");

        var rows = await _db.CotractPis
            .Where(x => x.DocumentGuid == guid && x.deleteSigh != "X")
            .ToListAsync(ct);
        if (rows.Count == 0)
            return (false, "记录不存在或已删除");

        var now = DateTime.Now;
        var person = (empNo ?? "").Trim();
        foreach (var row in rows)
        {
            row.deleteSigh = "X";
            row.deleteTime = now;
            row.deletePerson = person;
            row.UpdateTime = now;
            if (person.Length > 0)
                row.UpdatePerson = person;
        }

        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<List<ZyqdCotractPiModel>> GetByGuidAsync(string? guid, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0)
            return [];

        return await _db.CotractPis.AsNoTracking()
            .Where(x => x.DocumentGuid == guid && x.deleteSigh != "X")
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
    }

    public async Task<List<ZyqdCotractPiModel>> GetByGuidsAsync(string? guids, CancellationToken ct = default)
    {
        var ids = SplitGuids(guids);
        if (ids.Count == 0)
            return [];

        var rows = await _db.CotractPis.AsNoTracking()
            .Where(x => x.DocumentGuid != null && ids.Contains(x.DocumentGuid) && x.deleteSigh != "X")
            .ToListAsync(ct);

        var map = rows
            .GroupBy(x => x.DocumentGuid ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).ToList(), StringComparer.OrdinalIgnoreCase);

        var list = new List<ZyqdCotractPiModel>();
        foreach (var id in ids)
        {
            if (map.TryGetValue(id, out var group))
                list.AddRange(group);
        }

        // 与来源客户PI一致：按勾选单据顺序，组内按 Id（录入顺序），不按料号重排
        return list;
    }

    public async Task<(List<ZyqdCotractPiModel> Rows, string? Error)> LoadCustomerCiDraftAsync(
        string? sourceGuids, string? orderType, CancellationToken ct = default)
        => await LoadDerivedDraftAsync(sourceGuids, orderType, "客户CI", ct);

    public async Task<(List<ZyqdCotractPiModel> Rows, string? Error)> LoadCustomsPiDraftAsync(
        string? sourceGuids, string? orderType, CancellationToken ct = default)
        => await LoadDerivedDraftAsync(sourceGuids, orderType, "报关PI", ct);

    public async Task<(List<ZyqdCotractPiModel> Rows, string? Error)> LoadDerivedDraftAsync(
        string? sourceGuids, string? orderType, string documentKind, CancellationToken ct = default)
    {
        var rows = CotractPiTypes.OrderSourceDocsByCreated(await GetByGuidsAsync(sourceGuids, ct));
        if (rows.Count == 0)
            return ([], null);

        var kind = (documentKind ?? "").Trim();
        var isCi = kind == "客户CI";
        var today = CotractPiTypes.FormatDate(DateTime.Today);
        var sourceType = string.IsNullOrWhiteSpace(orderType) ? rows[0].var6 : orderType;
        var targetType = isCi
            ? CotractPiTypes.ToCustomerCiType(sourceType)
            : CotractPiTypes.ToCustomsPiType(sourceType);

        var unique = rows
            .GroupBy(x => x.DocumentGuid ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        var sourceGuidCsv = string.Join(",", unique
            .Select(x => (x.DocumentGuid ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        var sourceInvoices = string.Join(",", unique
            .Select(x => (x.INVOICE_NO ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        if (!isCi && unique.Count > 1)
        {
            var block = CotractPiTypes.CustomsMergeBlockReason(unique);
            if (block != null)
                return ([], block);
        }

        var ship = unique.Sum(ParseFee);
        var insure = unique.Sum(x => x.Insurance_premium);
        var ratioExt = unique.Sum(x => x.Payment_ratio_Ext);
        var balance = unique.Sum(x => x.balance_before_delivery);

        var percent = 1d;
        if (!isCi && CotractPiTypes.NeedsCustomsDiscount(targetType))
        {
            percent = await _crm.GetClientPercentAsync(rows[0].ClientNo, ct);
            if (percent <= 0) percent = 1;
        }

        // 客户CI/报关PI按自己的单据类型重新取名，不沿用源客户PI的发票号。
        // 源单号只写入 var13/var15 供查看，不参与取名；寄售报关 PI 的名称段
        // 仍由 InvoiceNamePart 按 JS21(真实客户名) 动态拼接。
        var derivedInvoice = await BuildInvoiceNoAsync(
            rows[0].ClientNo,
            rows[0].ClientName,
            targetType,
            excludeDocumentGuid: null,
            ct);

        string? mergedPo = null;
        if (!isCi && unique.Count > 1)
        {
            var pos = unique
                .Select(x => (x.BILL_TO_PO_REF ?? "").Trim())
                .Where(x => x.Length > 0)
                .SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (pos.Count > 0)
                mergedPo = string.Join(",", pos);
        }

        foreach (var row in rows)
        {
            var lineInvoice = (row.INVOICE_NO ?? "").Trim();
            var lineGuid = (row.DocumentGuid ?? "").Trim();
            row.Id = 0;
            row.DocumentGuid = null;
            row.var6 = targetType;
            row.var11 = isCi ? "客户CI" : "报关PI";
            row.var13 = sourceInvoices.Length > 0 ? sourceInvoices : lineInvoice;
            row.var14 = sourceGuidCsv;
            row.var15 = lineInvoice.Length > 0 ? lineInvoice : null;
            row.var16 = lineGuid.Length > 0 ? lineGuid : null;
            if (mergedPo != null)
                row.BILL_TO_PO_REF = mergedPo;
            row.BILL_TO_DATE = today;
            row.var5 = today;
            row.var10 = ship.ToString("0.##");
            row.Insurance_premium = insure;
            row.Payment_ratio_Ext = ratioExt;
            row.balance_before_delivery = balance;
            row.deleteSigh = "N";
            row.percent = percent;
            row.Cotract_PI_type = CotractPiTypes.ResolveTemplateType(targetType, row.ClientNo);
            if (!isCi)
                CotractPiTypes.ApplyCustomsPartyOverrides(row);
            row.INVOICE_NO = derivedInvoice;
        }

        return (rows, null);
    }

    private static double ParseFee(ZyqdCotractPiModel x)
        => double.TryParse(x.var10, out var n) ? n : 0;

    private static List<string> SplitGuids(string? raw)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
            return list;
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!list.Contains(part, StringComparer.OrdinalIgnoreCase))
                list.Add(part);
        }
        return list;
    }

    public bool CanAccess(ZyqdCotractPiModel row, CotractPiQueryDto query)
    {
        if (query.ViewAll) return true;
        var empNo = (query.ViewerEmpNo ?? "").Trim();
        return empNo.Length > 0
               && !string.IsNullOrWhiteSpace(row.Person)
               && string.Equals(row.Person.Trim(), empNo, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> BuildInvoiceNoAsync(
        string? clientNo, string? clientNameOld, string? orderType, string? excludeDocumentGuid = null, CancellationToken ct = default)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        var name = CotractPiTypes.InvoiceNamePart(orderType, clientNameOld);
        var prefix = CotractPiTypes.DocumentInvoicePrefix(orderType);
        var today = DateTime.Today;
        var year = today.ToString("yy");
        var md = today.ToString("MMdd");
        var desired = $"{year}{prefix}{md}-{name}";
        return await EnsureUniqueInvoiceNoAsync(desired, orderType, excludeDocumentGuid, ct);
    }

    public Task<bool> InvoiceNoExistsAsync(
        string? invoiceNo, string? orderType, string? excludeDocumentGuid = null, CancellationToken ct = default)
        => InvoiceNoTakenAsync(invoiceNo, orderType, excludeDocumentGuid, ct);

    public async Task<string> EnsureUniqueInvoiceNoAsync(
        string? invoiceNo, string? orderType, string? excludeDocumentGuid = null, CancellationToken ct = default)
    {
        var desired = (invoiceNo ?? "").Trim();
        if (desired.Length == 0)
            return "";

        var candidate = desired;
        var n = 0;
        while (await InvoiceNoTakenAsync(candidate, orderType, excludeDocumentGuid, ct))
        {
            n++;
            candidate = $"{desired}-{n}";
        }
        return candidate;
    }

    public async Task<(bool Ok, string? Message, string? Guid)> SaveAsync(
        ZyqdCotractPiModel header,
        List<CotractPiLineDto> lines,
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
        CotractPiTypes.ApplySplitPaymentDefaults(header);
        header.Cotract_PI_type = CotractPiTypes.ResolveTemplateType(header.var6, header.ClientNo);
        header.var11 = CotractPiTypes.DocumentKind(header.var6);
        header.var12 = CotractPiTypes.ResolveVar12(header.Cotract_PI_type);
        if (header.var11 == "PI")
        {
            header.var13 = header.INVOICE_NO;
            header.var14 = null;
        }
        header.percent = header.percent == 0 ? 1 : header.percent;
        header.deleteSigh = "N";
        header.BILL_TO_DATE = CotractPiTypes.FormatDate(header.BILL_TO_DATE);
        header.var2 = CotractPiTypes.FormatDate(header.var2);
        header.var5 = CotractPiTypes.FormatDate(header.var5);
        if (!string.IsNullOrWhiteSpace(header.SignDate))
            header.SignDate = CotractPiTypes.FormatDate(header.SignDate);

        var now = DateTime.Now;
        var guid = (header.DocumentGuid ?? "").Trim();
        List<ZyqdCotractPiModel> old = [];
        if (!isCreate && guid.Length > 0)
            old = await _db.CotractPis.Where(x => x.DocumentGuid == guid).ToListAsync(ct);

        string? createPerson;
        DateTime? createTime;
        string person;
        if (old.Count > 0)
        {
            createPerson = old[0].CreatePerson;
            createTime = old[0].CreateTime;
            person = string.IsNullOrWhiteSpace(old[0].Person) ? empNo : old[0].Person!.Trim();
        }
        else
        {
            guid = Guid.NewGuid().ToString("N");
            createPerson = empNo;
            createTime = now;
            person = string.IsNullOrWhiteSpace(header.Person) ? empNo : header.Person.Trim();
        }

        header.INVOICE_NO = (header.INVOICE_NO ?? "").Trim();

        var currency = lines.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.currency_unit))?.currency_unit
                       ?? header.currency_unit;

        var rows = new List<ZyqdCotractPiModel>(lines.Count);
        foreach (var line in lines)
        {
            var origin = line.origin_price != 0 ? line.origin_price : line.price;
            rows.Add(new ZyqdCotractPiModel
            {
                DocumentGuid = guid,
                Status = header.Status,
                Person = person,
                Cotract_PI_type = header.Cotract_PI_type,
                BILL_TO_info1 = header.BILL_TO_info1,
                BILL_TO_info2 = header.BILL_TO_info2,
                BILL_TO_info3 = header.BILL_TO_info3,
                BILL_TO_info4 = header.BILL_TO_info4,
                SHIP_TO_info1 = header.SHIP_TO_info1,
                SHIP_TO_info2 = header.SHIP_TO_info2,
                SHIP_TO_info3 = header.SHIP_TO_info3,
                SHIP_TO_info4 = header.SHIP_TO_info4,
                materialNo = line.materialNo,
                materialName = line.materialName,
                ClientNo = header.ClientNo,
                ClientName = header.ClientName,
                INVOICE_NO = header.INVOICE_NO,
                BILL_TO_DATE = header.BILL_TO_DATE,
                BILL_TO_PO_REF = header.BILL_TO_PO_REF,
                BILL_TO_FOB = header.BILL_TO_FOB,
                materialType = header.materialType,
                materialModel = line.materialModel,
                materiaSpecs = line.materiaSpecs,
                materiaPowered = line.materiaPowered,
                materiaCust = line.materiaCust,
                qty = line.qty,
                price = origin,
                ext = line.ext,
                TOTAL = header.TOTAL,
                currency_unit = line.currency_unit ?? currency,
                Payment_ratio = header.Payment_ratio,
                Payment_ratio_Ext = header.Payment_ratio_Ext,
                balance_before_delivery = header.balance_before_delivery,
                payment_method = header.payment_method,
                email = header.email,
                SignDate = header.SignDate,
                Notes = line.Notes,
                Estimated_TimeofCompletion = header.Estimated_TimeofCompletion,
                var1 = header.var1,
                var2 = header.var2,
                var3 = header.var3,
                var4 = header.var4,
                var5 = header.var5,
                var6 = header.var6,
                var7 = line.var7,
                var8 = line.var8,
                var9 = origin.ToString("0.####"),
                var10 = header.var10,
                var11 = header.var11,
                var12 = header.var12,
                var13 = header.var13,
                var14 = header.var14,
                var15 = line.SourceInvoice,
                var16 = line.SourceGuid,
                ClientName_old = header.ClientName_old,
                percent = header.percent,
                Insurance_premium = header.Insurance_premium,
                Shipping_Fee = header.Shipping_Fee,
                CreateTime = createTime,
                UpdateTime = now,
                CreatePerson = createPerson,
                UpdatePerson = empNo,
                deleteSigh = "N"
            });
        }

        if (old.Count > 0)
            _db.CotractPis.RemoveRange(old);
        _db.CotractPis.AddRange(rows);
        await _db.SaveChangesAsync(ct);
        return (true, null, guid);
    }

    /// <summary>
    /// 复制一张客户 PI：内容一模一样，发票号尾号 +1，其余按新建逻辑落库（新 Guid、新创建人/时间）。
    /// 返回 (是否成功, 消息, 新单据 Guid)。
    /// </summary>
    public async Task<(bool Ok, string? Message, string? NewGuid)> CopyByGuidAsync(
        string? sourceGuid, string? empNo, CancellationToken ct = default)
    {
        empNo = (empNo ?? "").Trim();
        if (empNo.Length == 0)
            return (false, "无法获取当前登录工号，请重新登录后再复制", null);

        var rows = await GetByGuidAsync(sourceGuid, ct);
        if (rows.Count == 0)
            return (false, "源单据不存在或已被删除", null);

        var header = rows[0];
        var orderType = header.var6;

        // 发票号按新建 PI 的规则生成（当天日期 + 客户名，占用则 -1/-2），不沿用源单号
        var nextInvoice = await BuildInvoiceNoAsync(
            header.ClientNo, header.ClientName_old, orderType, excludeDocumentGuid: null, ct);

        // 清空只属于源单据的字段，header 其余字段原样保留（一模一样）
        header.Id = 0;
        header.DocumentGuid = null;
        header.INVOICE_NO = nextInvoice;
        header.var13 = null;   // 整单来源发票号
        header.var14 = null;   // 整单来源 Guid
        header.CreateTime = null;
        header.UpdateTime = null;
        header.CreatePerson = null;
        header.UpdatePerson = null;
        header.deleteSigh = "N";
        header.deleteTime = null;
        header.deletePerson = null;

        // 明细行：从源行还原，保留原始单价（var9）避免重算丢价
        var lines = rows.Select(x => new CotractPiLineDto
        {
            materiaCust = x.materiaCust,
            materialNo = x.materialNo,
            materialName = x.materialName,
            materialModel = x.materialModel,
            materiaSpecs = x.materiaSpecs,
            materiaPowered = x.materiaPowered,
            Notes = x.Notes,
            qty = x.qty,
            var7 = x.var7,
            currency_unit = x.currency_unit,
            price = x.price,
            origin_price = double.TryParse(x.var9, out var n) && n != 0 ? n : x.price,
            var8 = x.var8,
            ext = x.ext,
            SourceInvoice = null,
            SourceGuid = null
        }).ToList();

        var (ok, msg, newGuid) = await SaveAsync(header, lines, empNo, isCreate: true, ct);
        return (ok, msg, newGuid);
    }

    private static string? Validate(ZyqdCotractPiModel header, List<CotractPiLineDto> lines)
    {
        if (string.IsNullOrWhiteSpace(header.email))
            return "邮箱为必填项";
        if (string.IsNullOrWhiteSpace(header.BILL_TO_FOB))
            return "贸易方式为必填项";
        if (string.IsNullOrWhiteSpace(header.var3))
            return "付款条件为必填项";
        if (string.IsNullOrWhiteSpace(header.INVOICE_NO))
            return "请填写发票号";
        if (string.IsNullOrWhiteSpace(header.ClientNo))
            return "请填写付款客户编号";
        if (string.IsNullOrWhiteSpace(header.var6))
            return "请选择订单类型";
        if (lines.Count == 0)
            return "请至少添加一行产品";
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].qty <= 0)
                return $"第{i + 1}行数量不能小于等于0";
        }
        return null;
    }

    private static IQueryable<ZyqdCotractPiModel> ApplyFilter(IQueryable<ZyqdCotractPiModel> q, CotractPiQueryDto query)
    {
        q = q.Where(x => x.deleteSigh != "X"
                         && x.DocumentGuid != null
                         && x.DocumentGuid != "");

        var types = OrderTypes(query.DocumentType);
        if (types.Count > 0)
            q = q.Where(x => x.var6 != null && types.Contains(x.var6));

        if (!query.ViewAll)
        {
            var empNo = (query.ViewerEmpNo ?? "").Trim();
            if (empNo.Length == 0)
                return q.Where(x => false);
            q = q.Where(x => x.Person != null && x.Person == empNo);
        }

        var clientNo = CotractPiTypes.NormalizeClientNo(query.ClientNo);
        if (clientNo.Length > 0)
            q = q.Where(x => x.ClientNo != null && (x.ClientNo == clientNo || x.ClientNo.EndsWith(clientNo)));
        else if (query.RequireClientNo)
            return q.Where(x => false);

        // 多条件：逐条 AND 叠加；没有多条件时回退到老的单一条件口径
        if (query.Filters is { Count: > 0 })
        {
            foreach (var f in query.Filters)
                q = ApplyOneCondition(q, f.Column, (f.Keyword ?? "").Trim(), f.DateStart, f.DateEnd);
            return q;
        }

        return ApplyOneCondition(q, query.FilterColumn, (query.Keyword ?? "").Trim(), query.DateStart, query.DateEnd);
    }

    /// <summary>单个筛选条件：日期类字段按区间，其余按关键字包含。</summary>
    private static IQueryable<ZyqdCotractPiModel> ApplyOneCondition(
        IQueryable<ZyqdCotractPiModel> q, string? column, string keyword, DateTime? dateStart, DateTime? dateEnd)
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

        if (string.Equals(column, "日期", StringComparison.Ordinal))
        {
            // BILL_TO_DATE 存 yyyy-MM-dd，可用字符串比较
            if (dateStart is { } from)
            {
                var start = from.Date.ToString("yyyy-MM-dd");
                q = q.Where(x => x.BILL_TO_DATE != null && x.BILL_TO_DATE.CompareTo(start) >= 0);
            }

            if (dateEnd is { } to)
            {
                var end = to.Date.ToString("yyyy-MM-dd");
                q = q.Where(x => x.BILL_TO_DATE != null && x.BILL_TO_DATE.CompareTo(end) <= 0);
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
            "客户编号" or "ClientNo" => q.Where(x => x.ClientNo != null
                && (x.ClientNo.Contains(keyword) || x.ClientNo.EndsWith(keyword))),
            "客户名称" or "ClientName" => q.Where(x => x.ClientName != null && x.ClientName.Contains(keyword)),
            "订单类型" or "var6" => q.Where(x => x.var6 != null && x.var6.Contains(keyword)),
            "需求人" or "Person" => q.Where(x => x.Person != null && x.Person.Contains(keyword)),
            "发票号" or "INVOICE_NO" => q.Where(x => x.INVOICE_NO != null && x.INVOICE_NO.Contains(keyword)),
            "PO号" or "BILL_TO_PO_REF" => q.Where(x => x.BILL_TO_PO_REF != null && x.BILL_TO_PO_REF.Contains(keyword)),
            "修改人" or "UpdatePerson" => q.Where(x => x.UpdatePerson != null && x.UpdatePerson.Contains(keyword)),
            _ => q.Where(x =>
                (x.ClientName != null && x.ClientName.Contains(keyword))
                || (x.ClientNo != null && (x.ClientNo.Contains(keyword) || x.ClientNo.EndsWith(keyword))))
        };
    }

    private static IQueryable<ZyqdCotractPiModel> ApplySort(IQueryable<ZyqdCotractPiModel> q, CotractPiQueryDto query)
    {
        var desc = query.SortDescending;
        return query.SortLabel switch
        {
            "ClientNo" => desc ? q.OrderByDescending(x => x.ClientNo) : q.OrderBy(x => x.ClientNo),
            "ClientName" => desc ? q.OrderByDescending(x => x.ClientName) : q.OrderBy(x => x.ClientName),
            "var6" => desc ? q.OrderByDescending(x => x.var6) : q.OrderBy(x => x.var6),
            "Person" => desc ? q.OrderByDescending(x => x.Person) : q.OrderBy(x => x.Person),
            "INVOICE_NO" => desc ? q.OrderByDescending(x => x.INVOICE_NO) : q.OrderBy(x => x.INVOICE_NO),
            "BILL_TO_DATE" => desc ? q.OrderByDescending(x => x.BILL_TO_DATE) : q.OrderBy(x => x.BILL_TO_DATE),
            "CreateTime" => desc ? q.OrderByDescending(x => x.CreateTime) : q.OrderBy(x => x.CreateTime),
            "CreatePerson" => desc ? q.OrderByDescending(x => x.CreatePerson) : q.OrderBy(x => x.CreatePerson),
            "UpdateTime" => desc ? q.OrderByDescending(x => x.UpdateTime) : q.OrderBy(x => x.UpdateTime),
            "UpdatePerson" => desc ? q.OrderByDescending(x => x.UpdatePerson) : q.OrderBy(x => x.UpdatePerson),
            "BILL_TO_PO_REF" => desc ? q.OrderByDescending(x => x.BILL_TO_PO_REF) : q.OrderBy(x => x.BILL_TO_PO_REF),
            _ => desc ? q.OrderByDescending(x => x.CreateTime) : q.OrderBy(x => x.CreateTime)
        };
    }

    private async Task<bool> InvoiceNoTakenAsync(
        string? invoiceNo, string? orderType, string? excludeDocumentGuid, CancellationToken ct)
    {
        var no = (invoiceNo ?? "").Trim();
        if (no.Length == 0)
            return false;

        var skipGuid = (excludeDocumentGuid ?? "").Trim();
        var kind = CotractPiTypes.DocumentKind(orderType);
        var isCustoms = kind == "报关PI";
        var isCi = kind == "客户CI";
        var q = _db.CotractPis.AsNoTracking()
            .Where(x => x.deleteSigh != "X"
                        && x.INVOICE_NO == no
                        && (isCustoms
                            ? (x.var11 == "报关PI" || (x.var6 != null && x.var6.Contains("报关PI")))
                            : isCi
                                ? (x.var11 == "客户CI" || (x.var6 != null && x.var6.Contains("CI") && !x.var6.Contains("报关PI")))
                                : (x.var11 == "PI" || x.var11 == "客户PI"
                                   || ((x.var11 == null || x.var11 == "")
                                       && (x.var6 == null || (!x.var6.Contains("报关PI") && !x.var6.Contains("CI")))))));
        if (skipGuid.Length > 0)
            q = q.Where(x => x.DocumentGuid != skipGuid);
        return await q.AnyAsync(ct);
    }

    private static IReadOnlyList<string> OrderTypes(string? documentType)
    {
        var t = (documentType ?? "").Trim();
        if (t.Length == 0 || t == "客户PI")
            return CotractPiTypes.CustomerPi;
        if (t == "报关PI")
            return CotractPiTypes.CustomsPi;
        if (t == "客户CI")
            return CotractPiTypes.CustomerCi;
        if (CotractPiTypes.CustomerPi.Contains(t))
            return [t];
        if (CotractPiTypes.CustomsPi.Contains(t))
            return [t];
        if (CotractPiTypes.CustomerCi.Contains(t))
            return [t];
        return CotractPiTypes.CustomerPi;
    }
}
