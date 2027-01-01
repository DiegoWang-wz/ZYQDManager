using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using ClosedXML.Excel.Drawings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 装箱单 Excel 填充（对齐老系统 SetCustomsAndPackingExcel），再交给 LibreOffice 转 PDF。
/// type：报关 / 客户 / 生产
/// </summary>
public class CustomsAndPackingExcelService
{
    private const string LegacyHttpClient = "LegacyFiles";
    private readonly List<(string CellRef, double Value)> _formulaCache = [];

    /// <summary>有铭牌图但合同基础未维护类型，或类型仍为旧值「打印贴纸」，阻止保存/导出。</summary>
    public sealed record NameplateTypeExportIssue(
        string ClientNo,
        string MaterialNo,
        string MissingField,
        int? BaseId,
        bool IsLegacy = false);

    /// <summary>按客户+物料取合同基础当前的铭牌图片与类型，作为统一数据源。</summary>
    private sealed record NameplateInfo(
        int? BaseId, string? Url1, string? Type1, string? Url2, string? Type2);

    private static string? CleanImageUrl(string? url)
        => LegacyFileUrl.IsBlankOrPlaceholder(url) ? null : url;

    private readonly IWebHostEnvironment _env;
    private readonly IHttpClientFactory _httpFactory;
    private readonly SqlServerDbContext _db;
    private readonly CotractBaseService _base;
    private readonly string _imageBase;

    public CustomsAndPackingExcelService(
        IWebHostEnvironment env,
        IHttpClientFactory httpFactory,
        SqlServerDbContext db,
        CotractBaseService baseService,
        IOptions<LegacyFilesOptions> legacyFiles)
    {
        _env = env;
        _httpFactory = httpFactory;
        _db = db;
        _base = baseService;
        _imageBase = legacyFiles.Value.ResolvedBaseUrl();
    }

    public async Task<byte[]> BuildAsync(string? documentGuid, string type, CancellationToken ct = default)
    {
        type = NormalizeType(type);
        var lists = await _db.CustomsAndPackings.AsNoTracking()
            .Where(x => x.DocumentGuid == documentGuid && x.deleteSigh != "X")
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        if (lists.Count == 0)
            throw new InvalidOperationException("装箱单无数据，请先保存");

        // 内销装箱单（来源 var6=内销合同）：按内销口径取合同基础数据，只支持生产模板。
        var domestic = CustomsAndPackingService.IsDomestic(lists[0]);
        await _base.ApplyPackingBasicDataAsync(lists, ct, domestic);
        if (!domestic)
        {
            var missingSap = lists.FirstOrDefault(x => string.IsNullOrWhiteSpace(x.SAP_order_NO));
            if (missingSap is not null)
            {
                var name = string.IsNullOrWhiteSpace(missingSap.materialNo) ? "有明细行" : $"物料 {missingSap.materialNo}";
                throw new InvalidOperationException($"{name} 未填 SAP订单，请补全后再导出");
            }

            if (type is "报关" or "生产")
            {
                var issues = await FindMissingNameplateTypesAsync(lists, ct);
                if (issues.Count > 0)
                    throw new InvalidOperationException(FormatNameplateTypeIssues(issues));
            }
        }

        foreach (var row in lists)
            CustomsAndPackingCalc.RecalcLine(row);
        CustomsAndPackingService.SyncHeaderTotals(lists);

        var main = lists[0];
        var images = await DownloadImagesAsync(lists, ct);
        var path = domestic ? ResolveDomesticTemplatePath() : ResolveTemplatePath(type);

        using var wb = new XLWorkbook(path);
        wb.CalculateMode = XLCalculateMode.Auto;
        wb.FullCalculationOnLoad = true;
        var ws = wb.Worksheet(1);
        _formulaCache.Clear();

        if (domestic)
        {
            await FillDomesticProductAsync(ws, main, lists, images, ct);
        }
        else
        {
            switch (type)
            {
                case "客户":
                    await FillCustomerAsync(ws, main, lists, images, ct);
                    break;
                case "生产":
                    await FillProductAsync(ws, main, lists, images, ct);
                    break;
                default:
                    await FillCustomsAsync(ws, main, lists, images, ct);
                    break;
            }
        }

        using var ms = new MemoryStream();
        ws.SheetView.ZoomScale = 60;
        wb.SaveAs(ms);
        // ClosedXML 会丢掉 dxfs，若仍保留 tableStyles，Excel 会提示“内容有问题”
        var bytes = StripOrphanTableStyles(ms.ToArray());
        // WPS 不自动重算公式，必须把缓存结果写进 <v>，打开才能看到数字
        return EmbedFormulaCachedValues(bytes, _formulaCache);
    }

    /// <summary>
    /// ClosedXML 已知会清除 differential formats (dxfs)，但可能留下引用它们的 tableStyles，
    /// 导致 MS Excel 打开时要求修复。去掉悬空的 tableStyles/dxfs 即可。
    /// </summary>
    private static byte[] StripOrphanTableStyles(byte[] xlsx)
    {
        try
        {
            using var probe = new MemoryStream(xlsx);
            using (var zip = new ZipArchive(probe, ZipArchiveMode.Read))
            {
                var entry = zip.GetEntry("xl/styles.xml");
                if (entry is null) return xlsx;
                using var s = entry.Open();
                var doc = XDocument.Load(s);
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var root = doc.Root;
                if (root is null) return xlsx;
                var dxfCount = root.Element(ns + "dxfs")?.Elements().Count() ?? 0;
                if (root.Element(ns + "tableStyles") is null || dxfCount > 0)
                    return xlsx;
            }

            using var output = new MemoryStream();
            output.Write(xlsx);
            output.Position = 0;
            using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
            {
                var entry = zip.GetEntry("xl/styles.xml")!;
                XDocument doc;
                using (var s = entry.Open())
                    doc = XDocument.Load(s);
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                doc.Root!.Element(ns + "tableStyles")?.Remove();
                doc.Root.Element(ns + "dxfs")?.Remove();
                entry.Delete();
                var neu = zip.CreateEntry("xl/styles.xml");
                using var w = neu.Open();
                doc.Save(w);
            }
            return output.ToArray();
        }
        catch
        {
            return xlsx;
        }
    }

    /// <summary>
    /// ClosedXML 写公式时通常不带缓存值。MS Excel 打开会重算，WPS 常显示空白。
    /// 把导出时已算好的数字写回单元格的 &lt;v&gt;，公式仍保留，两边都能看到结果。
    /// </summary>
    private static byte[] EmbedFormulaCachedValues(
        byte[] xlsx, IReadOnlyList<(string CellRef, double Value)> cache)
    {
        if (xlsx.Length == 0 || cache.Count == 0)
            return xlsx;

        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (cellRef, value) in cache)
        {
            var key = (cellRef ?? "").Trim();
            if (key.Length == 0 || !double.IsFinite(value))
                continue;
            map[key] = value;
        }

        if (map.Count == 0)
            return xlsx;

        try
        {
            using var output = new MemoryStream();
            output.Write(xlsx);
            output.Position = 0;
            using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
            {
                PatchWorkbookCalcOnLoad(zip);

                var sheetNames = zip.Entries
                    .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.FullName)
                    .ToList();

                foreach (var name in sheetNames)
                {
                    var entry = zip.GetEntry(name);
                    if (entry is null) continue;
                    XDocument doc;
                    using (var s = entry.Open())
                        doc = XDocument.Load(s);

                    XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var changed = false;
                    foreach (var c in doc.Descendants(ns + "c"))
                    {
                        var r = (string?)c.Attribute("r");
                        if (string.IsNullOrWhiteSpace(r) || !map.TryGetValue(r, out var val))
                            continue;
                        var f = c.Element(ns + "f");
                        if (f is null) continue;

                        c.Attribute("t")?.Remove();
                        f.SetAttributeValue("ca", "1");
                        var text = val.ToString("G15", CultureInfo.InvariantCulture);
                        var v = c.Element(ns + "v");
                        if (v is null)
                            f.AddAfterSelf(new XElement(ns + "v", text));
                        else
                            v.Value = text;
                        changed = true;
                    }

                    if (!changed) continue;
                    entry.Delete();
                    var neu = zip.CreateEntry(name);
                    using var w = neu.Open();
                    doc.Save(w);
                }
            }

            return output.ToArray();
        }
        catch
        {
            return xlsx;
        }
    }

    private static void PatchWorkbookCalcOnLoad(ZipArchive zip)
    {
        var entry = zip.GetEntry("xl/workbook.xml");
        if (entry is null) return;
        XDocument doc;
        using (var s = entry.Open())
            doc = XDocument.Load(s);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var root = doc.Root;
        if (root is null) return;
        var calcPr = root.Element(ns + "calcPr");
        if (calcPr is null)
        {
            calcPr = new XElement(ns + "calcPr");
            root.Add(calcPr);
        }

        calcPr.SetAttributeValue("fullCalcOnLoad", "1");
        calcPr.SetAttributeValue("calcMode", "auto");
        entry.Delete();
        var neu = zip.CreateEntry("xl/workbook.xml");
        using var w = neu.Open();
        doc.Save(w);
    }

    public static string NormalizeType(string? type)
    {
        var t = (type ?? "").Trim();
        return t is "客户" or "生产" or "报关" ? t : "报关";
    }

    /// <summary>目的国 客户名称 订单号 装箱单类型。多个 SAP 订单号用 + 连接。</summary>
    public static string DownloadExcelName(ZyqdCustomsAndPackingModel main, IEnumerable<string?>? orderNos, string type)
    {
        type = NormalizeType(type);
        var parts = new List<string>();
        // 内销固定目的国=中国，文件名不带目的国，口径与模板标题「客户简称 SAP订单号 装箱单」一致。
        var domestic = CustomsAndPackingService.IsDomestic(main);
        var country = domestic ? "" : Sanitize(main.Customer_destination_country);
        var client = Sanitize(main.ClientName);
        if (country.Length > 0) parts.Add(country);
        if (client.Length > 0) parts.Add(client);
        if (domestic)
        {
            var contract = Sanitize(main.PIcotract_code);
            if (contract.Length > 0) parts.Add(contract);
        }

        var orders = (orderNos ?? [])
            .Append(main.SAP_order_NO)
            .SelectMany(x => (x ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(Sanitize)
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (orders.Count > 0)
            parts.Add(string.Join("+", orders));

        parts.Add(type + "装箱单");
        return string.Join(" ", parts) + ".xlsx";
    }

    public static string DownloadPdfName(ZyqdCustomsAndPackingModel main, IEnumerable<string?>? orderNos, string type)
    {
        var name = DownloadExcelName(main, orderNos, type);
        return name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
            ? name[..^5] + ".pdf"
            : name + ".pdf";
    }

    private string ResolveDomesticTemplatePath()
    {
        var webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? Path.Combine(_env.ContentRootPath, "wwwroot")
            : _env.WebRootPath;
        var path = Path.Combine(webRoot, "Templates", "内销", "装箱单模板-生产.xlsx");
        if (File.Exists(path))
            return path;
        throw new FileNotFoundException("未找到内销装箱单模板，请确认文件在 wwwroot/Templates/内销/装箱单模板-生产.xlsx");
    }

    private string ResolveTemplatePath(string type)
    {
        var webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? Path.Combine(_env.ContentRootPath, "wwwroot")
            : _env.WebRootPath;
        var dir = Path.Combine(webRoot, "Templates");
        var preferred = type switch
        {
            "客户" => "装箱单模板-客户.xlsx",
            "生产" => "装箱单模板-生产.xlsx",
            _ => "装箱单模板-报关.xlsx",
        };
        var path = Path.Combine(dir, preferred);
        if (File.Exists(path))
            return path;

        if (Directory.Exists(dir))
        {
            var hit = Directory.GetFiles(dir, "*.xlsx")
                .FirstOrDefault(f => Path.GetFileName(f).Contains("装箱", StringComparison.OrdinalIgnoreCase)
                                     && Path.GetFileName(f).Contains(type, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit;
        }

        throw new FileNotFoundException("未找到装箱单模板，请确认文件在 wwwroot/Templates/" + preferred);
    }

    private async Task FillCustomsAsync(
        IXLWorksheet ws,
        ZyqdCustomsAndPackingModel main,
        List<ZyqdCustomsAndPackingModel> lists,
        Dictionary<string, byte[]> images,
        CancellationToken ct)
    {
        const int dataNpoi = 3; // Excel row 4
        EnsureRows(ws, dataNpoi + 1, lists.Count);

        Set(ws, 1, 11, (main.delivery_time ?? "").Replace("-", "/", StringComparison.Ordinal));
        Set(ws, 1, 13, main.Trade_Term);
        Set(ws, 1, 15, main.encasement_method);
        Set(ws, 1, 19, main.Box_type_quantity);
        Set(ws, 1, 25, main.packing_list_type);
        Set(ws, 1, 31, main.Shipping_method);

        var title = BuildTitle(main, lists);
        var typeMap = await LoadNameplateTypeMapAsync(lists, ct);

        for (var i = 0; i < lists.Count; i++)
        {
            var item = lists[i];
            var r = dataNpoi + i;
            Set(ws, r, 1, " ");

            if (!TryPicture(ws, images, item.Tuo_Mark_url, r, 0))
                Set(ws, r, 0, item.Tuo_Mark);

            if (!TryPicture(ws, images, item.Box_label_url, r, 2))
                Set(ws, r, 2, await ResolveBoxLabelAsync(item, prefer2: false, ct));
            if (!TryPicture(ws, images, item.Box_label_url2, r, 3))
                Set(ws, r, 3, await ResolveBoxLabelAsync(item, prefer2: true, ct));

            SetText(ws, r, 4, item.Client_poNo);
            Set(ws, r, 5, item.materialModel);
            // G/H/I/J：铭牌1、类型1、铭牌2、类型2；其后列整体 +2
            var (npUrl1, npType1, npUrl2, npType2) = LookupNameplate(typeMap, item);
            PutNameplate(ws, images, npUrl1, r, 6, npType1, 7);
            PutNameplate(ws, images, npUrl2, r, 8, npType2, 9);
            Set(ws, r, 10, item.SAP_order_NO);
            Set(ws, r, 11, item.materialNo);
            Set(ws, r, 12, item.materialName);
            // 数量 / 净重 / 毛重：数值输入；箱数/托数/重量/体积：Excel 公式（改数后可重算）
            WriteCustomsCalcRow(ws, r, item);
            Set(ws, r, 14, FormatPacking(item));
            Set(ws, r, 17, item.Carton_Size);
            Set(ws, r, 18, ExportPalletSizeText(item));
            Set(ws, r, 21, ExportPalletizingText(item));

            Set(ws, r, 28, item.Pallet_code);
            Set(ws, r, 29, item.emit);
            Set(ws, r, 31, item.packing_unit);
            Set(ws, r, 32, item.Shipping_heads_up);
            Set(ws, r, 33, item.PIcotract_code);
            Set(ws, r, 34, item.PI_Material_Name);
            Set(ws, r, 35, CustomsAndPackingService.NormalizeSampleType(item.sample_type));
        }

        var totalRow = dataNpoi + lists.Count;
        var firstExcel = dataNpoi + 1; // 数据首行 Excel 行号
        var lastExcel = dataNpoi + lists.Count;
        WriteCustomsTotalFormulas(ws, totalRow, firstExcel, lastExcel, main);
        Set(ws, totalRow, 29, main.all_emit);
        HideCustomsHelperColumns(ws);

        var desc =
            $"总计:{Num(main.all_box_qty)}箱/{Num(main.all_Pallet_qty)}托/{main.all_emit}箱散发/{Num(main.all_total_gross_weight)}KG/{Num(main.all_volume)}m³{main.Shipping_method}出运";
        Set(ws, totalRow + 1, 11, desc);
        Set(ws, 0, 0, title);

        MergeSame(ws, lists.Select(x => x.ClientNo).ToList(), [1], dataNpoi + 1);
        MergeSame(ws, lists.Select(x => x.Client_poNo).ToList(), [4], dataNpoi + 1);
        MergeSame(ws, lists.Select(x => x.packing_unit).ToList(), [31], dataNpoi + 1);
        MergeSame(ws, lists.Select(x => x.Shipping_heads_up).ToList(), [32], dataNpoi + 1);
        MergeSame(ws, lists.Select(x => x.PIcotract_code).ToList(), [33], dataNpoi + 1);

        if (HasUrl(lists[0].Customer_outer_box_logo))
            TryPicture(ws, images, lists[0].Customer_outer_box_logo, dataNpoi + lists.Count / 2, 1);
    }

    private async Task FillCustomerAsync(
        IXLWorksheet ws,
        ZyqdCustomsAndPackingModel main,
        List<ZyqdCustomsAndPackingModel> lists,
        Dictionary<string, byte[]> images,
        CancellationToken ct)
    {
        const int dataNpoi = 4;
        lists = lists.OrderByDescending(x => x.Client_poNo).ToList();
        EnsureRows(ws, dataNpoi + 1, lists.Count);

        var invoiceNos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lists.Count; i++)
        {
            var item = lists[i];
            var r = dataNpoi + i;
            if (!string.IsNullOrWhiteSpace(item.PIcotract_code))
                invoiceNos.Add(item.PIcotract_code.Trim());

            Set(ws, r, 0, (i + 1).ToString(CultureInfo.InvariantCulture));
            SetText(ws, r, 1, item.Client_poNo);
            Set(ws, r, 2, item.materialName);
            Set(ws, r, 3, item.materiaSpecs);
            Set(ws, r, 4, Num(item.qty));
            Set(ws, r, 5, (item.Packing_method ?? "") + "PCS/CTN");
            Set(ws, r, 6, item.Carton_Size);
            Set(ws, r, 7, Num(item.box_qty));
            Set(ws, r, 8, ExportPalletSizeText(item));
            Set(ws, r, 9, Num(ExportDisplayPalletQty(item)));
            Set(ws, r, 10, Num(item.total_Net_weight));
            Set(ws, r, 11, Num(item.total_gross_weight));
            Set(ws, r, 12, item.Pallet_code);
            Set(ws, r, 13, Num(item.volume));
            Set(ws, r, 14, await ResolveBoxLabelAsync(item, prefer2: false, ct));
            Set(ws, r, 15, await ResolveTuoMarkAsync(item, ct));
            _ = images; // 客户模板以文本唛头为主
        }

        var totalRow = dataNpoi + lists.Count;
        Set(ws, totalRow, 4, Num(main.all_qty));
        Set(ws, totalRow, 7, Num(main.all_box_qty));
        Set(ws, totalRow, 9, Num(main.all_Pallet_qty));
        Set(ws, totalRow, 10, Num(main.all_total_Net_weight));
        Set(ws, totalRow, 11, Num(main.all_total_gross_weight));
        Set(ws, totalRow, 13, Num(main.all_volume));

        if (lists.Count > 1)
            MergeSame(ws, lists.Select(x => x.Client_poNo).ToList(), [1], dataNpoi + 1);

        var invoice = await ResolveInvoiceNoAsync(invoiceNos, ct);
        if (!string.IsNullOrWhiteSpace(invoice))
            Set(ws, 2, 15, "INVOICE_NO:" + invoice);
    }

    private async Task FillProductAsync(
        IXLWorksheet ws,
        ZyqdCustomsAndPackingModel main,
        List<ZyqdCustomsAndPackingModel> lists,
        Dictionary<string, byte[]> images,
        CancellationToken ct)
    {
        const int dataNpoi = 2;
        EnsureRows(ws, dataNpoi + 1, lists.Count);

        var title = BuildTitle(main, lists);
        var typeMap = await LoadNameplateTypeMapAsync(lists, ct);
        for (var i = 0; i < lists.Count; i++)
        {
            var item = lists[i];
            var r = dataNpoi + i;

            if (!TryPicture(ws, images, item.Customer_outer_box_logo, r, 0))
                Set(ws, r, 0, "");
            if (!TryPicture(ws, images, item.Tuo_Mark_url, r, 1))
                Set(ws, r, 1, item.Tuo_Mark);
            if (!TryPicture(ws, images, item.Box_label_url, r, 2))
                Set(ws, r, 2, await ResolveBoxLabelAsync(item, prefer2: false, ct));
            if (!TryPicture(ws, images, item.Box_label_url2, r, 3))
                Set(ws, r, 3, await ResolveBoxLabelAsync(item, prefer2: true, ct));

            Set(ws, r, 4, item.Client_poNo);
            Set(ws, r, 5, item.materialModel);
            Set(ws, r, 6, item.SAP_order_NO);
            // H/I/J/K：铭牌1、类型1、铭牌2、类型2；其后物料列整体 +2
            var (npUrl1, npType1, npUrl2, npType2) = LookupNameplate(typeMap, item);
            PutNameplate(ws, images, npUrl1, r, 7, npType1, 8);
            PutNameplate(ws, images, npUrl2, r, 9, npType2, 10);
            Set(ws, r, 11, item.materialNo);
            Set(ws, r, 12, item.materialName);
            Set(ws, r, 13, Num(item.qty));
            Set(ws, r, 14, FormatPacking(item));
            Set(ws, r, 15, Num(item.box_qty));
            Set(ws, r, 17, item.Carton_Size);

            Set(ws, r, 16, Num(ExportDisplayPalletQty(item)));
            Set(ws, r, 18, ExportPalletSizeText(item));
            Set(ws, r, 19, ExportPalletizingText(item));

            Set(ws, r, 20, Num(item.Pallet_weight));
            Set(ws, r, 21, Num(item.Net_weight));
            Set(ws, r, 22, Num(item.gross_weight));
            Set(ws, r, 23, Num(item.total_Net_weight));
            Set(ws, r, 24, Num(item.total_gross_weight));
            Set(ws, r, 25, Num(item.volume));
            Set(ws, r, 26, item.Pallet_code);
            Set(ws, r, 27, item.emit);
        }

        var totalRow = dataNpoi + lists.Count;
        Set(ws, totalRow, 13, Num(main.all_qty));
        Set(ws, totalRow, 15, Num(main.all_box_qty));
        Set(ws, totalRow, 16, Num(main.all_Pallet_qty));
        Set(ws, totalRow, 23, Num(main.all_total_Net_weight));
        Set(ws, totalRow, 24, Num(main.all_total_gross_weight));
        Set(ws, totalRow, 25, Num(main.all_volume));
        Set(ws, totalRow, 27, main.all_emit);
        Set(ws, 0, 0, title);

        if (lists.Count > 1)
            MergeSame(ws, lists.Select(x => x.Pallet_code).ToList(), [1], dataNpoi + 1);
    }

    /// <summary>
    /// 内销生产装箱单（模板 wwwroot/Templates/内销/装箱单模板-生产.xlsx）：
    /// 21 列，第 3 行为数据行，第 4 行为 *TOTAL 合计行（插行后随之下移）。
    /// A 客户外箱标志 / B 箱唛1 / C 箱唛2 / D 铭牌1 / E 铭牌1类型 / F 铭牌2 / G 铭牌2类型 /
    /// H 客户PO号 / I 客户型号 / J SAP订单号 / K SAP物料代码 / L 物料名称 / M 数量 /
    /// N 打包方式 / O 箱数 / P 纸箱尺寸 / Q 净重 / R 毛重 / S 总净重 / T 总毛重 / U 体积 / V 备注。
    /// </summary>
    private async Task FillDomesticProductAsync(
        IXLWorksheet ws,
        ZyqdCustomsAndPackingModel main,
        List<ZyqdCustomsAndPackingModel> lists,
        Dictionary<string, byte[]> images,
        CancellationToken ct)
    {
        const int dataNpoi = 2; // Excel row 3
        EnsureRows(ws, dataNpoi + 1, lists.Count);
        EnsureDomesticRemarkColumn(ws, dataNpoi + 1, dataNpoi + lists.Count + 1);

        var title = BuildDomesticTitle(main, lists);
        var typeMap = await LoadNameplateTypeMapAsync(lists, ct, domestic: true);
        for (var i = 0; i < lists.Count; i++)
        {
            var item = lists[i];
            var r = dataNpoi + i;

            // A 客户外箱标志
            if (!TryPicture(ws, images, item.Customer_outer_box_logo, r, 0))
            {
                var logoRaw = (item.Customer_outer_box_logo ?? "").Trim();
                Set(ws, r, 0, string.Equals(logoRaw, "N/A", StringComparison.OrdinalIgnoreCase) ? "N/A" : "");
            }

            // B 箱唛1 / C 箱唛2
            if (!TryPicture(ws, images, item.Box_label_url, r, 1))
                Set(ws, r, 1, await ResolveBoxLabelAsync(item, prefer2: false, ct, domestic: true));
            if (!TryPicture(ws, images, item.Box_label_url2, r, 2))
                Set(ws, r, 2, await ResolveBoxLabelAsync(item, prefer2: true, ct, domestic: true));

            // D 铭牌1 图片（无图写「无」）、E 铭牌1类型；F 铭牌2 图片、G 铭牌2类型。
            // 内销基础数据不少铭牌是 WPS 内嵌图片公式（=DISPIMG(...)）取不到图片本体，
            // 但类型已维护，类型列仍按类型输出，避免工艺信息丢失。
            var (npUrl1, npType1, npUrl2, npType2) = LookupNameplate(typeMap, item);
            PutNameplate(ws, images, npUrl1, r, 3, npType1, 4);
            PutNameplate(ws, images, npUrl2, r, 5, npType2, 6);

            Set(ws, r, 7, item.Client_poNo); // H 客户PO号
            // I 客户型号：内销基础数据常填在 materiaCust，materialModel 为空时回退
            Set(ws, r, 8, FirstNonBlank(item.materialModel, item.materiaCust));
            Set(ws, r, 9, item.SAP_order_NO); // J *SAP订单号
            Set(ws, r, 10, item.materialNo);  // K *SAP物料代码
            Set(ws, r, 11, item.materialName); // L *物料名称
            // 输入列写数值；箱数/总净重/总毛重/体积写 Excel 公式，改数量后可重算（内销不涉及托盘）。
            WriteDomesticCalcRow(ws, r, item);
            Set(ws, r, 13, FormatPacking(item));    // N 打包方式
            Set(ws, r, 15, item.Carton_Size);       // P 纸箱尺寸
            Set(ws, r, 21, item.Remark);            // V 备注 Notes
        }

        var totalRow = dataNpoi + lists.Count;
        var firstExcel = dataNpoi + 1;
        var lastExcel = dataNpoi + lists.Count;
        WriteDomesticTotalFormulas(ws, totalRow, firstExcel, lastExcel, main);
        HideCustomsHelperColumns(ws);
        Set(ws, 0, 0, title);
    }

    /// <summary>内销明细：数量/净重/毛重写数值，箱数/总净重/总毛重/体积写公式（不涉及托盘）。</summary>
    private void WriteDomesticCalcRow(IXLWorksheet ws, int npoiRow, ZyqdCustomsAndPackingModel item)
    {
        var excelRow = npoiRow + 1;
        var packing = ParsePositiveLocal(item.Packing_method, 1);

        // 隐藏辅助列：打包数、纸箱尺寸拆分
        SetNum(ws, npoiRow, HelperPack, packing, "0.######");
        WriteSizeHelpers(ws, npoiRow, HelperCartonW, item.Carton_Size);

        SetNum(ws, npoiRow, 12, item.qty, "General");      // M 数量
        SetNum(ws, npoiRow, 16, item.Net_weight, "0.00");  // Q 净重
        SetNum(ws, npoiRow, 17, item.gross_weight, "0.00"); // R 毛重

        var m = $"M{excelRow}";
        var q = $"Q{excelRow}";
        var r = $"R{excelRow}";
        var ax = ColLetter(HelperPack + 1) + excelRow;
        var bj = ColLetter(HelperCartonW + 1) + excelRow;
        var bk = ColLetter(HelperCartonW + 2) + excelRow;
        var bl = ColLetter(HelperCartonW + 3) + excelRow;

        // O 箱数 = CEILING(数量/打包, 1)
        SetFormula(ws, npoiRow, 14,
            $"IFERROR(CEILING({m}/{ax},1),0)", item.box_qty);
        // S 总净重 = ROUND(数量/打包*净重, 2)
        SetFormula(ws, npoiRow, 18,
            $"IFERROR(ROUND({m}/{ax}*{q},2),0)", item.total_Net_weight, "0.00");
        // T 总毛重 = ROUND(数量/打包*毛重, 2)，内销不加托盘重
        SetFormula(ws, npoiRow, 19,
            $"IFERROR(ROUND({m}/{ax}*{r},2),0)", item.total_gross_weight, "0.00");
        // U 体积 = CEILING(箱数*纸箱长*宽*高 / 1e9, 0.01)
        SetFormula(ws, npoiRow, 20,
            $"IFERROR(CEILING(O{excelRow}*{bj}*{bk}*{bl}/1000000000,0.01),0)",
            item.volume, "0.00");
    }

    /// <summary>
    /// 内销模板的「备注」列（V）是后加的：模板只有 V2 表头，数据行/合计行没有 V 单元格，
    /// 列宽和 V1 合并也未包含 V 列。这里补齐列宽、标题合并范围，并把 V 列样式对齐左侧 U 列，
    /// 避免导出的备注列没有边框。
    /// </summary>
    private static void EnsureDomesticRemarkColumn(IXLWorksheet ws, int firstDataExcelRow, int totalExcelRow)
    {
        const int remarkCol = 22; // V
        const int headerExcelRow = 2;

        ws.Column(remarkCol).Width = 40;

        // 标题行合并范围从 A1:U1 扩到 A1:V1，V1 样式对齐 U1
        ws.Cell(1, remarkCol).Style = ws.Cell(1, remarkCol - 1).Style;
        var oldTitle = ws.Range(1, 1, 1, remarkCol - 1);
        if (oldTitle.IsMerged()) oldTitle.Unmerge();
        ws.Range(1, 1, 1, remarkCol).Merge();

        // 表头 V2：模板是后加的，没有边框/底色，复制 U2 的样式并居中
        var headerCell = ws.Cell(headerExcelRow, remarkCol);
        headerCell.Style = ws.Cell(headerExcelRow, remarkCol - 1).Style;
        headerCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerCell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        // 明细行：复制 U 列样式补边框，备注自动换行
        for (var r = firstDataExcelRow; r < totalExcelRow; r++)
        {
            var cell = ws.Cell(r, remarkCol);
            cell.Style = ws.Cell(r, remarkCol - 1).Style;
            cell.Style.Alignment.WrapText = true;
        }

        // 合计行：补上与 U 列一致的边框
        ws.Cell(totalExcelRow, remarkCol).Style = ws.Cell(totalExcelRow, remarkCol - 1).Style;
    }

    private void WriteDomesticTotalFormulas(
        IXLWorksheet ws,
        int totalNpoiRow,
        int firstExcelRow,
        int lastExcelRow,
        ZyqdCustomsAndPackingModel main)
    {
        SetFormula(ws, totalNpoiRow, 12, $"SUM(M{firstExcelRow}:M{lastExcelRow})", main.all_qty, "General");
        SetFormula(ws, totalNpoiRow, 14, $"SUM(O{firstExcelRow}:O{lastExcelRow})", main.all_box_qty);
        SetFormula(ws, totalNpoiRow, 18, $"SUM(S{firstExcelRow}:S{lastExcelRow})", main.all_total_Net_weight, "0.00");
        SetFormula(ws, totalNpoiRow, 19, $"SUM(T{firstExcelRow}:T{lastExcelRow})", main.all_total_gross_weight, "0.00");
        SetFormula(ws, totalNpoiRow, 20, $"SUM(U{firstExcelRow}:U{lastExcelRow})", main.all_volume, "0.00");
    }

    private static string BuildDomesticTitle(ZyqdCustomsAndPackingModel main, List<ZyqdCustomsAndPackingModel> lists)
    {
        var client = (main.ClientName ?? "").Trim();
        var sap = string.Join("+", lists
            .Select(x => (x.SAP_order_NO ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        var title = client;
        if (sap.Length > 0)
            title = title.Length > 0 ? title + " " + sap : sap;
        return title + "  装箱单";
    }

    private static string? FirstNonBlank(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                return v.Trim();
        }
        return null;
    }

    private async Task<string?> ResolveInvoiceNoAsync(HashSet<string> invoiceNos, CancellationToken ct)
    {
        if (invoiceNos.Count == 0) return null;
        var candidates = await _db.CotractPis.AsNoTracking()
            .Where(x => x.deleteSigh != "X" && x.INVOICE_NO != null && invoiceNos.Contains(x.INVOICE_NO))
            .Where(x => x.var6 == "标准订单"
                        || x.var6 == "贸易订单（1300）"
                        || x.var6 == "贸易订单（1300-2001）"
                        || x.var6 == "寄售订单（1300-2001）")
            .OrderByDescending(x => x.TOTAL)
            .Select(x => x.INVOICE_NO)
            .FirstOrDefaultAsync(ct);
        return candidates;
    }

    private async Task<string?> ResolveBoxLabelAsync(
        ZyqdCustomsAndPackingModel item, bool prefer2, CancellationToken ct, bool domestic = false)
    {
        var stored = prefer2 ? item.Box_label2 : item.Box_label;
        if (string.IsNullOrWhiteSpace(stored))
            return stored;

        var client = (item.ClientNo ?? "").Trim();
        var mat = (item.materialNo ?? "").Trim();
        if (client.Length == 0 || mat.Length == 0)
            return stored;

        var query = _db.CotractBases.AsNoTracking()
            .Where(x => x.ClientNo == client && x.materialNo == mat
                && (x.deleteSigh == null || x.deleteSigh != "X"));
        query = domestic
            ? CotractBaseService.ApplyDomesticBaseScope(query)
            : CotractBaseService.ApplyExternalBaseScope(query);
        var bas = await query.FirstOrDefaultAsync(ct);
        if (bas is null) return stored;
        var raw = prefer2 ? bas.Box_label2 : bas.Box_label;
        return string.IsNullOrWhiteSpace(raw) ? stored : raw;
    }

    /// <summary>报关/生产导出前：有铭牌图但合同基础缺类型、或类型仍为旧值「打印贴纸」的行。</summary>
    public async Task<IReadOnlyList<NameplateTypeExportIssue>> FindMissingNameplateTypesAsync(
        string? documentGuid, CancellationToken ct = default)
    {
        var lists = await _db.CustomsAndPackings.AsNoTracking()
            .Where(x => x.DocumentGuid == documentGuid && x.deleteSigh != "X")
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        if (lists.Count == 0) return [];
        var domestic = CustomsAndPackingService.IsDomestic(lists[0]);
        await _base.ApplyPackingBasicDataAsync(lists, ct, domestic);
        return await FindMissingNameplateTypesAsync(lists, ct, domestic);
    }

    public async Task<IReadOnlyList<NameplateTypeExportIssue>> FindMissingNameplateTypesAsync(
        List<ZyqdCustomsAndPackingModel> lists, CancellationToken ct = default, bool domestic = false)
    {
        var map = await LoadNameplateTypeMapAsync(lists, ct, domestic);
        var issues = new List<NameplateTypeExportIssue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in lists)
        {
            var key = NameplateTypeKey(item.ClientNo, item.materialNo);
            map.TryGetValue(key, out var info);
            if (info is null) continue;
            var client = (item.ClientNo ?? "").Trim();
            var mat = (item.materialNo ?? "").Trim();

            // 以合同基础当前图片为准，装箱明细里残留的旧图片路径不再触发缺类型
            CollectNameplateIssues(key, client, mat, info, issues, seen);
        }

        return issues;
    }

    /// <summary>
    /// 装箱单保存前（编辑页内存数据，尚未落库）：明细在 ApplyPackingBasicDataAsync 之后
    /// 已带出合同基础当前的铭牌图片与类型。有铭牌图但未维护类型，或类型仍是旧值
    /// 「打印贴纸」时返回问题清单；未匹配到合同基础（BaseId=0）的行不检查。
    /// </summary>
    /// <param name="legacyOnly">true=只查旧值「打印贴纸」（保存时用）；false=缺类型+旧值都查（导出时用）。</param>
    public static IReadOnlyList<NameplateTypeExportIssue> FindNameplateTypeIssues(
        string? clientNo, IList<CustomsAndPackingLineDto> lines, bool legacyOnly = false)
    {
        if (lines.Count == 0) return [];
        var client = (clientNo ?? "").Trim();
        var issues = new List<NameplateTypeExportIssue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (line.BaseId <= 0) continue;
            var mat = (line.materialNo ?? "").Trim();
            var key = NameplateTypeKey(client, mat);
            if (key.Length == 0) continue;

            CheckSlot(key, client, mat, line.BaseId, line.nameplate_url, line.nameplate_type, 1, issues, seen, legacyOnly);
            CheckSlot(key, client, mat, line.BaseId, line.nameplate_url2, line.nameplate_type2, 2, issues, seen, legacyOnly);
        }
        return issues;
    }

    private static void CheckSlot(
        string key, string client, string mat, int baseId,
        string? url, string? type, int slot,
        List<NameplateTypeExportIssue> issues, HashSet<string> seen, bool legacyOnly = false)
    {
        if (!HasUrl(url)) return;
        var field = slot == 1 ? "铭牌1类型" : "铭牌2类型";
        if (string.IsNullOrWhiteSpace(type))
        {
            if (!legacyOnly && seen.Add(key + "|" + slot))
                issues.Add(new NameplateTypeExportIssue(client, mat, field, baseId));
        }
        else if (NameplateTypes.IsLegacy(type))
        {
            if (seen.Add(key + "|" + slot + "|legacy"))
                issues.Add(new NameplateTypeExportIssue(client, mat, field, baseId, IsLegacy: true));
        }
    }

    private static void CollectNameplateIssues(
        string key, string client, string mat, NameplateInfo info,
        List<NameplateTypeExportIssue> issues, HashSet<string> seen)
    {
        CheckSlot(key, client, mat, info.BaseId ?? 0, info.Url1, info.Type1, 1, issues, seen);
        CheckSlot(key, client, mat, info.BaseId ?? 0, info.Url2, info.Type2, 2, issues, seen);
    }

    public static string FormatNameplateTypeIssues(IReadOnlyList<NameplateTypeExportIssue> issues)
    {
        if (issues.Count == 0) return "";
        var lines = issues.Take(8)
            .Select(x => x.IsLegacy
                ? $"客户 {x.ClientNo} / 物料 {x.MaterialNo}：{x.MissingField}仍为旧值「打印贴纸」"
                : $"客户 {x.ClientNo} / 物料 {x.MaterialNo}：缺{x.MissingField}")
            .ToList();
        if (issues.Count > 8)
            lines.Add($"…等共 {issues.Count} 处");
        var anyLegacy = issues.Any(x => x.IsLegacy);
        var anyMissing = issues.Any(x => !x.IsLegacy);
        var head = (anyMissing, anyLegacy) switch
        {
            (true, true) => "有铭牌图片但未维护铭牌类型，或类型仍为旧值「打印贴纸」，请先到合同基础数据补全：\n",
            (true, false) => "有铭牌图片但未维护铭牌类型，请先到合同基础数据补全：\n",
            _ => "铭牌类型仍为旧值「打印贴纸」，请先到合同基础数据改为「打印贴纸(贴产品)」或「打印贴纸(贴内盒)」：\n"
        };
        return head + string.Join("\n", lines);
    }

    /// <summary>按客户+物料从合同基础批量取铭牌图片和类型。</summary>
    private async Task<Dictionary<string, NameplateInfo>> LoadNameplateTypeMapAsync(
        List<ZyqdCustomsAndPackingModel> lists, CancellationToken ct, bool domestic = false)
    {
        var clientNos = lists.Select(x => (x.ClientNo ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        var matNos = lists.Select(x => (x.materialNo ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (clientNos.Count == 0 || matNos.Count == 0)
            return new Dictionary<string, NameplateInfo>(StringComparer.OrdinalIgnoreCase);

        var query = _db.CotractBases.AsNoTracking()
            .Where(x => x.ClientNo != null && x.materialNo != null
                        && clientNos.Contains(x.ClientNo) && matNos.Contains(x.materialNo)
                        && (x.deleteSigh == null || x.deleteSigh != "X"));
        query = domestic
            ? CotractBaseService.ApplyDomesticBaseScope(query)
            : CotractBaseService.ApplyExternalBaseScope(query);

        var rows = await query
            .Select(x => new
            {
                x.Id, x.ClientNo, x.materialNo,
                x.nameplate_url, x.nameplate_url2, x.nameplate_type, x.nameplate_type2
            })
            .ToListAsync(ct);

        var map = new Dictionary<string, NameplateInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            var key = NameplateTypeKey(r.ClientNo, r.materialNo);
            if (key.Length == 0 || map.ContainsKey(key)) continue;
            map[key] = new NameplateInfo(
                r.Id,
                CleanImageUrl(r.nameplate_url),
                NameplateTypes.Normalize(r.nameplate_type),
                CleanImageUrl(r.nameplate_url2),
                NameplateTypes.Normalize(r.nameplate_type2));
        }

        return map;
    }

    private static string NameplateTypeKey(string? clientNo, string? materialNo)
    {
        var c = (clientNo ?? "").Trim();
        var m = (materialNo ?? "").Trim();
        return c.Length == 0 || m.Length == 0 ? "" : c + "\u001f" + m;
    }

    private static (string? Url1, string? Type1, string? Url2, string? Type2) LookupNameplate(
        Dictionary<string, NameplateInfo> map, ZyqdCustomsAndPackingModel item)
    {
        var key = NameplateTypeKey(item.ClientNo, item.materialNo);
        if (key.Length > 0 && map.TryGetValue(key, out var info))
            return (info.Url1, info.Type1, info.Url2, info.Type2);
        // 合同基础没有对应行时，保留装箱明细原有图片，避免老数据丢图
        return (CleanImageUrl(item.nameplate_url), null, CleanImageUrl(item.nameplate_url2), null);
    }

    /// <summary>写铭牌图（无图写「无」）及对应类型（无图不写类型）。</summary>
    private void PutNameplate(
        IXLWorksheet ws,
        Dictionary<string, byte[]> images,
        string? url,
        int npoiRow,
        int imgCol,
        string? type,
        int typeCol)
    {
        var hasImg = TryPicture(ws, images, url, npoiRow, imgCol);
        if (!hasImg)
            Set(ws, npoiRow, imgCol, "无");
        Set(ws, npoiRow, typeCol, hasImg ? type : null);
    }

    private async Task<string?> ResolveTuoMarkAsync(ZyqdCustomsAndPackingModel item, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(item.Tuo_Mark))
            return item.Tuo_Mark;
        var client = (item.ClientNo ?? "").Trim();
        var mat = (item.materialNo ?? "").Trim();
        if (client.Length == 0 || mat.Length == 0)
            return item.Tuo_Mark;
        var bas = await _db.CotractBases.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ClientNo == client && x.materialNo == mat
                && (x.deleteSigh == null || x.deleteSigh != "X"), ct);
        return string.IsNullOrWhiteSpace(bas?.Tuo_Mark) ? item.Tuo_Mark : bas.Tuo_Mark;
    }

    private static string BuildTitle(ZyqdCustomsAndPackingModel main, List<ZyqdCustomsAndPackingModel> lists)
    {
        var title = (main.Customer_destination_country ?? "") + "  " + (main.ClientName ?? "") + " ";
        foreach (var sap in lists.Select(x => (x.SAP_order_NO ?? "").Trim()).Where(x => x.Length > 0).Distinct())
        {
            if (!title.Contains(sap, StringComparison.Ordinal))
                title += sap + "+";
        }
        return title.TrimEnd('+') + "  装箱单";
    }

    private static string FormatPacking(ZyqdCustomsAndPackingModel item)
    {
        var baseText = (item.Packing_method ?? "") + (item.Packing_method_unit ?? "");
        if (string.IsNullOrWhiteSpace(item.var1) || item.var1 == "0")
            return baseText;
        if (Math.Abs(item.box_qty - 1) < 0.0001)
            return baseText;
        return baseText + "\n" + item.var1 + item.Packing_method_unit;
    }

    /// <summary>
    /// 导出用托盘尺寸（尾托=拼托余量，尺寸由业务填写）：
    /// 整托≠0：有尾托尺寸 → 托盘尺寸+尾托尺寸；无 → 托盘尺寸；
    /// 整托=0：有尾托尺寸 → 只出尾托尺寸；无 → 都不显示。
    /// 拼托挂靠行始终不显示。
    /// </summary>
    private static string? ExportPalletSizeText(ZyqdCustomsAndPackingModel item)
    {
        if (CustomsAndPackingCalc.IsMergeMember(item.var8))
            return "";

        var hasTail = !string.IsNullOrWhiteSpace(item.var2);
        var hasFull = !string.IsNullOrWhiteSpace(item.Pallet_Size);

        if (item.Pallet_qty != 0)
        {
            if (hasTail && hasFull)
                return item.Pallet_Size + "\n" + item.var2;
            if (hasTail)
                return item.var2;
            return item.Pallet_Size;
        }

        // 整托数 = 0
        return hasTail ? item.var2 : "";
    }

    /// <summary>
    /// 打托方式列：拼托挂靠行导出尾托打托说明（var4）；其它行与页面一致。
    /// </summary>
    private static string ExportPalletizingText(ZyqdCustomsAndPackingModel item)
    {
        if (CustomsAndPackingCalc.IsMergeMember(item.var8))
            return (item.var4 ?? "").Trim();

        if (!string.IsNullOrWhiteSpace(item.var2))
        {
            var full = item.Pallet_qty == 0
                ? ""
                : $"{item.palletizing_method}{item.palletizing_method_unit} {Num(item.Pallet_qty)}托\n";
            return full + item.var4 + item.palletizing_method_unit + " 1托";
        }

        var dd = item.Pallet_qty == 0
            ? ""
            : $"{item.palletizing_method}{item.palletizing_method_unit} {Num(item.Pallet_qty)}托";
        if (!string.IsNullOrWhiteSpace(item.var4))
            dd = string.IsNullOrEmpty(dd) ? item.var4 : dd + "\n" + item.var4;
        return dd ?? "";
    }

    private static double ExportDisplayPalletQty(ZyqdCustomsAndPackingModel item)
        => CustomsAndPackingCalc.DisplayPalletQty(CustomsAndPackingService.ToLineDto(item, 0));

    private static void EnsureRows(IXLWorksheet ws, int templateExcelRow, int count)
    {
        if (count <= 1) return;
        var extra = count - 1;
        var templateHeight = ws.Row(templateExcelRow).Height;
        ws.Row(templateExcelRow).InsertRowsBelow(extra);
        var src = ws.Range(templateExcelRow, 1, templateExcelRow, ws.LastColumnUsed()?.ColumnNumber() ?? 40);
        for (var i = 0; i < extra; i++)
        {
            src.CopyTo(ws.Cell(templateExcelRow + 1 + i, 1));
            // CopyTo 只复制单元格样式不复制行高，模板第 3 行高度（200.1）需手动带到新增行，
            // 否则后续明细行回落到默认高度、表格错位
            ws.Row(templateExcelRow + 1 + i).Height = templateHeight;
        }
    }

    private static void MergeSame(IXLWorksheet ws, List<string?> keys, int[] npoiCols, int excelStartRow)
    {
        if (keys.Count <= 1) return;
        var i = 0;
        while (i < keys.Count)
        {
            var j = i + 1;
            while (j < keys.Count && string.Equals(keys[i] ?? "", keys[j] ?? "", StringComparison.Ordinal))
                j++;
            if (j - i > 1 && !string.IsNullOrWhiteSpace(keys[i]))
            {
                foreach (var c in npoiCols)
                {
                    var col = c + 1;
                    var range = ws.Range(excelStartRow + i, col, excelStartRow + j - 1, col);
                    if (!range.Cells().Any(cell => cell.IsMerged()))
                        range.Merge();
                }
            }
            i = j;
        }
    }

    private async Task<Dictionary<string, byte[]>> DownloadImagesAsync(
        List<ZyqdCustomsAndPackingModel> lists, CancellationToken ct)
    {
        var paths = lists
            .SelectMany(x => new[]
            {
                x.Customer_outer_box_logo, x.Tuo_Mark_url, x.Box_label_url, x.Box_label_url2,
                x.nameplate_url, x.nameplate_url2
            })
            .Where(HasUrl)
            .Select(p => LegacyFileUrl.Resolve(p, _imageBase))
            .Where(u => u.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return result;

        var http = _httpFactory.CreateClient(LegacyHttpClient);
        var bag = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(paths.Select(async url =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var bytes = await TryDownloadAsync(http, url, ct);
                if (bytes is { Length: > 0 })
                    bag[url] = bytes;
            }
            finally { gate.Release(); }
        }));
        foreach (var kv in bag)
            result[kv.Key] = kv.Value;
        return result;
    }

    private static async Task<byte[]?> TryDownloadAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length > 0 ? bytes : null;
        }
        catch { return null; }
    }

    private bool TryPicture(
        IXLWorksheet ws, Dictionary<string, byte[]> images, string? path, int npoiRow, int npoiCol)
    {
        if (!HasUrl(path)) return false;
        var url = LegacyFileUrl.Resolve(path, _imageBase);
        if (!images.TryGetValue(url, out var bytes))
            return false;

        try
        {
            using var ms = new MemoryStream(bytes);
            var format = DetectPictureFormat(bytes);
            var name = "pk_" + Guid.NewGuid().ToString("N")[..8];
            var pic = format == XLPictureFormat.Unknown
                ? ws.AddPicture(ms, name)
                : ws.AddPicture(ms, format, name);

            // 原图优先（上限 200×160），必要时撑开列/行，再居中放入单元格
            const double pxPerColChar = 7.0;
            const double pad = 6;
            const double maxPxW = 200;
            const double maxPxH = 160;
            const double maxColChars = 255;
            const double maxRowPts = 409;

            var xlRow = npoiRow + 1;
            var xlCol = npoiCol + 1;
            var cell = ws.Cell(xlRow, xlCol);

            var imgW = Math.Max(1.0, pic.OriginalWidth);
            var imgH = Math.Max(1.0, pic.OriginalHeight);
            var scale = Math.Min(1.0, Math.Min(maxPxW / imgW, maxPxH / imgH));
            imgW *= scale;
            imgH *= scale;

            var needCol = (imgW + 2 * pad) / pxPerColChar;
            var needRow = (imgH + 2 * pad) * 72.0 / 96.0;
            if (needCol > maxColChars || needRow > maxRowPts)
            {
                var lim = Math.Min(
                    maxColChars * pxPerColChar / (imgW + 2 * pad),
                    maxRowPts * 96.0 / 72.0 / (imgH + 2 * pad));
                imgW *= lim;
                imgH *= lim;
                needCol = (imgW + 2 * pad) / pxPerColChar;
                needRow = (imgH + 2 * pad) * 72.0 / 96.0;
            }

            if (ws.Column(xlCol).Width < needCol)
                ws.Column(xlCol).Width = needCol;
            if (ws.Row(xlRow).Height < needRow)
                ws.Row(xlRow).Height = needRow;

            var cellW = ws.Column(xlCol).Width * pxPerColChar;
            var cellH = ws.Row(xlRow).Height * 96.0 / 72.0;
            var finalW = Math.Max(1, (int)Math.Round(imgW));
            var finalH = Math.Max(1, (int)Math.Round(imgH));
            var ox = Math.Max(0, (int)Math.Round((cellW - finalW) / 2.0));
            var oy = Math.Max(0, (int)Math.Round((cellH - finalH) / 2.0));
            pic.MoveTo(cell, ox, oy, cell, ox + finalW, oy + finalH);
            return true;
        }
        catch { return false; }
    }

    private static XLPictureFormat DetectPictureFormat(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8) return XLPictureFormat.Jpeg;
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return XLPictureFormat.Png;
        if (bytes.Length >= 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return XLPictureFormat.Gif;
        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D) return XLPictureFormat.Bmp;
        return XLPictureFormat.Unknown;
    }

    private static bool HasUrl(string? path) => !LegacyFileUrl.IsBlankOrPlaceholder(path);

    private static void Set(IXLWorksheet ws, int npoiRow, int npoiCol, string? value)
    {
        var cell = ws.Cell(npoiRow + 1, npoiCol + 1);
        cell.Style.NumberFormat.Format = "@";
        cell.SetValue(value ?? "");
    }

    private static void SetText(IXLWorksheet ws, int npoiRow, int npoiCol, string? value)
        => Set(ws, npoiRow, npoiCol, value);

    /// <param name="numFmt">
    /// Excel 数字格式。勿用 <c>0.##</c>（整数常显示成「1000.」带尾点）；
    /// 计数用 <c>0</c>，重量体积用 <c>0.00</c>。
    /// </param>
    private static void SetNum(IXLWorksheet ws, int npoiRow, int npoiCol, double value, string numFmt = "0")
    {
        var cell = ws.Cell(npoiRow + 1, npoiCol + 1);
        cell.Style.NumberFormat.Format = numFmt;
        cell.Value = value;
    }

    private void SetFormula(
        IXLWorksheet ws, int npoiRow, int npoiCol, string formulaA1, double cachedValue, string numFmt = "0")
    {
        var cell = ws.Cell(npoiRow + 1, npoiCol + 1);
        cell.Style.NumberFormat.Format = numFmt;
        cell.FormulaA1 = formulaA1.StartsWith('=') ? formulaA1 : "=" + formulaA1;
        if (double.IsFinite(cachedValue))
        {
            var addr = cell.Address.ToStringRelative();
            var bang = addr.LastIndexOf('!');
            if (bang >= 0)
                addr = addr[(bang + 1)..];
            _formulaCache.Add((addr, cachedValue));
        }
    }

    /// <summary>
    /// 报关明细：输入写数值，结果写公式（对齐 CustomsAndPackingCalc）。
    /// 隐藏辅助列：打包数/打托数/拼托标记/尺寸拆分。
    /// </summary>
    private void WriteCustomsCalcRow(IXLWorksheet ws, int npoiRow, ZyqdCustomsAndPackingModel item)
    {
        var excelRow = npoiRow + 1;
        var dto = CustomsAndPackingService.ToLineDto(item, 0);
        var packing = ParsePositiveLocal(item.Packing_method, 1);
        var palletizing = ParsePositiveLocal(item.palletizing_method, 1);
        var hasTail = string.IsNullOrWhiteSpace(item.var2) ? 0 : 1;
        var mergeMember = CustomsAndPackingCalc.IsMergeMember(item.var8) ? 1 : 0;
        var shared = CustomsAndPackingCalc.NeedsSharedPalletSlot(dto) ? 1 : 0;
        var emit = ParseDoubleLocal(item.emit);

        // 辅助列（Excel 50+）：改数时公式依赖这些
        SetNum(ws, npoiRow, HelperPack, packing);
        SetNum(ws, npoiRow, HelperPalletizing, palletizing);
        SetNum(ws, npoiRow, HelperHasTail, hasTail);
        SetNum(ws, npoiRow, HelperMergeMember, mergeMember);
        SetNum(ws, npoiRow, HelperSharedSlot, shared);
        SetNum(ws, npoiRow, HelperEmit, emit);

        // 拼托成员：体积不算整托/尾托尺寸
        WriteSizeHelpers(ws, npoiRow, HelperPalletW,
            mergeMember == 1 ? null : item.Pallet_Size);
        WriteSizeHelpers(ws, npoiRow, HelperTailW,
            mergeMember == 1 ? null : item.var2);
        WriteSizeHelpers(ws, npoiRow, HelperCartonW, item.Carton_Size);

        // 可见输入
        SetNum(ws, npoiRow, 13, item.qty);                    // N 数量
        SetNum(ws, npoiRow, 23, item.Net_weight, "0.00");     // X 净重
        SetNum(ws, npoiRow, 24, item.gross_weight, "0.00");   // Y 毛重

        var n = $"N{excelRow}";
        var x = $"X{excelRow}";
        var y = $"Y{excelRow}";
        var p = $"P{excelRow}";
        var t = $"T{excelRow}";
        var w = $"W{excelRow}";
        var ax = ColLetter(HelperPack + 1) + excelRow;
        var ay = ColLetter(HelperPalletizing + 1) + excelRow;
        var az = ColLetter(HelperHasTail + 1) + excelRow;
        var ba = ColLetter(HelperMergeMember + 1) + excelRow;
        var bb = ColLetter(HelperSharedSlot + 1) + excelRow;
        var bc = ColLetter(HelperEmit + 1) + excelRow;
        var bd = ColLetter(HelperPalletW + 1) + excelRow;
        var be = ColLetter(HelperPalletH + 1) + excelRow;
        var bf = ColLetter(HelperPalletD + 1) + excelRow;
        var bg = ColLetter(HelperTailW + 1) + excelRow;
        var bh = ColLetter(HelperTailH + 1) + excelRow;
        var bi = ColLetter(HelperTailD + 1) + excelRow;
        var bj = ColLetter(HelperCartonW + 1) + excelRow;
        var bk = ColLetter(HelperCartonH + 1) + excelRow;
        var bl = ColLetter(HelperCartonD + 1) + excelRow;

        // P 箱数 = CEILING(数量/打包)
        SetFormula(ws, npoiRow, 15,
            $"IFERROR(CEILING({n}/{ax},1),0)", item.box_qty);
        // T 整托 = FLOOR(箱数/打托)
        SetFormula(ws, npoiRow, 19,
            $"IFERROR(FLOOR({p}/{ay},1),0)", item.Pallet_qty);
        // U 余箱
        SetFormula(ws, npoiRow, 20,
            $"IFERROR(MOD({p},{ay}),0)", ParseDoubleLocal(item.var3));
        // Q 显示托数（拼托成员=0；否则整托+尾托+拼托主补位）
        SetFormula(ws, npoiRow, 16,
            $"IF({ba}=1,0,IF({t}+{az}>0,{t}+{az},IF({bb}=1,1,0)))",
            ExportDisplayPalletQty(item));
        // W 托重 = 整托*15 +（非拼托成员且有尾托/补位时 +15）
        SetFormula(ws, npoiRow, 22,
            $"IF({ba}=1,{t}*{CustomsAndPackingCalc.KgPerPallet},{t}*{CustomsAndPackingCalc.KgPerPallet}+IF(OR({az}=1,{bb}=1),{CustomsAndPackingCalc.KgPerPallet},0))",
            item.Pallet_weight, "0.00");
        // Z 总净重
        SetFormula(ws, npoiRow, 25,
            $"IFERROR(ROUND({n}/{ax}*{x},2),0)", item.total_Net_weight, "0.00");
        // AA 总毛重
        SetFormula(ws, npoiRow, 26,
            $"IFERROR(ROUND({n}/{ax}*{y}+{w},2),0)", item.total_gross_weight, "0.00");
        // AB 体积（mm³→m³，向上取两位）；整托=0 且拼托主补位时按 1 托计
        SetFormula(ws, npoiRow, 27,
            $"IFERROR(CEILING((IF({t}>0,{t},IF({bb}=1,1,0))*{bd}*{be}*{bf}+IF({az}=1,{bg}*{bh}*{bi},0)+{bc}*{bj}*{bk}*{bl})/1000000000,0.01),0)",
            item.volume, "0.00");
    }

    private void WriteCustomsTotalFormulas(
        IXLWorksheet ws,
        int totalNpoiRow,
        int firstExcelRow,
        int lastExcelRow,
        ZyqdCustomsAndPackingModel main)
    {
        SetFormula(ws, totalNpoiRow, 13, $"SUM(N{firstExcelRow}:N{lastExcelRow})", main.all_qty);
        SetFormula(ws, totalNpoiRow, 15, $"SUM(P{firstExcelRow}:P{lastExcelRow})", main.all_box_qty);
        SetFormula(ws, totalNpoiRow, 16, $"SUM(Q{firstExcelRow}:Q{lastExcelRow})", main.all_Pallet_qty);
        SetFormula(ws, totalNpoiRow, 25, $"SUM(Z{firstExcelRow}:Z{lastExcelRow})", main.all_total_Net_weight, "0.00");
        SetFormula(ws, totalNpoiRow, 26, $"SUM(AA{firstExcelRow}:AA{lastExcelRow})", main.all_total_gross_weight, "0.00");
        SetFormula(ws, totalNpoiRow, 27, $"SUM(AB{firstExcelRow}:AB{lastExcelRow})", main.all_volume, "0.00");
    }

    private static void HideCustomsHelperColumns(IXLWorksheet ws)
    {
        for (var c = HelperPack + 1; c <= HelperCartonD + 1; c++)
            ws.Column(c).Hide();
    }

    private static void WriteSizeHelpers(IXLWorksheet ws, int npoiRow, int startNpoiCol, string? size)
    {
        // 尺寸用常规小数，避免 0.## 整数尾点
        const string fmt = "0.######";
        if (TryParseSizeLocal(size, out var a, out var b, out var c))
        {
            SetNum(ws, npoiRow, startNpoiCol, a, fmt);
            SetNum(ws, npoiRow, startNpoiCol + 1, b, fmt);
            SetNum(ws, npoiRow, startNpoiCol + 2, c, fmt);
        }
        else
        {
            SetNum(ws, npoiRow, startNpoiCol, 0, fmt);
            SetNum(ws, npoiRow, startNpoiCol + 1, 0, fmt);
            SetNum(ws, npoiRow, startNpoiCol + 2, 0, fmt);
        }
    }

    // 隐藏辅助列（0-based npoi）：打包、打托、尾托标记、拼托成员、补位托、散发、尺寸
    private const int HelperPack = 49;
    private const int HelperPalletizing = 50;
    private const int HelperHasTail = 51;
    private const int HelperMergeMember = 52;
    private const int HelperSharedSlot = 53;
    private const int HelperEmit = 54;
    private const int HelperPalletW = 55;
    private const int HelperPalletH = 56;
    private const int HelperPalletD = 57;
    private const int HelperTailW = 58;
    private const int HelperTailH = 59;
    private const int HelperTailD = 60;
    private const int HelperCartonW = 61;
    private const int HelperCartonH = 62;
    private const int HelperCartonD = 63;

    private static string ColLetter(int excelCol1Based)
    {
        var n = excelCol1Based;
        var s = "";
        while (n > 0)
        {
            n--;
            s = (char)('A' + n % 26) + s;
            n /= 26;
        }
        return s;
    }

    private static double ParsePositiveLocal(string? text, double fallback)
    {
        if (!double.TryParse((text ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n)
            && !double.TryParse((text ?? "").Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out n))
            return fallback;
        return n > 0 ? n : fallback;
    }

    private static double ParseDoubleLocal(string? text)
    {
        if (double.TryParse((text ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var n))
            return n;
        if (double.TryParse((text ?? "").Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out n))
            return n;
        return 0;
    }

    private static bool TryParseSizeLocal(string? size, out double a, out double b, out double c)
    {
        a = b = c = 0;
        var parts = (size ?? "").Split(['*', '/', '×', 'x', 'X', '-', ' '],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return false;
        if (double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out a)
            && double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out b)
            && double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out c))
            return true;
        return double.TryParse(parts[0], NumberStyles.Any, CultureInfo.CurrentCulture, out a)
               && double.TryParse(parts[1], NumberStyles.Any, CultureInfo.CurrentCulture, out b)
               && double.TryParse(parts[2], NumberStyles.Any, CultureInfo.CurrentCulture, out c);
    }

    private static string Num(double n)
        => n.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Sanitize(string? s)
    {
        var t = (s ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            t = t.Replace(c, '_');
        return t;
    }
}
