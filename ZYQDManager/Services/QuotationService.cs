using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.DataModels.Quotation;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

public class QuotationService
{
    private readonly SqlServerDbContext _db;
    private readonly QuotationBaseService _base;

    public QuotationService(SqlServerDbContext db, QuotationBaseService quotationBase)
    {
        _db = db;
        _base = quotationBase;
    }

    /// <summary>
    /// 报价单分页查询。
    /// 可视范围：业务员只看自己做的（personId = 本人），研发经理等其它角色看全部，
    /// 规则集中在 <see cref="ProjectSpecialSettings.QuotationOwnerOnly"/>。
    /// </summary>
    public async Task<(List<QuotationListItemDto> Rows, int Total)> QueryPageAsync(
        QuotationQueryDto query, int skip, int take, CancellationToken ct = default,
        string? empNo = null, string? role = null)
    {
        if (take <= 0) take = 20;
        if (skip < 0) skip = 0;

        IQueryable<ZyqdQuotationMainModel> q = _db.QuotationMains.AsNoTracking()
            .Where(x => x.deleteSigh != "X");

        if (ProjectSpecialSettings.QuotationOwnerOnly(role))
        {
            var me = (empNo ?? "").Trim();
            q = me.Length == 0
                ? q.Where(x => false)
                : q.Where(x => x.personId == me);
        }

        // 多条件：逐条 AND 叠加；没有多条件时回退到老的单一条件口径
        if (query.Filters is { Count: > 0 })
        {
            foreach (var f in query.Filters)
            {
                var kw = (f.Keyword ?? "").Trim();
                if (kw.Length == 0) continue;
                q = ApplyKeyword(q, f.Column, kw);
            }
        }
        else
        {
            var kw = (query.Keyword ?? "").Trim();
            if (kw.Length > 0)
                q = ApplyKeyword(q, query.FilterColumn, kw);
        }

        if (query.DateStart is { } ds)
            q = q.Where(x => x.createTime == null || x.createTime >= ds.Date);
        if (query.DateEnd is { } de)
        {
            var end = de.Date.AddDays(1);
            q = q.Where(x => x.createTime == null || x.createTime < end);
        }

        var label = (query.SortLabel ?? "createTime").Trim();
        var desc = query.SortDescending;
        q = label switch
        {
            "Quota_No" => desc ? q.OrderByDescending(x => x.Quota_No) : q.OrderBy(x => x.Quota_No),
            "ClientCode" => desc ? q.OrderByDescending(x => x.ClientCode) : q.OrderBy(x => x.ClientCode),
            "ClientName" => desc ? q.OrderByDescending(x => x.ClientName) : q.OrderBy(x => x.ClientName),
            "DATE" => desc ? q.OrderByDescending(x => x.DATE) : q.OrderBy(x => x.DATE),
            "personId" => desc ? q.OrderByDescending(x => x.personId) : q.OrderBy(x => x.personId),
            _ => desc ? q.OrderByDescending(x => x.createTime) : q.OrderBy(x => x.createTime),
        };

        var total = await q.CountAsync(ct);
        var rows = await q.Skip(skip).Take(take)
            .Select(x => new QuotationListItemDto
            {
                Id = x.Id,
                Guid = x.guid,
                Quota_No = x.Quota_No,
                ClientCode = x.ClientCode,
                ClientName = x.ClientName,
                DATE = x.DATE,
                personId = x.personId,
                createTime = x.createTime,
                currencyUnit = x.currencyUnit,
                signature = x.signature,
            })
            .ToListAsync(ct);

        return (rows, total);
    }

    /// <summary>单个筛选条件：按字段做关键字包含。</summary>
    private static IQueryable<ZyqdQuotationMainModel> ApplyKeyword(
        IQueryable<ZyqdQuotationMainModel> q, string? filterColumn, string kw)
    {
        var col = (filterColumn ?? "Quota_No").Trim();
        return col switch
        {
            "ClientCode" => q.Where(x => x.ClientCode != null && x.ClientCode.Contains(kw)),
            "ClientName" => q.Where(x => x.ClientName != null && x.ClientName.Contains(kw)),
            "Attn" => q.Where(x => x.Attn != null && x.Attn.Contains(kw)),
            "personId" => q.Where(x => x.personId != null && x.personId.Contains(kw)),
            _ => q.Where(x => x.Quota_No != null && x.Quota_No.Contains(kw)),
        };
    }

    public async Task<QuotationDocumentDto?> GetAsync(string? guid, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0) return null;

        var main = await _db.QuotationMains.AsNoTracking()
            .FirstOrDefaultAsync(x => x.guid == guid && x.deleteSigh != "X", ct);
        if (main is null) return null;

        var details = await _db.QuotationDetails.AsNoTracking()
            .Where(x => x.main_guid == guid && x.deleteSigh != "X")
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToListAsync(ct);

        var doc = new QuotationDocumentDto { Main = main };
        foreach (var d in details)
        {
            var line = MapDetail(d);
            var b = d.BaseId is > 0
                ? await _base.GetAsync(d.ItemType, d.BaseId.Value, ct)
                : null;
            if (b is null && !string.IsNullOrWhiteSpace(d.Part_No))
                b = await _base.FindByPartNoAsync(d.ItemType, d.Part_No, ct);
            if (b is not null)
                line.ApplyBase(b);

            doc.Details.Add(line);
        }

        return doc;
    }

    public QuotationDocumentDto CreateBlank(string? empNo)
    {
        return new QuotationDocumentDto
        {
            Main = new ZyqdQuotationMainModel
            {
                guid = Guid.NewGuid().ToString("N"),
                DATE = DateTime.Now.ToString("yyyy-MM-dd"),
                personId = (empNo ?? "").Trim(),
                currencyUnit = "$",
                rate = "",
                createTime = DateTime.Now,
            },
            Details = [],
        };
    }

    public async Task<(bool Ok, string? Message, string Guid)> SaveAsync(
        QuotationDocumentDto doc,
        string? empNo,
        bool isCreate,
        CancellationToken ct = default)
    {
        if (doc.Main is null)
            return (false, "抬头为空", "");

        var main = doc.Main;
        var guid = (main.guid ?? "").Trim();
        if (guid.Length == 0)
            guid = Guid.NewGuid().ToString("N");
        main.guid = guid;

        var quotaNo = (main.Quota_No ?? "").Trim();
        if (quotaNo.Length == 0)
            return (false, "请填写报价单号 Quota_No", "");
        main.Quota_No = quotaNo;

        empNo = (empNo ?? "").Trim();

        if (string.IsNullOrWhiteSpace(main.currencyUnit))
            main.currencyUnit = "$";

        foreach (var line in doc.Details)
        {
            line.ItemType = QuotationBaseTypes.Normalize(line.ItemType);
            line.RecalcAmount();
        }

        var validLines = doc.Details
            .Where(x => !string.IsNullOrWhiteSpace(x.Part_No) || x.BaseId is > 0)
            .ToList();

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            ZyqdQuotationMainModel row;
            if (isCreate)
            {
                if (await _db.QuotationMains.AnyAsync(x => x.guid == guid, ct))
                    return (false, "单据编号冲突，请刷新后重试", "");

                row = new ZyqdQuotationMainModel
                {
                    guid = guid,
                    createTime = DateTime.Now,
                    deleteSigh = "N",
                };
                _db.QuotationMains.Add(row);
            }
            else
            {
                row = await _db.QuotationMains.FirstOrDefaultAsync(x => x.guid == guid && x.deleteSigh != "X", ct)
                      ?? throw new InvalidOperationException("报价单不存在");
            }

            CopyMain(main, row);

            // 归属（列表里的「创建人」）只在新建时落：新建 / 复制归当前登录人，
            // 之后被别人打开编辑不改写 —— 否则业务员会从自己的报价列表里丢掉这张单。
            if (isCreate)
            {
                if (empNo.Length > 0) row.personId = empNo;
            }
            else if (string.IsNullOrWhiteSpace(row.personId) && empNo.Length > 0)
            {
                row.personId = empNo;
            }

            if (isCreate && row.createTime is null)
                row.createTime = DateTime.Now;
            if (row.deleteSigh != "X")
                row.deleteSigh = "N";

            var old = await _db.QuotationDetails
                .Where(x => x.main_guid == guid && x.deleteSigh != "X")
                .ToListAsync(ct);
            var now = DateTime.Now;
            foreach (var d in old)
            {
                d.deleteSigh = "X";
                d.deleteTime = now;
                d.deletePerson = empNo;
            }

            var order = 0;
            foreach (var line in validLines)
            {
                order++;
                ClearUnusedTiers(line);
                line.RecalcAllAmounts();
                _db.QuotationDetails.Add(new ZyqdQuotationDetailModel
                {
                    main_guid = guid,
                    ItemType = QuotationBaseTypes.Normalize(line.ItemType),
                    BaseId = line.BaseId,
                    Part_No = (line.Part_No ?? "").Trim(),
                    Qty = line.Qty,
                    Price = line.Price,
                    Discount = line.Discount ?? 0m,
                    Amount = line.Amount,
                    Qty2 = line.TierCount >= 2 ? line.Qty2 : null,
                    Price2 = line.TierCount >= 2 ? line.Price2 : null,
                    Discount2 = line.TierCount >= 2 ? (line.Discount2 ?? 0m) : null,
                    Amount2 = line.TierCount >= 2 ? line.Amount2 : null,
                    Qty3 = line.TierCount >= 3 ? line.Qty3 : null,
                    Price3 = line.TierCount >= 3 ? line.Price3 : null,
                    Discount3 = line.TierCount >= 3 ? (line.Discount3 ?? 0m) : null,
                    Amount3 = line.TierCount >= 3 ? line.Amount3 : null,
                    Qty4 = line.TierCount >= 4 ? line.Qty4 : null,
                    Price4 = line.TierCount >= 4 ? line.Price4 : null,
                    Discount4 = line.TierCount >= 4 ? (line.Discount4 ?? 0m) : null,
                    Amount4 = line.TierCount >= 4 ? line.Amount4 : null,
                    Note = line.Note,
                    SortOrder = order,
                    createTime = DateTime.Now,
                    deleteSigh = "N",
                });
            }

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return (true, null, guid);
        }
        catch (Exception)
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<(bool Ok, string? Message)> DeleteAsync(
        string? guid, string? empNo = null, CancellationToken ct = default)
    {
        guid = (guid ?? "").Trim();
        if (guid.Length == 0)
            return (false, "参数无效");

        var main = await _db.QuotationMains.FirstOrDefaultAsync(x => x.guid == guid && x.deleteSigh != "X", ct);
        if (main is null)
            return (false, "记录不存在或已删除");

        var now = DateTime.Now;
        var person = (empNo ?? "").Trim();
        main.deleteSigh = "X";
        main.deleteTime = now;
        main.deletePerson = person;

        var details = await _db.QuotationDetails
            .Where(x => x.main_guid == guid && x.deleteSigh != "X")
            .ToListAsync(ct);
        foreach (var d in details)
        {
            d.deleteSigh = "X";
            d.deleteTime = now;
            d.deletePerson = person;
        }

        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<(bool Ok, string? Message)> DeleteManyAsync(
        IEnumerable<string> guids, string? empNo = null, CancellationToken ct = default)
    {
        var list = guids.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (list.Count == 0)
            return (false, "未选择记录");

        var fail = 0;
        foreach (var g in list)
        {
            var (ok, _) = await DeleteAsync(g, empNo, ct);
            if (!ok) fail++;
        }

        return fail == 0 ? (true, null) : (false, $"有 {fail} 条删除失败");
    }

    private static void CopyMain(ZyqdQuotationMainModel src, ZyqdQuotationMainModel dst)
    {
        dst.ClientCode = src.ClientCode;
        dst.ClientName = src.ClientName;
        dst.Address = src.Address;
        dst.Tel = src.Tel;
        dst.Mail = src.Mail;
        dst.Attn = src.Attn;
        dst.Delivery_Term = src.Delivery_Term;
        dst.Payment_Term = src.Payment_Term;
        dst.Quotation_validity = src.Quotation_validity;
        dst.Note = src.Note;
        dst.signature = src.signature;
        dst.signature_url = src.signature_url;
        dst.Quota_No = src.Quota_No;
        dst.DATE = src.DATE;
        dst.personId = src.personId;
        dst.rate = src.rate;
        dst.currencyUnit = src.currencyUnit;
    }

    private static void ClearUnusedTiers(QuotationDetailLineDto line)
    {
        var n = Math.Clamp(line.TierCount, 1, QuotationDetailLineDto.MaxTiers);
        line.TierCount = n;
        for (var t = n + 1; t <= QuotationDetailLineDto.MaxTiers; t++)
        {
            line.SetQty(t, null);
            line.SetPrice(t, null);
            line.SetDiscount(t, null);
            line.SetAmount(t, null);
        }
    }

    private static QuotationDetailLineDto MapDetail(ZyqdQuotationDetailModel d)
    {
        var line = new QuotationDetailLineDto
        {
            Id = d.Id,
            ItemType = QuotationBaseTypes.Normalize(d.ItemType),
            BaseId = d.BaseId,
            Part_No = d.Part_No,
            Qty = d.Qty,
            Price = d.Price,
            Discount = d.Discount,
            Amount = d.Amount,
            Qty2 = d.Qty2,
            Price2 = d.Price2,
            Discount2 = d.Discount2,
            Amount2 = d.Amount2,
            Qty3 = d.Qty3,
            Price3 = d.Price3,
            Discount3 = d.Discount3,
            Amount3 = d.Amount3,
            Qty4 = d.Qty4,
            Price4 = d.Price4,
            Discount4 = d.Discount4,
            Amount4 = d.Amount4,
            Note = d.Note,
            SortOrder = d.SortOrder,
        };
        line.SyncTierCountFromData();
        return line;
    }
}
