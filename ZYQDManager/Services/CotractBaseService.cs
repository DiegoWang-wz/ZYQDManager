using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using ClosedXML.Excel;
using ClosedXML.Excel.Drawings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

public class CotractBaseService
{
    private const string LegacyHttpClient = "LegacyFiles";
    public const string TemplateFileName = "遮阳基础数据导入模板.xlsx";

    private const int ColOuterBoxLogo = 1;
    private const int ColTuoMark = 2;
    private const int ColTuoMarkUrl = 3;
    private const int ColCountry = 4;
    private const int ColClientNo = 5;
    private const int ColClientName = 6;
    private const int ColMaterialNo = 7;
    private const int ColMaterialName = 8;
    private const int ColMaterialType = 9;
    private const int ColMaterialModel = 10;
    private const int ColSpecs = 11;
    private const int ColPowered = 12;
    private const int ColCust = 13;
    private const int ColNotes = 14;
    private const int ColQtyUnit = 15;
    private const int ColCurrency = 16;
    private const int ColPrice = 17;
    private const int ColPriceUnit = 18;
    private const int ColBoxLabel = 19;
    private const int ColBoxLabel2 = 20;
    private const int ColBoxLabelUrl = 21;
    private const int ColBoxLabelUrl2 = 22;
    private const int ColPoNo = 23;
    private const int ColNameplate = 24;
    private const int ColNameplateType = 25;
    private const int ColNameplate2 = 26;
    private const int ColNameplateType2 = 27;
    private const int ColSapNo = 28;
    private const int ColPacking = 29;
    private const int ColPackingUnit = 30;
    private const int ColCarton = 31;
    private const int ColPallet = 32;
    private const int ColPalletizing = 33;
    private const int ColPalletizingUnit = 34;
    private const int ColNetWeight = 35;
    private const int ColGrossWeight = 36;
    private const int ColManager = 37;

    private const string LegacyImgUploadPath = "/T_ZYQD_Cotract_Base/Add_Cotract_Base_img";

    private readonly SqlServerDbContext _db;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IWebHostEnvironment _env;
    private readonly string _imageBase;
    private readonly FileOperationService _fileOp;

    public CotractBaseService(
        SqlServerDbContext db,
        IHttpClientFactory httpFactory,
        IWebHostEnvironment env,
        IOptions<LegacyFilesOptions> legacyFiles,
        FileOperationService fileOp)
    {
        _db = db;
        _httpFactory = httpFactory;
        _env = env;
        _imageBase = legacyFiles.Value.ResolvedBaseUrl();
        _fileOp = fileOp;
    }

    public async Task<List<ZyqdCotractBaseModel>> QueryAsync(CotractBaseQueryDto query, CancellationToken ct = default)
        => await Sorted(BuildFiltered(query)).ToListAsync(ct);

    public async Task<(List<ZyqdCotractBaseModel> Rows, int Total)> QueryPageAsync(
        CotractBaseQueryDto query, int skip, int take, CancellationToken ct = default)
    {
        if (skip < 0) skip = 0;
        if (take <= 0) take = 20;

        var q = BuildFiltered(query);
        var total = await q.CountAsync(ct);
        var rows = await Sorted(q, query.SortLabel, query.SortDescending)
            .Skip(skip)
            .Take(take)
            .Select(x => new ZyqdCotractBaseModel
            {
                Id = x.Id,
                Customer_outer_box_logo = x.Customer_outer_box_logo,
                Tuo_Mark = x.Tuo_Mark,
                Tuo_Mark_url = x.Tuo_Mark_url,
                Customer_destination_country = x.Customer_destination_country,
                ClientNo = x.ClientNo,
                ClientName = x.ClientName,
                materialNo = x.materialNo,
                materialName = x.materialName,
                materialType = x.materialType,
                materialModel = x.materialModel,
                materiaSpecs = x.materiaSpecs,
                materiaPowered = x.materiaPowered,
                materiaCust = x.materiaCust,
                Notes = x.Notes,
                Quantity_unit = x.Quantity_unit,
                currency_unit = x.currency_unit,
                price = x.price,
                price_unit = x.price_unit,
                Box_label = x.Box_label,
                Box_label_url = x.Box_label_url,
                Box_label2 = x.Box_label2,
                Box_label_url2 = x.Box_label_url2,
                Client_poNo = x.Client_poNo,
                nameplate_url = x.nameplate_url,
                nameplate_type = x.nameplate_type,
                nameplate_url2 = x.nameplate_url2,
                nameplate_type2 = x.nameplate_type2,
                SAP_order_NO = x.SAP_order_NO,
                Packing_method = x.Packing_method,
                Packing_method_unit = x.Packing_method_unit,
                Carton_Size = x.Carton_Size,
                Pallet_Size = x.Pallet_Size,
                palletizing_method = x.palletizing_method,
                palletizing_method_unit = x.palletizing_method_unit,
                Net_weight = x.Net_weight,
                gross_weight = x.gross_weight,
                Customer_Manager = x.Customer_Manager,
                CreatePerson = x.CreatePerson,
                CreateTime = x.CreateTime,
                UpdatePerson = x.UpdatePerson,
                UpdateTime = x.UpdateTime
            })
            .ToListAsync(ct);
        return (rows, total);
    }

    public Task<int> CountAllAsync(CancellationToken ct = default)
        => Alive(_db.CotractBases.AsNoTracking()).CountAsync(ct);

    public Task<ZyqdCotractBaseModel?> GetAsync(int id, CancellationToken ct = default)
        => _db.CotractBases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

    private static string? CleanImageUrl(string? url)
        => LegacyFileUrl.IsBlankOrPlaceholder(url) ? null : url;

    private sealed record PackingBasicData(
        int Id,
        string? MaterialName,
        string? MaterialType,
        string? MaterialModel,
        string? MateriaSpecs,
        string? MateriaPowered,
        string? MateriaColor,
        string? MateriaCust,
        double Price,
        string? CurrencyUnit,
        string? CustomerOuterBoxLogo,
        string? TuoMark,
        string? TuoMarkUrl,
        string? BoxLabel,
        string? BoxLabelUrl,
        string? BoxLabel2,
        string? BoxLabelUrl2,
        string? NameplateUrl1,
        string? NameplateType1,
        string? NameplateUrl2,
        string? NameplateType2,
        string? PackingMethod,
        string? PackingMethodUnit,
        string? CartonSize,
        double NetWeight,
        double GrossWeight,
        string? PalletSize,
        string? PalletizingMethod,
        string? PalletizingMethodUnit,
        string? Notes);

    private static string PackingBasicDataKey(string? clientNo, string? materialNo)
    {
        var client = CotractPiTypes.NormalizeClientNo(clientNo);
        var mat = (materialNo ?? "").Trim();
        return client.Length == 0 || mat.Length == 0 ? "" : client + "\u001f" + mat;
    }

    private async Task<Dictionary<string, PackingBasicData>> LoadPackingBasicDataAsync(
        IEnumerable<string?> clientNos, IEnumerable<string?> materialNos, CancellationToken ct, bool domestic)
    {
        var clients = clientNos
            .Select(CotractPiTypes.NormalizeClientNo)
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var mats = materialNos
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (clients.Count == 0 || mats.Count == 0)
            return [];

        // 客户别名解析：当前客户号 -> 主客户号（没有别名映射则等于自身）
        var aliasMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in clients)
            aliasMap[c] = c;

        var aliases = await _db.ClientAliases.AsNoTracking()
            .Where(a => a.ClientNo != null && a.MasterClientNo != null
                        && (a.deleteSigh == null || a.deleteSigh != "X")
                        && clients.Contains(a.ClientNo))
            .Select(a => new { a.ClientNo, a.MasterClientNo })
            .ToListAsync(ct);

        foreach (var a in aliases)
        {
            var key = (a.ClientNo ?? "").Trim();
            var master = (a.MasterClientNo ?? "").Trim();
            if (key.Length == 0 || master.Length == 0) continue;
            aliasMap[key] = master;
        }

        // 查基础资料时，用「原客户号 + 主客户号」的并集，保证别名和主客户的都能查到
        var allClientNos = aliasMap.Values
            .Concat(clients)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var queried = Alive(_db.CotractBases.AsNoTracking())
            .Where(x => x.ClientNo != null && x.materialNo != null
                        && allClientNos.Contains(x.ClientNo) && mats.Contains(x.materialNo));
        // 内外销隔离：内销只认同“客户目的国=中国 且 币种=CNY/RMB”的基础数据；外销只认其余。
        queried = domestic ? ApplyDomesticBaseScope(queried) : ApplyExternalBaseScope(queried);

        var rows = await queried
            .Select(x => new
            {
                x.Id,
                x.ClientNo,
                x.materialNo,
                x.materialName,
                x.materialType,
                x.materiaCust,
                x.materiaSpecs,
                x.materiaPowered,
                x.materiaColor,
                x.price,
                x.currency_unit,
                x.Customer_outer_box_logo,
                x.Tuo_Mark,
                x.Tuo_Mark_url,
                x.Box_label,
                x.Box_label_url,
                x.Box_label2,
                x.Box_label_url2,
                x.nameplate_url,
                x.nameplate_type,
                x.nameplate_url2,
                x.nameplate_type2,
                x.Packing_method,
                x.Packing_method_unit,
                x.Carton_Size,
                x.Net_weight,
                x.gross_weight,
                x.Pallet_Size,
                x.palletizing_method,
                x.palletizing_method_unit,
                x.Notes
            })
            .ToListAsync(ct);

        // 先按「基础资料的 ClientNo」建索引
        var byClientMat = new Dictionary<string, PackingBasicData>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            var key = PackingBasicDataKey(r.ClientNo, r.materialNo);
            if (key.Length == 0 || byClientMat.ContainsKey(key)) continue;
            byClientMat[key] = new PackingBasicData(
                r.Id,
                r.materialName,
                r.materialType,
                r.materiaCust,
                r.materiaSpecs,
                r.materiaPowered,
                r.materiaColor,
                r.materiaCust,
                r.price,
                r.currency_unit,
                r.Customer_outer_box_logo,
                r.Tuo_Mark,
                r.Tuo_Mark_url,
                r.Box_label,
                r.Box_label_url,
                r.Box_label2,
                r.Box_label_url2,
                r.nameplate_url,
                r.nameplate_type,
                r.nameplate_url2,
                r.nameplate_type2,
                r.Packing_method,
                r.Packing_method_unit,
                r.Carton_Size,
                r.Net_weight,
                r.gross_weight,
                r.Pallet_Size,
                r.palletizing_method,
                r.palletizing_method_unit,
                r.Notes);
        }

        // 最终 map：用原始传入的 clientNo 作为 key
        // 匹配优先级：原客户号自身命中 -> 用主客户号命中
        var map = new Dictionary<string, PackingBasicData>(StringComparer.OrdinalIgnoreCase);
        foreach (var client in clients)
        {
            var master = aliasMap.GetValueOrDefault(client, client);
            foreach (var mat in mats)
            {
                var origKey = PackingBasicDataKey(client, mat);
                // 优先用原客户号匹配
                if (byClientMat.TryGetValue(origKey, out var data))
                {
                    map[origKey] = data;
                    continue;
                }
                // 原客户号没有，再尝试主客户号
                if (!string.Equals(client, master, StringComparison.OrdinalIgnoreCase))
                {
                    var masterKey = PackingBasicDataKey(master, mat);
                    if (byClientMat.TryGetValue(masterKey, out var masterData))
                        map[origKey] = masterData;
                }
            }
        }
        return map;
    }

    /// <summary>
    /// 按客户编号 + 物料号，把合同基础当前数据同步到装箱明细。
    /// 只覆盖从基础数据带出且界面不可编辑的字段；客户 PO、SAP 订单、托盘字段、尾托字段等用户填写项不覆盖。
    /// 合同基础查不到对应行时保留装箱明细原值，避免老数据丢图。
    /// </summary>
    public async Task ApplyPackingBasicDataAsync(
        string? clientNo, IList<CustomsAndPackingLineDto> lines,
        CancellationToken ct = default, bool domestic = false)
    {
        if (lines.Count == 0) return;
        var map = await LoadPackingBasicDataAsync(
            lines.Select(_ => clientNo), lines.Select(x => x.materialNo), ct, domestic);
        foreach (var line in lines)
        {
            if (map.TryGetValue(PackingBasicDataKey(clientNo, line.materialNo), out var data))
                ApplyBasicData(line, data, domestic);
        }
    }

    /// <summary>导出前用同一批只读字段刷新数据库里的装箱明细。</summary>
    public async Task ApplyPackingBasicDataAsync(
        IList<ZyqdCustomsAndPackingModel> rows, CancellationToken ct = default, bool domestic = false)
    {
        if (rows.Count == 0) return;
        var map = await LoadPackingBasicDataAsync(
            rows.Select(x => x.ClientNo), rows.Select(x => x.materialNo), ct, domestic);
        foreach (var row in rows)
        {
            if (map.TryGetValue(PackingBasicDataKey(row.ClientNo, row.materialNo), out var data))
                ApplyBasicData(row, data, domestic);
        }
    }

    private static void ApplyBasicData(CustomsAndPackingLineDto line, PackingBasicData data, bool domestic)
    {
        line.BaseId = data.Id;
        line.materialName = data.MaterialName;
        line.materialType = data.MaterialType;
        line.materialModel = data.MaterialModel;
        line.materiaSpecs = data.MateriaSpecs;
        line.materiaPowered = data.MateriaPowered;
        line.materiaColor = data.MateriaColor;
        line.materiaCust = data.MateriaCust;
        line.price = data.Price;
        line.currency_unit = data.CurrencyUnit;
        line.Customer_outer_box_logo = CleanImageUrl(data.CustomerOuterBoxLogo);
        line.Tuo_Mark = data.TuoMark;
        line.Tuo_Mark_url = CleanImageUrl(data.TuoMarkUrl);
        line.Box_label = data.BoxLabel;
        line.Box_label_url = CleanImageUrl(data.BoxLabelUrl);
        line.Box_label2 = data.BoxLabel2;
        line.Box_label_url2 = CleanImageUrl(data.BoxLabelUrl2);
        line.nameplate_url = CleanImageUrl(data.NameplateUrl1);
        line.nameplate_type = line.nameplate_url is null ? null : NameplateTypes.Normalize(data.NameplateType1);
        line.nameplate_url2 = CleanImageUrl(data.NameplateUrl2);
        line.nameplate_type2 = line.nameplate_url2 is null ? null : NameplateTypes.Normalize(data.NameplateType2);
        line.Packing_method = data.PackingMethod;
        line.Packing_method_unit = data.PackingMethodUnit;
        line.Carton_Size = data.CartonSize;
        line.Net_weight = data.NetWeight;
        line.gross_weight = data.GrossWeight;
        // 内销不涉及托盘：清空托盘字段，不做托盘计算；外销保留用户手填值不覆盖
        if (domestic)
        {
            line.Pallet_Size = null;
            line.palletizing_method = null;
            line.palletizing_method_unit = null;
            line.Remark = data.Notes;
        }
    }

    private static void ApplyBasicData(ZyqdCustomsAndPackingModel row, PackingBasicData data, bool domestic)
    {
        row.materialName = data.MaterialName;
        row.materialType = data.MaterialType;
        row.materialModel = data.MaterialModel;
        row.materiaSpecs = data.MateriaSpecs;
        row.materiaPowered = data.MateriaPowered;
        row.materiaColor = data.MateriaColor;
        row.materiaCust = data.MateriaCust;
        row.price = data.Price;
        row.currency_unit = data.CurrencyUnit;
        row.Customer_outer_box_logo = CleanImageUrl(data.CustomerOuterBoxLogo);
        row.Tuo_Mark = data.TuoMark;
        row.Tuo_Mark_url = CleanImageUrl(data.TuoMarkUrl);
        row.Box_label = data.BoxLabel;
        row.Box_label_url = CleanImageUrl(data.BoxLabelUrl);
        row.Box_label2 = data.BoxLabel2;
        row.Box_label_url2 = CleanImageUrl(data.BoxLabelUrl2);
        row.nameplate_url = CleanImageUrl(data.NameplateUrl1);
        row.nameplate_url2 = CleanImageUrl(data.NameplateUrl2);
        row.Packing_method = data.PackingMethod;
        row.Packing_method_unit = data.PackingMethodUnit;
        row.Carton_Size = data.CartonSize;
        row.Net_weight = data.NetWeight;
        row.gross_weight = data.GrossWeight;
        // 内销不涉及托盘：清空托盘字段，不做托盘计算；外销保留用户手填值不覆盖
        if (domestic)
        {
            row.Pallet_Size = null;
            row.palletizing_method = null;
            row.palletizing_method_unit = null;
            row.Remark = data.Notes;
        }
    }

    /// <summary>按客户编号 + 物料号，仅同步铭牌图片和类型（兼容旧调用）。</summary>
    public async Task ApplyNameplateTypesAsync(
        string? clientNo, IList<CustomsAndPackingLineDto> lines, CancellationToken ct = default)
    {
        if (lines.Count == 0) return;
        var map = await LoadPackingBasicDataAsync(
            lines.Select(_ => clientNo), lines.Select(x => x.materialNo), ct, domestic: false);
        foreach (var line in lines)
        {
            if (!map.TryGetValue(PackingBasicDataKey(clientNo, line.materialNo), out var data)) continue;
            line.nameplate_url = CleanImageUrl(data.NameplateUrl1);
            line.nameplate_type = line.nameplate_url is null ? null : NameplateTypes.Normalize(data.NameplateType1);
            line.nameplate_url2 = CleanImageUrl(data.NameplateUrl2);
            line.nameplate_type2 = line.nameplate_url2 is null ? null : NameplateTypes.Normalize(data.NameplateType2);
        }
    }

    public async Task<List<ZyqdCotractBaseModel>> ListByClientNoAsync(string? clientNo, CancellationToken ct = default)
        => await ListByClientNoCoreAsync(clientNo, onlyCnyRmb: false, ct);

    /// <summary>
    /// 内销专用：合同基础数据只取内销口径的物料——客户目的国为中国，且币种为 CNY / RMB。
    /// 与外销（客户PI）按币种区分内外销的口径互补。
    /// </summary>
    public async Task<List<ZyqdCotractBaseModel>> ListDomesticByClientNoAsync(string? clientNo, CancellationToken ct = default)
        => await ListByClientNoCoreAsync(clientNo, onlyCnyRmb: true, ct);

    private async Task<List<ZyqdCotractBaseModel>> ListByClientNoCoreAsync(
        string? clientNo, bool onlyCnyRmb, CancellationToken ct)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        if (clientNo.Length == 0)
            return [];

        var query = Alive(_db.CotractBases.AsNoTracking())
            .Where(x => x.ClientNo == clientNo)
            .Where(x => (x.materialNo != null && x.materialNo != "")
                        || (x.materialModel != null && x.materialModel != "")
                        || (x.materiaCust != null && x.materiaCust != ""));

        if (onlyCnyRmb)
            query = ApplyDomesticBaseScope(query);
        else
            query = ApplyExternalBaseScope(query);

        return await query
            .OrderBy(x => x.materialNo)
            .Select(x => new ZyqdCotractBaseModel
            {
                Id = x.Id,
                ClientNo = x.ClientNo,
                ClientName = x.ClientName,
                materialNo = x.materialNo,
                materialName = x.materialName,
                materialType = x.materialType,
                materialModel = x.materialModel,
                materiaSpecs = x.materiaSpecs,
                materiaPowered = x.materiaPowered,
                materiaCust = x.materiaCust,
                Notes = x.Notes,
                Quantity_unit = x.Quantity_unit,
                currency_unit = x.currency_unit,
                price = x.price,
                price_unit = x.price_unit
            })
            .ToListAsync(ct);
    }

    /// <summary>
    /// 按客户号取合同基础表里登记的目的国（中文口径），供装箱单表头带出使用。
    /// 同一客户可能有多条基础数据，取最近一条非空的目的国。
    /// </summary>
    public async Task<string?> FirstDestinationCountryAsync(string? clientNo, CancellationToken ct = default)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        if (clientNo.Length == 0) return null;

        return await Alive(_db.CotractBases.AsNoTracking())
            .Where(x => x.ClientNo == clientNo
                        && x.Customer_destination_country != null
                        && x.Customer_destination_country != "")
            .OrderByDescending(x => x.Id)
            .Select(x => x.Customer_destination_country)
            .FirstOrDefaultAsync(ct);
    }

    public bool CanAccess(ZyqdCotractBaseModel row, CotractBaseQueryDto query)
    {
        if (query.ViewAllCustomers) return true;

        var empNo = (query.ViewerEmpNo ?? "").Trim();
        if (empNo.Length > 0
            && CustomerManagerText.ContainsEmpNo(row.Customer_Manager, empNo))
            return true;

        var clientNo = (row.ClientNo ?? "").Trim();
        if (clientNo.Length == 0) return false;

        return query.AssignedCustomerCodes.Any(x =>
            string.Equals((x ?? "").Trim(), clientNo, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<(bool Ok, string? Message, int Id)> SaveAsync(ZyqdCotractBaseModel model, string? empNo, bool isCreate, CancellationToken ct = default)
    {
        Normalize(model);
        var err = Validate(model);
        if (err is not null)
            return (false, err, model.Id);

        var dup = await ExistsSameClientMaterialAsync(model, ct);
        if (dup)
            return (false, $"客户编号 {model.ClientNo}、物料编号 {model.materialNo} 已存在，不能重复创建", model.Id);

        var actor = (empNo ?? "").Trim();
        var now = DateTime.Now;
        if (isCreate)
        {
            if (actor.Length == 0)
                return (false, "无法获取当前登录工号，请重新登录后再保存", model.Id);

            model.Id = 0;
            model.CreateTime = now;
            model.CreatePerson = actor;
            model.UpdateTime = now;
            model.UpdatePerson = actor;
            model.deleteSigh ??= "";
            _db.CotractBases.Add(model);
        }
        else
        {
            var dbRow = await _db.CotractBases.FirstOrDefaultAsync(
                x => x.Id == model.Id && (x.deleteSigh == null || x.deleteSigh != "X"), ct);
            if (dbRow is null)
                return (false, "记录不存在", model.Id);

            CopyFields(model, dbRow);
            dbRow.UpdateTime = now;
            if (actor.Length > 0)
                dbRow.UpdatePerson = actor;
        }

        await _db.SaveChangesAsync(ct);
        return (true, null, model.Id);
    }

    public async Task<(bool Ok, string? Message)> DeleteAsync(
        int id, string? empNo = null, CancellationToken ct = default)
    {
        var row = await _db.CotractBases.FirstOrDefaultAsync(
            x => x.Id == id && (x.deleteSigh == null || x.deleteSigh != "X"), ct);
        if (row is null)
            return (false, "记录不存在或已删除");

        var now = DateTime.Now;
        var person = (empNo ?? "").Trim();
        row.deleteSigh = "X";
        row.deleteTime = now;
        row.deletePerson = person;
        row.UpdateTime = now;
        if (person.Length > 0)
            row.UpdatePerson = person;

        await _db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<byte[]> ExportAsync(
        CotractBaseQueryDto query,
        string imageBase,
        IReadOnlyCollection<int>? selectedIds = null,
        Func<CotractBaseExportProgress, Task>? onProgress = null,
        CancellationToken ct = default)
    {
        var q = BuildFiltered(query);
        if (selectedIds is { Count: > 0 })
        {
            var ids = selectedIds.Distinct().ToList();
            q = q.Where(x => ids.Contains(x.Id));
        }

        var rows = await Sorted(q, query.SortLabel, query.SortDescending).ToListAsync(ct);
        if (rows.Count == 0)
            return [];

        if (onProgress != null)
        {
            await onProgress(new CotractBaseExportProgress
            {
                Done = 0,
                Total = rows.Count
            });
        }

        var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var http = _httpFactory.CreateClient(LegacyHttpClient);
        using var gate = new SemaphoreSlim(6);
        var templateBytes = await LoadTemplateBytesAsync(ct);

        using var input = new MemoryStream(templateBytes);
        using var wb = new XLWorkbook(input);
        var ws = wb.Worksheets.First();
        const int dataStartRow = 2;
        if (rows.Count > 1)
            ws.Row(dataStartRow).InsertRowsBelow(rows.Count - 1);

        var pending = new List<PendingPicture>();
        for (var i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            await EnsureRowImagesAsync(http, gate, row, imageBase, images, ct);
            FillTemplateRow(ws, dataStartRow + i, row, imageBase, images, pending);
            if (onProgress != null)
            {
                await onProgress(new CotractBaseExportProgress
                {
                    Done = i + 1,
                    Total = rows.Count,
                    ClientNo = row.ClientNo ?? "",
                    ClientName = row.ClientName ?? "",
                    MaterialNo = row.materialNo ?? "",
                    MaterialName = row.materialName ?? ""
                });
            }
        }

        PlacePendingPictures(ws, pending);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public Task<byte[]> GetTemplateBytesAsync(CancellationToken ct = default)
        => LoadTemplateBytesAsync(ct);

    public async Task<CotractBaseImportResult> ImportAsync(
        Stream excelStream,
        string? empNo,
        CotractBaseQueryDto scope,
        CancellationToken ct = default)
    {
        if (excelStream.CanSeek)
            excelStream.Position = 0;

        string? savePath = null;
        try
        {
            savePath = await SaveImportToShareAsync(excelStream, ct);

            // 解密服务按路径原地解密：失败时文件仍是加密态，直接给出服务原文比后面报「不是标准 xlsx」更好排查
            var decode = await _fileOp.DecodeFileAsync(savePath, ct);
            if (!decode.Success)
                return FailImport("解密失败：" + decode.Message + "（文件：" + savePath + "）");

            var bytes = await File.ReadAllBytesAsync(savePath, ct);
            await _fileOp.EncodeFileAsync(savePath, ct);

            var headerCheck = DiagnoseExcelBytes(bytes);
            if (headerCheck is not null)
                return FailImport(headerCheck);

            return await ImportWorkbookAsync(bytes, empNo, scope, ct);
        }
        catch (Exception ex)
        {
            return FailImport("导入失败：" + FlattenException(ex));
        }
    }

    private async Task<CotractBaseImportResult> ImportWorkbookAsync(
        byte[] bytes,
        string? empNo,
        CotractBaseQueryDto scope,
        CancellationToken ct)
    {
        var actor = (empNo ?? "").Trim();
        if (actor.Length == 0)
            return FailImport("无法获取当前登录工号，请重新登录后再导入");

        XLWorkbook wb;
        try
        {
            wb = new XLWorkbook(new MemoryStream(bytes));
        }
        catch (Exception ex)
        {
            // Excel/WPS 里图片对象名称可能为空、含 :\/?*[] 或超过 31 字符，ClosedXML 加载时直接抛异常；
            // 文件本身没坏，把名称改合法后重开一次即可（不依赖具体报错文案）
            var repaired = TryRepairPictureNames(bytes);
            if (repaired is null)
                return FailImport(FormatExcelOpenError(ex));

            try
            {
                wb = new XLWorkbook(new MemoryStream(repaired));
            }
            catch (Exception retry)
            {
                return FailImport(FormatExcelOpenError(retry));
            }
        }

        using (wb)
        {
            var ws = wb.Worksheets.FirstOrDefault();
            if (ws is null)
                return FailImport("工作簿中没有工作表");

            var pictures = IndexPictures(ws);
            var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
            foreach (var key in pictures.Keys)
                lastRow = Math.Max(lastRow, key.Row);

            if (lastRow < 2)
                return FailImport("没有可导入的数据");

            var byKey = new Dictionary<string, ZyqdCotractBaseModel>(StringComparer.OrdinalIgnoreCase);
            for (var excelRow = 2; excelRow <= lastRow; excelRow++)
            {
                if (IsImportRowEmpty(ws, excelRow, pictures))
                    continue;

                var parsed = await ParseImportRowAsync(ws, excelRow, pictures, ct);
                if (!parsed.Ok)
                    return FailImport(parsed.Error ?? $"第{excelRow}行解析失败");

                var model = parsed.Row!;
                Normalize(model);

                if (string.IsNullOrWhiteSpace(model.ClientNo) || string.IsNullOrWhiteSpace(model.materialNo))
                    return FailImport($"第{excelRow}行，客户编号,物料编号不可为空请检查");

                if (!CanAccess(model, scope))
                    return FailImport($"第{excelRow}行，无权导入客户 {model.ClientNo}");

                var err = Validate(model);
                if (err is not null)
                    return FailImport($"第{excelRow}行，{err}");

                // 文件内同一客户+物料重复时，后面的行覆盖前面的行
                var key = ImportKey(model.ClientNo, model.materialNo);
                byKey[key] = model;
            }

            var rows = byKey.Values.ToList();
            if (rows.Count == 0)
                return FailImport("没有可导入的数据");

            var clientNos = rows.Select(x => x.ClientNo!.ToLower()).Distinct().ToList();
            var materialNos = rows.Select(x => x.materialNo!.ToLower()).Distinct().ToList();
            var candidates = await Alive(_db.CotractBases)
                .Where(x => x.ClientNo != null && x.materialNo != null
                            && clientNos.Contains(x.ClientNo.ToLower())
                            && materialNos.Contains(x.materialNo.ToLower()))
                .OrderBy(x => x.Id)
                .ToListAsync(ct);

            var existingByKey = new Dictionary<string, ZyqdCotractBaseModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in candidates)
            {
                var key = ImportKey(item.ClientNo, item.materialNo);
                if (byKey.ContainsKey(key))
                    existingByKey.TryAdd(key, item);
            }

            var now = DateTime.Now;
            var inserted = 0;
            var replaced = 0;
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            try
            {
                foreach (var row in rows)
                {
                    var key = ImportKey(row.ClientNo, row.materialNo);
                    if (existingByKey.TryGetValue(key, out var dbRow))
                    {
                        CopyImportedFields(row, dbRow);
                        dbRow.UpdateTime = now;
                        dbRow.UpdatePerson = actor;
                        replaced++;
                        continue;
                    }

                    row.Id = 0;
                    row.CreateTime = now;
                    row.CreatePerson = actor;
                    row.UpdateTime = now;
                    row.UpdatePerson = actor;
                    row.deleteSigh ??= "";
                    _db.CotractBases.Add(row);
                    inserted++;
                }

                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }

            var message = replaced > 0
                ? $"成功导入 {rows.Count} 条（新增 {inserted} 条，覆盖 {replaced} 条）"
                : $"成功导入 {inserted} 条";
            return new CotractBaseImportResult
            {
                Ok = true,
                Imported = inserted,
                Replaced = replaced,
                Message = message
            };
        }
    }

    private static CotractBaseImportResult FailImport(string message)
        => new() { Ok = false, Message = message };

    private static string FlattenException(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (string.IsNullOrWhiteSpace(e.Message))
                continue;
            if (parts.Count == 0 || parts[^1] != e.Message)
                parts.Add(e.Message);
        }
        return parts.Count == 0 ? ex.ToString() : string.Join(" → ", parts);
    }

    /// <summary>根据文件头判断是否为可用的 xlsx；返回 null 表示通过。</summary>
    private static string? DiagnoseExcelBytes(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 4)
            return "导入失败：文件为空或过小，不是有效的 Excel。请重新「下载模板」填写后上传 .xlsx。";

        // ZIP / OOXML (.xlsx)
        if (bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
            return null;

        // OLE Compound (.xls)
        if (bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0)
            return "导入失败：检测到旧版 .xls 格式。本系统只支持 .xlsx，请用 Excel「另存为 → Excel 工作簿 (*.xlsx)」，或直接使用页面「下载模板」。";

        // HTML / 网页另存
        if (bytes[0] == (byte)'<' || (bytes.Length > 14 &&
            System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(64, bytes.Length))
                .Contains("<html", StringComparison.OrdinalIgnoreCase)))
            return "导入失败：文件内容像是网页/HTML，不是 Excel。请勿把网页另存为 .xlsx，请用「下载模板」填写后上传。";

        // CSV / 纯文本（常见可打印 ASCII）
        if (bytes[0] is >= 0x20 and <= 0x7E)
            return "导入失败：文件看起来像 CSV/文本，不是 xlsx。请用 Excel 打开后「另存为 .xlsx」，或使用「下载模板」。";

        return "导入失败：文件头不是标准 xlsx（ZIP）。可能仍被公司加密、文件损坏，或扩展名被改成 .xlsx。请重新「下载模板」填写后上传；若仍失败，请确认解密服务正常。";
    }

    private static string FormatExcelOpenError(Exception ex)
    {
        var detail = FlattenException(ex);
        var tip = detail.Contains("corrupted", StringComparison.OrdinalIgnoreCase)
                  || detail.Contains("corrupt", StringComparison.OrdinalIgnoreCase)
            ? "文件内容损坏或格式不对（常见：xls 改后缀、加密未解开、用 WPS/网页另存异常）。"
            : detail.Contains("password", StringComparison.OrdinalIgnoreCase)
                ? "文件可能带密码保护，请先取消密码后再上传。"
                : detail.Contains("picture name", StringComparison.OrdinalIgnoreCase)
                    ? "表格里的图片对象名称不合规（超过 31 个字符，或含 :\\/?*[] 之类字符），自动修正后仍然打不开。请把这些图片删掉重新插入一次再上传。"
                    : "Excel 引擎无法解析该文件。";

        return "无法打开 Excel。\n"
               + "具体原因：" + tip + "\n"
               + "技术详情：" + detail + "\n"
               + "处理建议：请先点「下载模板」，用 Excel 填写后直接上传 .xlsx（不要改成 xls，也不要只改后缀）。";
    }

    /// <summary>
    /// 修掉 xlsx 里不合规的图片对象名称（去非法字符、空名补默认名、截到 31 字符、同表重名加后缀），
    /// 图片本身、锚点位置和图片流都不动。没有需要修的返回 null。
    /// </summary>
    private static byte[]? TryRepairPictureNames(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 4)
            return null;

        try
        {
            using var buffer = new MemoryStream();
            buffer.Write(bytes, 0, bytes.Length);
            buffer.Position = 0;

            var repaired = 0;
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
            {
                var targets = zip.Entries
                    .Where(e => e.FullName.StartsWith("xl/drawings/", StringComparison.OrdinalIgnoreCase)
                                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.FullName)
                    .ToList();

                foreach (var path in targets)
                {
                    var entry = zip.GetEntry(path);
                    if (entry is null)
                        continue;

                    XDocument doc;
                    using (var read = entry.Open())
                        doc = XDocument.Load(read);

                    var seq = 0;
                    var changed = 0;
                    var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var node in doc.Descendants().Where(x => x.Name.LocalName == "cNvPr"))
                    {
                        seq++;
                        var attr = node.Attribute("name");
                        var raw = attr?.Value ?? "";
                        var safe = MakeUniquePictureName(used, NormalizePictureName(raw, seq));
                        if (string.Equals(safe, raw, StringComparison.Ordinal))
                            continue;

                        if (attr is null)
                            node.SetAttributeValue("name", safe);
                        else
                            attr.Value = safe;
                        changed++;
                    }

                    if (changed == 0)
                        continue;

                    repaired += changed;
                    entry.Delete();
                    var replaced = zip.CreateEntry(path, CompressionLevel.Optimal);
                    using var write = replaced.Open();
                    doc.Save(write, System.Xml.Linq.SaveOptions.DisableFormatting);
                }
            }

            return repaired == 0 ? null : buffer.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizePictureName(string? raw, int seq)
    {
        const string invalidChars = @":\/?*[]";
        var name = (raw ?? "").Trim();
        if (name.Length > 0)
            name = new string(name.Where(c => !invalidChars.Contains(c)).ToArray()).Trim();

        if (name.Length == 0)
            name = "Picture " + seq;
        if (name.Length > 31)
            name = name[..31];

        return name;
    }

    /// <summary>同一 drawing 内名称必须唯一，重名时追加 _2、_3…（总长不超过 31）。</summary>
    private static string MakeUniquePictureName(HashSet<string> used, string name)
    {
        if (used.Add(name))
            return name;

        for (var i = 2; i < 1000; i++)
        {
            var suffix = "_" + i;
            var stem = name.Length + suffix.Length > 31 ? name[..(31 - suffix.Length)] : name;
            var candidate = stem + suffix;
            if (used.Add(candidate))
                return candidate;
        }

        return name;
    }

    private static string ImportKey(string? clientNo, string? materialNo)
        => $"{(clientNo ?? "").Trim()}\u001f{(materialNo ?? "").Trim()}";

    private string ResolveTemplatePath(bool createDir = false)
    {
        var webRoot = _env.WebRootPath;
        if (string.IsNullOrWhiteSpace(webRoot))
            webRoot = Path.Combine(_env.ContentRootPath, "wwwroot");

        var dir = Path.Combine(webRoot, "Templates");
        if (createDir)
            Directory.CreateDirectory(dir);

        var path = Path.Combine(dir, TemplateFileName);
        if (!createDir && !File.Exists(path))
            throw new FileNotFoundException("未找到导出模板，请确认文件在 wwwroot/Templates/" + TemplateFileName);

        return path;
    }

    /// <summary>统一从 wwwroot/Templates 读取模板（不再走共享盘）。</summary>
    private Task<byte[]> LoadTemplateBytesAsync(CancellationToken ct)
    {
        var path = ResolveTemplatePath(createDir: false);
        return File.ReadAllBytesAsync(path, ct);
    }

    private async Task<string> SaveImportToShareAsync(Stream excelStream, CancellationToken ct)
    {
        var fileName = Guid.NewGuid().ToString("N") + ".xlsx";
        var savePath = _fileOp.Options.UploadFullPath(fileName);
        var dir = Path.GetDirectoryName(savePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await using (var fs = new FileStream(savePath, FileMode.Create, FileAccess.Write, FileShare.None))
            await excelStream.CopyToAsync(fs, ct);

        return savePath;
    }

    /// <summary>
    /// 列号与老系统 NPOI 导出一致（模板第 1 行为表头，数据从第 2 行开始）。
    /// </summary>
    private static void FillTemplateRow(
        IXLWorksheet ws,
        int row,
        ZyqdCotractBaseModel r,
        string imageBase,
        Dictionary<string, byte[]> images,
        List<PendingPicture> pending)
    {
        PutImageOrText(ws, row, ColOuterBoxLogo, r.Customer_outer_box_logo, imageBase, images, pending);
        ws.Cell(row, ColTuoMark).Value = r.Tuo_Mark;
        PutImageOrText(ws, row, ColTuoMarkUrl, r.Tuo_Mark_url, imageBase, images, pending);
        ws.Cell(row, ColCountry).Value = r.Customer_destination_country;
        ws.Cell(row, ColClientNo).Value = r.ClientNo;
        ws.Cell(row, ColClientName).Value = r.ClientName;
        ws.Cell(row, ColMaterialNo).Value = r.materialNo;
        ws.Cell(row, ColMaterialName).Value = r.materialName;
        ws.Cell(row, ColMaterialType).Value = r.materialType;
        ws.Cell(row, ColMaterialModel).Value = r.materialModel;
        ws.Cell(row, ColSpecs).Value = r.materiaSpecs;
        ws.Cell(row, ColPowered).Value = r.materiaPowered;
        ws.Cell(row, ColCust).Value = r.materiaCust;
        ws.Cell(row, ColNotes).Value = r.Notes;
        ws.Cell(row, ColQtyUnit).Value = r.Quantity_unit;
        ws.Cell(row, ColCurrency).Value = r.currency_unit;
        ws.Cell(row, ColPrice).Value = r.price;
        ws.Cell(row, ColPriceUnit).Value = r.price_unit;
        ws.Cell(row, ColBoxLabel).Value = r.Box_label;
        ws.Cell(row, ColBoxLabel2).Value = r.Box_label2;
        PutImageOrText(ws, row, ColBoxLabelUrl, r.Box_label_url, imageBase, images, pending);
        PutImageOrText(ws, row, ColBoxLabelUrl2, r.Box_label_url2, imageBase, images, pending);
        ws.Cell(row, ColPoNo).Value = r.Client_poNo;
        PutImageOrText(ws, row, ColNameplate, r.nameplate_url, imageBase, images, pending, emptyFallback: "无");
        ws.Cell(row, ColNameplateType).Value = r.nameplate_type;
        PutImageOrText(ws, row, ColNameplate2, r.nameplate_url2, imageBase, images, pending, emptyFallback: "无");
        ws.Cell(row, ColNameplateType2).Value = r.nameplate_type2;
        ws.Cell(row, ColSapNo).Value = r.SAP_order_NO;
        ws.Cell(row, ColPacking).Value = r.Packing_method;
        ws.Cell(row, ColPackingUnit).Value = r.Packing_method_unit;
        ws.Cell(row, ColCarton).Value = r.Carton_Size;
        ws.Cell(row, ColPallet).Value = r.Pallet_Size;
        ws.Cell(row, ColPalletizing).Value = r.palletizing_method;
        ws.Cell(row, ColPalletizingUnit).Value = r.palletizing_method_unit;
        ws.Cell(row, ColNetWeight).Value = r.Net_weight;
        ws.Cell(row, ColGrossWeight).Value = r.gross_weight;
        ws.Cell(row, ColManager).Value = r.Customer_Manager;
    }

    private static async Task EnsureRowImagesAsync(
        HttpClient http,
        SemaphoreSlim gate,
        ZyqdCotractBaseModel row,
        string imageBase,
        Dictionary<string, byte[]> images,
        CancellationToken ct)
    {
        var missing = new[]
            {
                row.Customer_outer_box_logo, row.Tuo_Mark_url, row.Box_label_url,
                row.Box_label_url2, row.nameplate_url, row.nameplate_url2
            }
            .Select(p => LegacyFileUrl.Resolve(p, imageBase))
            .Where(u => u.Length > 0 && !images.ContainsKey(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 0)
            return;

        var bag = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(missing.Select(async url =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var bytes = await TryDownloadImageAsync(http, url, ct);
                if (bytes is { Length: > 0 })
                    bag[url] = bytes;
            }
            finally
            {
                gate.Release();
            }
        }));

        foreach (var kv in bag)
            images[kv.Key] = kv.Value;
    }

    private static async Task<byte[]?> TryDownloadImageAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                return null;
            if (resp.Content.Headers.ContentLength is > 8 * 1024 * 1024)
                return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return LooksLikeImage(bytes) ? bytes : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeImage(byte[] bytes)
    {
        if (bytes.Length < 12) return false;
        if (bytes[0] == 0xFF && bytes[1] == 0xD8) return true;
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true;
        if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return true;
        if (bytes[0] == 0x42 && bytes[1] == 0x4D) return true;
        return false;
    }

    private sealed class PendingPicture
    {
        public required IXLPicture Pic { get; init; }
        public int Row { get; init; }
        public int Col { get; init; }
        public double ImgW { get; set; }
        public double ImgH { get; set; }
    }

    private static void PutImageOrText(
        IXLWorksheet ws, int row, int col, string? path, string imageBase,
        Dictionary<string, byte[]> images, List<PendingPicture> pending,
        string? emptyFallback = null)
    {
        var raw = (path ?? "").Trim();
        if (LegacyFileUrl.IsBlankOrPlaceholder(raw))
        {
            if (raw.Length > 0)
                ws.Cell(row, col).Value = raw;
            else if (!string.IsNullOrEmpty(emptyFallback))
                ws.Cell(row, col).Value = emptyFallback;
            return;
        }

        var url = LegacyFileUrl.Resolve(raw, imageBase);
        if (url.Length > 0 && images.TryGetValue(url, out var bytes))
        {
            QueuePicture(ws, row, col, bytes, $"imgR{row}C{col}", pending);
            return;
        }

        ws.Cell(row, col).Value = raw;
    }

    private static void QueuePicture(
        IXLWorksheet ws, int row, int col, byte[] bytes, string name, List<PendingPicture> pending)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var format = DetectPictureFormat(bytes);
            var pic = format == XLPictureFormat.Unknown
                ? ws.AddPicture(ms, name)
                : ws.AddPicture(ms, format, name);
            pending.Add(new PendingPicture
            {
                Pic = pic,
                Row = row,
                Col = col,
                ImgW = Math.Max(1, pic.OriginalWidth),
                ImgH = Math.Max(1, pic.OriginalHeight)
            });
        }
        catch
        {
            // 单张图失败不影响整份导出
        }
    }

    private static void PlacePendingPictures(IXLWorksheet ws, List<PendingPicture> pending)
    {
        const double pad = 5;
        const double pxPerColChar = 7.0;
        const double maxDisplayW = 200;
        const double maxDisplayH = 160;
        // Excel 极限约 255 列宽 / 409 行高，导出图压到约一半，避免单元格过大
        const double maxColChars = 255.0 / 2.0;
        const double maxRowPts = 409.0 / 2.0;

        foreach (var p in pending)
        {
            if (p.ImgW > maxDisplayW || p.ImgH > maxDisplayH)
            {
                var fit = Math.Min(maxDisplayW / p.ImgW, maxDisplayH / p.ImgH);
                p.ImgW *= fit;
                p.ImgH *= fit;
            }

            var needCol = (p.ImgW + 2 * pad) / pxPerColChar;
            var needRow = (p.ImgH + 2 * pad) * 72.0 / 96.0;
            if (needCol > maxColChars || needRow > maxRowPts)
            {
                var scale = Math.Min(
                    maxColChars * pxPerColChar / (p.ImgW + 2 * pad),
                    maxRowPts * 96.0 / 72.0 / (p.ImgH + 2 * pad));
                p.ImgW *= scale;
                p.ImgH *= scale;
                needCol = (p.ImgW + 2 * pad) / pxPerColChar;
                needRow = (p.ImgH + 2 * pad) * 72.0 / 96.0;
            }

            if (ws.Column(p.Col).Width < needCol)
                ws.Column(p.Col).Width = needCol;
            if (ws.Row(p.Row).Height < needRow)
                ws.Row(p.Row).Height = needRow;
        }

        foreach (var p in pending)
        {
            var cellW = ws.Column(p.Col).Width * pxPerColChar;
            var cellH = ws.Row(p.Row).Height * 96.0 / 72.0;
            var finalW = (int)Math.Max(1, Math.Round(p.ImgW));
            var finalH = (int)Math.Max(1, Math.Round(p.ImgH));
            var ox = (int)Math.Max(0, Math.Round((cellW - finalW) / 2.0));
            var oy = (int)Math.Max(0, Math.Round((cellH - finalH) / 2.0));
            var cell = ws.Cell(p.Row, p.Col);
            p.Pic.MoveTo(cell, ox, oy, cell, ox + finalW, oy + finalH);
        }
    }

    private static XLPictureFormat DetectPictureFormat(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            return XLPictureFormat.Jpeg;
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return XLPictureFormat.Png;
        if (bytes.Length >= 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
            return XLPictureFormat.Gif;
        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D)
            return XLPictureFormat.Bmp;
        return XLPictureFormat.Unknown;
    }

    private sealed class ParsedImportRow
    {
        public bool Ok { get; init; }
        public string? Error { get; init; }
        public ZyqdCotractBaseModel? Row { get; init; }

        public static ParsedImportRow Success(ZyqdCotractBaseModel row) => new() { Ok = true, Row = row };
        public static ParsedImportRow Fail(string error) => new() { Ok = false, Error = error };
    }

    private static Dictionary<(int Row, int Col), (byte[] Bytes, XLPictureFormat Format)> IndexPictures(IXLWorksheet ws)
    {
        var map = new Dictionary<(int, int), (byte[], XLPictureFormat)>();
        foreach (var pic in ws.Pictures)
        {
            try
            {
                var row = pic.TopLeftCell.Address.RowNumber;
                var col = pic.TopLeftCell.Address.ColumnNumber;
                var src = pic.ImageStream;
                using var ms = new MemoryStream();
                if (src.CanSeek)
                    src.Position = 0;
                src.CopyTo(ms);
                var bytes = ms.ToArray();
                if (bytes.Length > 0)
                    map[(row, col)] = (bytes, pic.Format);
            }
            catch
            {
                // 单张图读失败不影响其它行
            }
        }

        return map;
    }

    private static bool IsImportRowEmpty(
        IXLWorksheet ws,
        int row,
        Dictionary<(int Row, int Col), (byte[] Bytes, XLPictureFormat Format)> pictures)
    {
        if (pictures.Keys.Any(k => k.Row == row))
            return false;

        var lastCol = Math.Max(ColManager, ws.LastColumnUsed()?.ColumnNumber() ?? ColManager);
        for (var col = 1; col <= lastCol; col++)
        {
            if (GetCellText(ws.Cell(row, col)).Length > 0)
                return false;
        }

        return true;
    }

    private async Task<ParsedImportRow> ParseImportRowAsync(
        IXLWorksheet ws,
        int excelRow,
        Dictionary<(int Row, int Col), (byte[] Bytes, XLPictureFormat Format)> pictures,
        CancellationToken ct)
    {
        var model = new ZyqdCotractBaseModel();
        try
        {
            model.Tuo_Mark = GetCellText(ws.Cell(excelRow, ColTuoMark));
            model.Customer_destination_country = GetCellText(ws.Cell(excelRow, ColCountry));
            model.ClientNo = GetCellText(ws.Cell(excelRow, ColClientNo));
            model.ClientName = GetCellText(ws.Cell(excelRow, ColClientName));
            model.materialNo = GetCellText(ws.Cell(excelRow, ColMaterialNo));
            model.materialName = GetCellText(ws.Cell(excelRow, ColMaterialName));
            model.materialType = GetCellText(ws.Cell(excelRow, ColMaterialType));
            model.materialModel = GetCellText(ws.Cell(excelRow, ColMaterialModel));
            model.materiaSpecs = GetCellText(ws.Cell(excelRow, ColSpecs));
            model.materiaPowered = GetCellText(ws.Cell(excelRow, ColPowered));
            model.materiaCust = GetCellText(ws.Cell(excelRow, ColCust));
            model.Notes = GetCellText(ws.Cell(excelRow, ColNotes));
            model.Quantity_unit = GetCellText(ws.Cell(excelRow, ColQtyUnit));
            model.currency_unit = GetCellText(ws.Cell(excelRow, ColCurrency));
            model.price_unit = GetCellText(ws.Cell(excelRow, ColPriceUnit));
            model.Box_label = GetCellText(ws.Cell(excelRow, ColBoxLabel));
            model.Box_label2 = GetCellText(ws.Cell(excelRow, ColBoxLabel2));
            model.Client_poNo = GetCellText(ws.Cell(excelRow, ColPoNo));
            model.nameplate_type = NameplateTypes.Normalize(GetCellText(ws.Cell(excelRow, ColNameplateType)));
            model.nameplate_type2 = NameplateTypes.Normalize(GetCellText(ws.Cell(excelRow, ColNameplateType2)));
            model.SAP_order_NO = GetCellText(ws.Cell(excelRow, ColSapNo));
            model.Packing_method = GetCellText(ws.Cell(excelRow, ColPacking));
            model.Packing_method_unit = GetCellText(ws.Cell(excelRow, ColPackingUnit));
            model.Carton_Size = GetCellText(ws.Cell(excelRow, ColCarton));
            model.Pallet_Size = GetCellText(ws.Cell(excelRow, ColPallet));
            model.palletizing_method = GetCellText(ws.Cell(excelRow, ColPalletizing));
            model.palletizing_method_unit = GetCellText(ws.Cell(excelRow, ColPalletizingUnit));
            model.Customer_Manager = GetCellText(ws.Cell(excelRow, ColManager));

            if (!TryGetDouble(ws.Cell(excelRow, ColPrice), out var price, out var priceErr) && priceErr is not null)
                return ParsedImportRow.Fail($"第{excelRow}行，单价不是有效数字");
            model.price = price;

            if (!TryGetDouble(ws.Cell(excelRow, ColNetWeight), out var net, out var netErr) && netErr is not null)
                return ParsedImportRow.Fail($"第{excelRow}行，净重不是有效数字");
            model.Net_weight = net;

            if (!TryGetDouble(ws.Cell(excelRow, ColGrossWeight), out var gross, out var grossErr) && grossErr is not null)
                return ParsedImportRow.Fail($"第{excelRow}行，毛重不是有效数字");
            model.gross_weight = gross;

            model.Customer_outer_box_logo = await ResolveImageOrTextAsync(
                ws, excelRow, ColOuterBoxLogo, pictures, allowPlainText: true, ct);
            model.Tuo_Mark_url = await ResolveImageOrTextAsync(
                ws, excelRow, ColTuoMarkUrl, pictures, allowPlainText: true, ct);
            model.Box_label_url = await ResolveImageOrTextAsync(
                ws, excelRow, ColBoxLabelUrl, pictures, allowPlainText: true, ct);
            model.Box_label_url2 = await ResolveImageOrTextAsync(
                ws, excelRow, ColBoxLabelUrl2, pictures, allowPlainText: true, ct);
            model.nameplate_url = await ResolveImageOrTextAsync(
                ws, excelRow, ColNameplate, pictures, allowPlainText: true, ct);
            model.nameplate_url2 = await ResolveImageOrTextAsync(
                ws, excelRow, ColNameplate2, pictures, allowPlainText: true, ct);

            // 导入：占位「无」等视为空图
            if (LegacyFileUrl.IsBlankOrPlaceholder(model.nameplate_url))
                model.nameplate_url = null;
            if (LegacyFileUrl.IsBlankOrPlaceholder(model.nameplate_url2))
                model.nameplate_url2 = null;

            var hasNp1 = !LegacyFileUrl.IsBlankOrPlaceholder(model.nameplate_url);
            var hasNp2 = !LegacyFileUrl.IsBlankOrPlaceholder(model.nameplate_url2);
            if (!hasNp1) model.nameplate_type = null;
            if (!hasNp2) model.nameplate_type2 = null;
            if (hasNp1 && string.IsNullOrWhiteSpace(model.nameplate_type))
                return ParsedImportRow.Fail($"第{excelRow}行，已有铭牌图片1，请填写铭牌1类型");
            if (hasNp2 && string.IsNullOrWhiteSpace(model.nameplate_type2))
                return ParsedImportRow.Fail($"第{excelRow}行，已有铭牌图片2，请填写铭牌2类型");
            if (!NameplateTypes.IsAllowedOrEmpty(model.nameplate_type))
                return ParsedImportRow.Fail($"第{excelRow}行，铭牌1类型只能为空或：{string.Join(" / ", NameplateTypes.All)}");
            if (!NameplateTypes.IsAllowedOrEmpty(model.nameplate_type2))
                return ParsedImportRow.Fail($"第{excelRow}行，铭牌2类型只能为空或：{string.Join(" / ", NameplateTypes.All)}");

            return ParsedImportRow.Success(model);
        }
        catch (Exception ex)
        {
            return ParsedImportRow.Fail($"第{excelRow}行解析失败：{ex.Message}");
        }
    }

    private async Task<string?> ResolveImageOrTextAsync(
        IXLWorksheet ws,
        int row,
        int col,
        Dictionary<(int Row, int Col), (byte[] Bytes, XLPictureFormat Format)> pictures,
        bool allowPlainText,
        CancellationToken ct)
    {
        if (pictures.TryGetValue((row, col), out var pic))
        {
            var saved = await SaveLegacyImageAsync(pic.Bytes, pic.Format, ct);
            if (!string.IsNullOrEmpty(saved))
                return saved;
        }

        if (!allowPlainText)
            return null;

        var text = GetCellText(ws.Cell(row, col));
        return string.IsNullOrEmpty(text) ? null : text;
    }

    public async Task<string> UploadImageAsync(Stream stream, string? fileName, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        var format = ext switch
        {
            ".jpg" or ".jpeg" => XLPictureFormat.Jpeg,
            ".gif" => XLPictureFormat.Gif,
            ".bmp" => XLPictureFormat.Bmp,
            _ => XLPictureFormat.Png
        };
        var path = await SaveLegacyImageAsync(bytes, format, ct);
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("不是有效的图片文件");
        return path;
    }

    private async Task<string?> SaveLegacyImageAsync(byte[] bytes, XLPictureFormat format, CancellationToken ct)
    {
        if (bytes.Length == 0 || !LooksLikeImage(bytes))
            return null;

        var ext = format switch
        {
            XLPictureFormat.Jpeg => ".jpg",
            XLPictureFormat.Png => ".png",
            XLPictureFormat.Gif => ".gif",
            XLPictureFormat.Bmp => ".bmp",
            _ => DetectImageExtension(bytes)
        };

        var fileName = Guid.NewGuid().ToString("N") + ext;
        var uploadUrl = _imageBase + LegacyImgUploadPath + "?ID=&file_text=file1";
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeFromExt(ext));
        content.Add(fileContent, "file1", fileName);

        var http = _httpFactory.CreateClient(LegacyHttpClient);
        using var resp = await http.PostAsync(uploadUrl, content, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"老站图片上传失败 HTTP {(int)resp.StatusCode}：{TrimBody(body)}");

        var path = ParseLegacyUploadPath(body);
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("老站图片上传未返回路径：" + TrimBody(body));

        return path.Trim();
    }

    private static string MediaTypeFromExt(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        _ => "image/png"
    };

    private static string? ParseLegacyUploadPath(string body)
    {
        var json = (body ?? "").Trim();
        if (json.Length == 0) return null;
        if (json.StartsWith('"') && json.EndsWith('"'))
        {
            try { json = JsonSerializer.Deserialize<string>(json) ?? json; }
            catch { /* 不是二次编码 */ }
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("filePath", StringComparison.OrdinalIgnoreCase))
                    return prop.Value.GetString();
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static string TrimBody(string body)
    {
        var t = (body ?? "").Trim().Replace('\r', ' ').Replace('\n', ' ');
        return t.Length <= 200 ? t : t[..200];
    }

    private static string DetectImageExtension(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8) return ".jpg";
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return ".png";
        if (bytes.Length >= 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return ".gif";
        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D) return ".bmp";
        return ".png";
    }

    private static string GetCellText(IXLCell cell)
    {
        if (cell.IsEmpty()) return "";
        try
        {
            return (cell.GetFormattedString() ?? "").Trim();
        }
        catch
        {
            return cell.GetValue<string>()?.Trim() ?? "";
        }
    }

    private static bool TryGetDouble(IXLCell cell, out double value, out string? error)
    {
        value = 0;
        error = null;
        if (cell.IsEmpty())
            return false;

        if (cell.DataType == XLDataType.Number)
        {
            value = cell.GetDouble();
            return true;
        }

        var s = GetCellText(cell);
        if (s.Length == 0)
            return false;

        if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value)
            || double.TryParse(s, NumberStyles.Any, CultureInfo.GetCultureInfo("zh-CN"), out value))
            return true;

        error = "invalid";
        return false;
    }

    public static string? Validate(ZyqdCotractBaseModel item)
    {
        if (string.IsNullOrWhiteSpace(item.Tuo_Mark) && string.IsNullOrWhiteSpace(item.Tuo_Mark_url))
            return "托唛文字或图片其一必填";
        if (string.IsNullOrWhiteSpace(item.Customer_destination_country))
            return "客户目的国必填";
        if (string.IsNullOrWhiteSpace(item.ClientNo))
            return "客户编号必填";
        if (string.IsNullOrWhiteSpace(item.ClientName))
            return "客户名称必填";
        if (string.IsNullOrWhiteSpace(item.materialNo))
            return "物料编号必填";
        if (string.IsNullOrWhiteSpace(item.materialName))
            return "物料名称必填";
        if (string.IsNullOrWhiteSpace(item.materiaSpecs))
            return "物料 specs 必填";
        if (string.IsNullOrWhiteSpace(item.materiaPowered))
            return "物料 Powered 必填";
        if (string.IsNullOrWhiteSpace(item.materiaCust))
            return "物料 Cust 必填";
        if (string.IsNullOrWhiteSpace(item.Quantity_unit))
            return "数量单位必填";
        if (string.IsNullOrWhiteSpace(item.currency_unit))
            return "货币单位必填";
        if (item.price == 0)
            return "单价必填";
        if (string.IsNullOrWhiteSpace(item.price_unit))
            return "单价单位必填";
        if (string.IsNullOrWhiteSpace(item.Box_label) && string.IsNullOrWhiteSpace(item.Box_label_url))
            return "箱唛文字或图片其一必填";
        // 铭牌可都空；有图则对应类型必填
        var hasNp1 = !LegacyFileUrl.IsBlankOrPlaceholder(item.nameplate_url);
        var hasNp2 = !LegacyFileUrl.IsBlankOrPlaceholder(item.nameplate_url2);
        if (hasNp1 && string.IsNullOrWhiteSpace(item.nameplate_type))
            return "已上传铭牌图片1，请选择铭牌1类型";
        if (hasNp2 && string.IsNullOrWhiteSpace(item.nameplate_type2))
            return "已上传铭牌图片2，请选择铭牌2类型";
        if (!NameplateTypes.IsAllowedOrEmpty(item.nameplate_type))
            return $"铭牌1类型只能为空或：{string.Join(" / ", NameplateTypes.All)}";
        if (!NameplateTypes.IsAllowedOrEmpty(item.nameplate_type2))
            return $"铭牌2类型只能为空或：{string.Join(" / ", NameplateTypes.All)}";
        if (string.IsNullOrWhiteSpace(item.Packing_method))
            return "打包方式必填";
        if (string.IsNullOrWhiteSpace(item.Packing_method_unit))
            return "打包方式单位必填";
        if (string.IsNullOrWhiteSpace(item.Carton_Size))
            return "纸箱尺寸必填";
        if (string.IsNullOrWhiteSpace(item.Pallet_Size))
            return "托盘尺寸必填";
        if (string.IsNullOrWhiteSpace(item.palletizing_method))
            return "打托方式必填";
        if (string.IsNullOrWhiteSpace(item.palletizing_method_unit))
            return "打托方式单位必填";
        if (item.Net_weight == 0)
            return "净重必填";
        if (item.gross_weight == 0)
            return "毛重必填";
        if (string.IsNullOrWhiteSpace(item.Customer_Manager))
            return "客户负责人必填";
        return null;
    }

    private IQueryable<ZyqdCotractBaseModel> BuildFiltered(CotractBaseQueryDto query)
    {
        var q = ApplyScope(Alive(_db.CotractBases.AsNoTracking()), query);
        // 没有物料明细的行不占列表位置
        q = q.Where(x =>
            (x.materialNo != null && x.materialNo.Trim() != "")
            || (x.materialName != null && x.materialName.Trim() != "")
            || (x.materialModel != null && x.materialModel.Trim() != "")
            || (x.materiaSpecs != null && x.materiaSpecs.Trim() != "")
            || (x.materiaPowered != null && x.materiaPowered.Trim() != "")
            || (x.materiaCust != null && x.materiaCust.Trim() != ""));

        // 多条件：逐条 AND 叠加；没有多条件时回退到老的单一条件口径
        if (query.Filters is { Count: > 0 })
        {
            foreach (var f in query.Filters)
                q = ApplyOneCondition(q, f.Column, (f.Keyword ?? "").Trim(), f.DateStart, f.DateEnd);
            return q;
        }

        return ApplyOneCondition(q, query.FilterColumn, query.Keyword?.Trim() ?? "", query.DateStart, query.DateEnd);
    }

    /// <summary>单个筛选条件：创建/修改时间按区间，其余按关键字包含。</summary>
    private static IQueryable<ZyqdCotractBaseModel> ApplyOneCondition(
        IQueryable<ZyqdCotractBaseModel> q, string? filterColumn, string keyword,
        DateTime? dateStart, DateTime? dateEnd)
    {
        if (string.Equals(filterColumn, "CreateTime", StringComparison.Ordinal))
            return FilterCreateTimeRange(q, dateStart, dateEnd);
        if (string.Equals(filterColumn, "UpdateTime", StringComparison.Ordinal))
            return FilterUpdateTimeRange(q, dateStart, dateEnd);

        if (string.IsNullOrEmpty(keyword))
            return q;

        return filterColumn switch
        {
            "ClientName" => q.Where(x => x.ClientName != null && x.ClientName.Contains(keyword)),
            "materialNo" => q.Where(x => x.materialNo != null && x.materialNo.Contains(keyword)),
            "materialName" => q.Where(x => x.materialName != null && x.materialName.Contains(keyword)),
            "Tuo_Mark" => q.Where(x => x.Tuo_Mark != null && x.Tuo_Mark.Contains(keyword)),
            "Customer_destination_country" => q.Where(x => x.Customer_destination_country != null && x.Customer_destination_country.Contains(keyword)),
            "materialType" => q.Where(x => x.materialType != null && x.materialType.Contains(keyword)),
            "materialModel" => q.Where(x => x.materialModel != null && x.materialModel.Contains(keyword)),
            "materiaSpecs" => q.Where(x => x.materiaSpecs != null && x.materiaSpecs.Contains(keyword)),
            "materiaPowered" => q.Where(x => x.materiaPowered != null && x.materiaPowered.Contains(keyword)),
            "materiaCust" => q.Where(x => x.materiaCust != null && x.materiaCust.Contains(keyword)),
            "Notes" => q.Where(x => x.Notes != null && x.Notes.Contains(keyword)),
            "Quantity_unit" => q.Where(x => x.Quantity_unit != null && x.Quantity_unit.Contains(keyword)),
            "currency_unit" => q.Where(x => x.currency_unit != null && x.currency_unit.Contains(keyword)),
            "price" => FilterPrice(q, keyword),
            "price_unit" => q.Where(x => x.price_unit != null && x.price_unit.Contains(keyword)),
            "Box_label" => q.Where(x => x.Box_label != null && x.Box_label.Contains(keyword)),
            "Box_label2" => q.Where(x => x.Box_label2 != null && x.Box_label2.Contains(keyword)),
            "Client_poNo" => q.Where(x => x.Client_poNo != null && x.Client_poNo.Contains(keyword)),
            "SAP_order_NO" => q.Where(x => x.SAP_order_NO != null && x.SAP_order_NO.Contains(keyword)),
            "Packing_method" => q.Where(x => x.Packing_method != null && x.Packing_method.Contains(keyword)),
            "Packing_method_unit" => q.Where(x => x.Packing_method_unit != null && x.Packing_method_unit.Contains(keyword)),
            "Carton_Size" => q.Where(x => x.Carton_Size != null && x.Carton_Size.Contains(keyword)),
            "Pallet_Size" => q.Where(x => x.Pallet_Size != null && x.Pallet_Size.Contains(keyword)),
            "palletizing_method" => q.Where(x => x.palletizing_method != null && x.palletizing_method.Contains(keyword)),
            "palletizing_method_unit" => q.Where(x => x.palletizing_method_unit != null && x.palletizing_method_unit.Contains(keyword)),
            "Net_weight" => FilterNetWeight(q, keyword),
            "gross_weight" => FilterGrossWeight(q, keyword),
            "Customer_Manager" => q.Where(x => x.Customer_Manager != null && x.Customer_Manager.Contains(keyword)),
            "CreatePerson" => q.Where(x => x.CreatePerson != null && x.CreatePerson.Contains(keyword)),
            "UpdatePerson" => q.Where(x => x.UpdatePerson != null && x.UpdatePerson.Contains(keyword)),
            _ => q.Where(x => x.ClientNo != null && x.ClientNo.Contains(keyword))
        };
    }

    private static bool TryParseDouble(string keyword, out double value)
        => double.TryParse(keyword, NumberStyles.Any, CultureInfo.InvariantCulture, out value)
           || double.TryParse(keyword, NumberStyles.Any, CultureInfo.CurrentCulture, out value);

    private static IQueryable<ZyqdCotractBaseModel> FilterPrice(IQueryable<ZyqdCotractBaseModel> q, string keyword)
        => TryParseDouble(keyword, out var n) ? q.Where(x => x.price == n) : q.Where(_ => false);

    private static IQueryable<ZyqdCotractBaseModel> FilterNetWeight(IQueryable<ZyqdCotractBaseModel> q, string keyword)
        => TryParseDouble(keyword, out var n) ? q.Where(x => x.Net_weight == n) : q.Where(_ => false);

    private static IQueryable<ZyqdCotractBaseModel> FilterGrossWeight(IQueryable<ZyqdCotractBaseModel> q, string keyword)
        => TryParseDouble(keyword, out var n) ? q.Where(x => x.gross_weight == n) : q.Where(_ => false);

    private static IQueryable<ZyqdCotractBaseModel> FilterCreateTimeRange(
        IQueryable<ZyqdCotractBaseModel> q, DateTime? start, DateTime? end)
    {
        if (start is DateTime s)
        {
            var from = s.Date;
            q = q.Where(x => x.CreateTime != null && x.CreateTime >= from);
        }

        if (end is DateTime e)
        {
            var to = e.Date.AddDays(1);
            q = q.Where(x => x.CreateTime != null && x.CreateTime < to);
        }

        return q;
    }

    private static IQueryable<ZyqdCotractBaseModel> FilterUpdateTimeRange(
        IQueryable<ZyqdCotractBaseModel> q, DateTime? start, DateTime? end)
    {
        if (start is DateTime s)
        {
            var from = s.Date;
            q = q.Where(x => x.UpdateTime != null && x.UpdateTime >= from);
        }

        if (end is DateTime e)
        {
            var to = e.Date.AddDays(1);
            q = q.Where(x => x.UpdateTime != null && x.UpdateTime < to);
        }

        return q;
    }

    private static IQueryable<ZyqdCotractBaseModel> Sorted(
        IQueryable<ZyqdCotractBaseModel> q, string? sortLabel = null, bool desc = true)
    {
        IOrderedQueryable<ZyqdCotractBaseModel> ordered = sortLabel switch
        {
            "Tuo_Mark" => desc ? q.OrderByDescending(x => x.Tuo_Mark) : q.OrderBy(x => x.Tuo_Mark),
            "Customer_destination_country" => desc ? q.OrderByDescending(x => x.Customer_destination_country) : q.OrderBy(x => x.Customer_destination_country),
            "ClientNo" => desc ? q.OrderByDescending(x => x.ClientNo) : q.OrderBy(x => x.ClientNo),
            "ClientName" => desc ? q.OrderByDescending(x => x.ClientName) : q.OrderBy(x => x.ClientName),
            "materialNo" => desc ? q.OrderByDescending(x => x.materialNo) : q.OrderBy(x => x.materialNo),
            "materialName" => desc ? q.OrderByDescending(x => x.materialName) : q.OrderBy(x => x.materialName),
            "materialType" => desc ? q.OrderByDescending(x => x.materialType) : q.OrderBy(x => x.materialType),
            "materialModel" => desc ? q.OrderByDescending(x => x.materialModel) : q.OrderBy(x => x.materialModel),
            "materiaSpecs" => desc ? q.OrderByDescending(x => x.materiaSpecs) : q.OrderBy(x => x.materiaSpecs),
            "materiaPowered" => desc ? q.OrderByDescending(x => x.materiaPowered) : q.OrderBy(x => x.materiaPowered),
            "materiaCust" => desc ? q.OrderByDescending(x => x.materiaCust) : q.OrderBy(x => x.materiaCust),
            "Notes" => desc ? q.OrderByDescending(x => x.Notes) : q.OrderBy(x => x.Notes),
            "Quantity_unit" => desc ? q.OrderByDescending(x => x.Quantity_unit) : q.OrderBy(x => x.Quantity_unit),
            "currency_unit" => desc ? q.OrderByDescending(x => x.currency_unit) : q.OrderBy(x => x.currency_unit),
            "price" => desc ? q.OrderByDescending(x => x.price) : q.OrderBy(x => x.price),
            "price_unit" => desc ? q.OrderByDescending(x => x.price_unit) : q.OrderBy(x => x.price_unit),
            "Box_label" => desc ? q.OrderByDescending(x => x.Box_label) : q.OrderBy(x => x.Box_label),
            "Box_label2" => desc ? q.OrderByDescending(x => x.Box_label2) : q.OrderBy(x => x.Box_label2),
            "Client_poNo" => desc ? q.OrderByDescending(x => x.Client_poNo) : q.OrderBy(x => x.Client_poNo),
            "SAP_order_NO" => desc ? q.OrderByDescending(x => x.SAP_order_NO) : q.OrderBy(x => x.SAP_order_NO),
            "Packing_method" => desc ? q.OrderByDescending(x => x.Packing_method) : q.OrderBy(x => x.Packing_method),
            "Packing_method_unit" => desc ? q.OrderByDescending(x => x.Packing_method_unit) : q.OrderBy(x => x.Packing_method_unit),
            "Carton_Size" => desc ? q.OrderByDescending(x => x.Carton_Size) : q.OrderBy(x => x.Carton_Size),
            "Pallet_Size" => desc ? q.OrderByDescending(x => x.Pallet_Size) : q.OrderBy(x => x.Pallet_Size),
            "palletizing_method" => desc ? q.OrderByDescending(x => x.palletizing_method) : q.OrderBy(x => x.palletizing_method),
            "palletizing_method_unit" => desc ? q.OrderByDescending(x => x.palletizing_method_unit) : q.OrderBy(x => x.palletizing_method_unit),
            "Net_weight" => desc ? q.OrderByDescending(x => x.Net_weight) : q.OrderBy(x => x.Net_weight),
            "gross_weight" => desc ? q.OrderByDescending(x => x.gross_weight) : q.OrderBy(x => x.gross_weight),
            "Customer_Manager" => desc ? q.OrderByDescending(x => x.Customer_Manager) : q.OrderBy(x => x.Customer_Manager),
            "CreatePerson" => desc ? q.OrderByDescending(x => x.CreatePerson) : q.OrderBy(x => x.CreatePerson),
            "CreateTime" => desc ? q.OrderByDescending(x => x.CreateTime) : q.OrderBy(x => x.CreateTime),
            "UpdatePerson" => desc ? q.OrderByDescending(x => x.UpdatePerson) : q.OrderBy(x => x.UpdatePerson),
            "UpdateTime" => desc ? q.OrderByDescending(x => x.UpdateTime) : q.OrderBy(x => x.UpdateTime),
            _ => q.OrderByDescending(x => x.CreateTime)
        };
        return ordered.ThenByDescending(x => x.Id);
    }

    private static IQueryable<ZyqdCotractBaseModel> Alive(IQueryable<ZyqdCotractBaseModel> q)
        => q.Where(x => x.deleteSigh == null || x.deleteSigh != "X");

    /// <summary>内销口径的基础数据：客户目的国为中国，且币种为 CNY / RMB。</summary>
    public static IQueryable<ZyqdCotractBaseModel> ApplyDomesticBaseScope(IQueryable<ZyqdCotractBaseModel> q)
        => q.Where(x => x.Customer_destination_country != null
                        && x.Customer_destination_country.Trim() == "中国"
                        && x.currency_unit != null
                        && (x.currency_unit.Trim().ToUpper() == "CNY"
                            || x.currency_unit.Trim().ToUpper() == "RMB"));

    /// <summary>外销口径的基础数据：内销口径之外的其余数据（目的国非中国，或币种非 CNY/RMB）。</summary>
    public static IQueryable<ZyqdCotractBaseModel> ApplyExternalBaseScope(IQueryable<ZyqdCotractBaseModel> q)
        => q.Where(x => x.Customer_destination_country == null
                        || x.Customer_destination_country.Trim() != "中国"
                        || x.currency_unit == null
                        || (x.currency_unit.Trim().ToUpper() != "CNY"
                            && x.currency_unit.Trim().ToUpper() != "RMB"));

    private static IQueryable<ZyqdCotractBaseModel> ApplyScope(IQueryable<ZyqdCotractBaseModel> q, CotractBaseQueryDto query)
    {
        if (query.ViewAllCustomers)
            return q;

        var empNo = (query.ViewerEmpNo ?? "").Trim();
        var codes = query.AssignedCustomerCodes
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return q.Where(x =>
            (x.ClientNo != null && codes.Contains(x.ClientNo))
            || (empNo.Length > 0 && x.Customer_Manager != null && x.Customer_Manager.Contains(empNo)));
    }

    private static void Normalize(ZyqdCotractBaseModel m)
    {
        m.ClientNo = m.ClientNo?.Trim();
        m.ClientName = m.ClientName?.Trim();
        m.materialNo = m.materialNo?.Trim();
        m.materialName = m.materialName?.Trim();
        m.Customer_Manager = m.Customer_Manager?.Trim();
        m.nameplate_type = NameplateTypes.Normalize(m.nameplate_type);
        m.nameplate_type2 = NameplateTypes.Normalize(m.nameplate_type2);
        // 「无」/空 不当图片；无图则清类型
        if (LegacyFileUrl.IsBlankOrPlaceholder(m.nameplate_url))
        {
            m.nameplate_url = null;
            m.nameplate_type = null;
        }

        if (LegacyFileUrl.IsBlankOrPlaceholder(m.nameplate_url2))
        {
            m.nameplate_url2 = null;
            m.nameplate_type2 = null;
        }
    }

    private async Task<bool> ExistsSameClientMaterialAsync(ZyqdCotractBaseModel model, CancellationToken ct)
    {
        var clientNo = (model.ClientNo ?? "").Trim();
        var materialNo = (model.materialNo ?? "").Trim();
        if (clientNo.Length == 0 || materialNo.Length == 0)
            return false;

        var q = Alive(_db.CotractBases.AsNoTracking()).Where(x =>
            x.ClientNo != null && x.materialNo != null
            && x.ClientNo.ToLower() == clientNo.ToLower()
            && x.materialNo.ToLower() == materialNo.ToLower());

        if (model.Id > 0)
            q = q.Where(x => x.Id != model.Id);

        return await q.AnyAsync(ct);
    }

    private static void CopyImportedFields(ZyqdCotractBaseModel from, ZyqdCotractBaseModel to)
    {
        to.Customer_outer_box_logo = from.Customer_outer_box_logo;
        to.Tuo_Mark = from.Tuo_Mark;
        to.Tuo_Mark_url = from.Tuo_Mark_url;
        to.Customer_destination_country = from.Customer_destination_country;
        to.ClientNo = from.ClientNo;
        to.ClientName = from.ClientName;
        to.materialNo = from.materialNo;
        to.materialName = from.materialName;
        to.materialType = from.materialType;
        to.materialModel = from.materialModel;
        to.materiaSpecs = from.materiaSpecs;
        to.materiaPowered = from.materiaPowered;
        to.materiaCust = from.materiaCust;
        to.price = from.price;
        to.Box_label = from.Box_label;
        to.Box_label_url = from.Box_label_url;
        to.Box_label2 = from.Box_label2;
        to.Box_label_url2 = from.Box_label_url2;
        to.Client_poNo = from.Client_poNo;
        to.nameplate_url = from.nameplate_url;
        to.nameplate_type = from.nameplate_type;
        to.nameplate_url2 = from.nameplate_url2;
        to.nameplate_type2 = from.nameplate_type2;
        to.SAP_order_NO = from.SAP_order_NO;
        to.Packing_method = from.Packing_method;
        to.Packing_method_unit = from.Packing_method_unit;
        to.Carton_Size = from.Carton_Size;
        to.Pallet_Size = from.Pallet_Size;
        to.Net_weight = from.Net_weight;
        to.gross_weight = from.gross_weight;
        to.Customer_Manager = from.Customer_Manager;
        to.palletizing_method = from.palletizing_method;
        to.palletizing_method_unit = from.palletizing_method_unit;
        to.currency_unit = from.currency_unit;
        to.Quantity_unit = from.Quantity_unit;
        to.price_unit = from.price_unit;
        to.Notes = from.Notes;
    }

    private static void CopyFields(ZyqdCotractBaseModel from, ZyqdCotractBaseModel to)
    {
        to.Customer_outer_box_logo = from.Customer_outer_box_logo;
        to.Tuo_Mark = from.Tuo_Mark;
        to.Tuo_Mark_url = from.Tuo_Mark_url;
        to.Customer_destination_country = from.Customer_destination_country;
        to.ClientNo = from.ClientNo;
        to.ClientName = from.ClientName;
        to.materialNo = from.materialNo;
        to.materialName = from.materialName;
        to.materialType = from.materialType;
        to.materialModel = from.materialModel;
        to.materiaSpecs = from.materiaSpecs;
        to.materiaPowered = from.materiaPowered;
        to.materiaColor = from.materiaColor;
        to.materiaCust = from.materiaCust;
        to.materiaCustLogo = from.materiaCustLogo;
        to.RadFreq = from.RadFreq;
        to.inBox = from.inBox;
        to.MstCtn = from.MstCtn;
        to.AI = from.AI;
        to.UNIT = from.UNIT;
        to.price = from.price;
        to.Box_label = from.Box_label;
        to.Box_label_url = from.Box_label_url;
        to.Box_label2 = from.Box_label2;
        to.Box_label_url2 = from.Box_label_url2;
        to.Client_poNo = from.Client_poNo;
        to.Client_Model = from.Client_Model;
        to.nameplate_url = from.nameplate_url;
        to.nameplate_type = from.nameplate_type;
        to.nameplate_url2 = from.nameplate_url2;
        to.nameplate_type2 = from.nameplate_type2;
        to.SAP_order_NO = from.SAP_order_NO;
        to.SAP_Material_NO = from.SAP_Material_NO;
        to.SAP_Material_Name = from.SAP_Material_Name;
        to.Packing_method = from.Packing_method;
        to.Packing_method_unit = from.Packing_method_unit;
        to.Carton_Size = from.Carton_Size;
        to.Pallet_Size = from.Pallet_Size;
        to.Net_weight = from.Net_weight;
        to.gross_weight = from.gross_weight;
        to.Customer_Manager = from.Customer_Manager;
        to.palletizing_method = from.palletizing_method;
        to.palletizing_method_unit = from.palletizing_method_unit;
        to.currency_unit = from.currency_unit;
        to.Quantity_unit = from.Quantity_unit;
        to.price_unit = from.price_unit;
        to.Notes = from.Notes;
        to.var1 = from.var1;
        to.var2 = from.var2;
        to.var3 = from.var3;
        to.var4 = from.var4;
        to.var5 = from.var5;
        to.var6 = from.var6;
        to.var7 = from.var7;
        to.var8 = from.var8;
        to.var9 = from.var9;
        to.var10 = from.var10;
        to.Remark = from.Remark;
    }
}
