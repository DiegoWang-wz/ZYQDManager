using System.Globalization;
using ClosedXML.Excel;
using ClosedXML.Excel.Drawings;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels.Quotation;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 报价单 Excel 填充（对齐老系统 SetQuotationPDF），再交给 LibreOffice 转 PDF。
/// 明细最多 4 档阶梯价，分别写在连续规格行右侧（与旧系统一致）。
/// </summary>
public class QuotationExcelService
{
    private const string LegacyHttpClient = "LegacyFiles";
    /// <summary>产品首行写入的 NPOI 0 基行号（= Excel 第 19 行，模板整体上移一行后表头在 Excel 18 行）。</summary>
    private const int DetailStartNpoi = 18;
    /// <summary>表格表头所在 Excel 行（序号/产品编号/规格描述/数量/价格…），跨页时重复打印。</summary>
    private const int TableHeaderExcelRow = 18;
    private const int PictureRows = 6;
    /// <summary>非基础规格字段换行显示宽度（中文计 2、英文计 1）。</summary>
    private const int ExtraSpecMaxDisplayWidth = 85;

    private static readonly string[] TypeOrder =
    [
        QuotationBaseTypes.Motor,
        QuotationBaseTypes.Remote,
        QuotationBaseTypes.CB,
        QuotationBaseTypes.PR,
        QuotationBaseTypes.Accessory,
    ];

    private readonly IWebHostEnvironment _env;
    private readonly IHttpClientFactory _httpFactory;
    private readonly string _imageBase;

    public QuotationExcelService(
        IWebHostEnvironment env,
        IHttpClientFactory httpFactory,
        IOptions<LegacyFilesOptions> legacyFiles)
    {
        _env = env;
        _httpFactory = httpFactory;
        _imageBase = legacyFiles.Value.ResolvedBaseUrl();
    }

    public async Task<byte[]> BuildAsync(
        ZyqdQuotationMainModel main,
        IReadOnlyList<QuotationDetailLineDto> details,
        string lang,
        string? sellerMail = null,
        string? sellerTel = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(main);
        lang = NormalizeLang(lang);

        var path = ResolveTemplatePath(lang);
        var images = await DownloadImagesAsync(main, details, ct);

        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        FillHeader(ws, main, lang, sellerMail, sellerTel);

        var ordered = details
            .Where(d => !string.IsNullOrWhiteSpace(d.Part_No))
            .OrderBy(d => TypeIndex(d.ItemType))
            .ThenBy(d => d.SortOrder)
            .ThenBy(d => d.Id)
            .ToList();

        var ctx = new WriteContext(ws, images);
        foreach (var item in ordered)
            WriteItem(ctx, item, lang, main.currencyUnit);

        PlaceSignature(ctx, main.signature_url);
        ApplyPrintLayout(ws);
        ctx.CompleteBlocks(ExcelPagination.LastTableRow(ws));
        ApplyPagination(ws, ctx);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static string DownloadExcelName(ZyqdQuotationMainModel main, string lang)
    {
        var no = Sanitize(main.Quota_No);
        if (no.Length == 0) no = "报价单";
        return $"{no}-{NormalizeLang(lang)}.xlsx";
    }

    public static string DownloadPdfName(ZyqdQuotationMainModel main, string lang)
    {
        var name = DownloadExcelName(main, lang);
        return name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
            ? name[..^5] + ".pdf"
            : name + ".pdf";
    }

    public static string NormalizeLang(string? lang)
    {
        var t = (lang ?? "").Trim().ToUpperInvariant();
        return t is "EN" or "DE" or "ZH" ? t : "ZH";
    }

    private string ResolveTemplatePath(string lang)
    {
        var webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? Path.Combine(_env.ContentRootPath, "wwwroot")
            : _env.WebRootPath;
        var dir = Path.Combine(webRoot, "Templates");
        var preferred = lang == "ZH" ? "报价单中文模板.xlsx" : "报价单英文模板.xlsx";
        var path = Path.Combine(dir, preferred);
        if (File.Exists(path))
            return path;

        if (Directory.Exists(dir))
        {
            var key = lang == "ZH" ? "中文" : "英文";
            var hit = Directory.GetFiles(dir, "*.xlsx")
                .FirstOrDefault(f => Path.GetFileName(f).Contains("报价", StringComparison.OrdinalIgnoreCase)
                                     && Path.GetFileName(f).Contains(key, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit;
        }

        throw new FileNotFoundException("未找到报价单模板，请确认文件在 wwwroot/Templates/" + preferred);
    }

    private void FillHeader(
        IXLWorksheet ws, ZyqdQuotationMainModel main, string lang, string? sellerMail, string? sellerTel)
    {
        var zh = lang == "ZH";
        var mail = (sellerMail ?? "").Trim();
        var tel = (sellerTel ?? "").Trim();

        if (lang == "DE")
        {
            Set(ws, 2, 0, "JIECANG Europe GmbH");
            Set(ws, 3, 0, "Heerdterbuschstr. 10，Halle 10");
            Set(ws, 4, 0, "41460 Neuss");
        }

        Set(ws, 5, 0, zh ? "邮箱:" + mail : "Mail:" + mail);
        Set(ws, 6, 0, zh ? "联系电话:" + tel : "Tel:" + tel);
        Set(ws, 8, 17, main.Quota_No);
        Set(ws, 9, 17, main.DATE);

        // 模板整体上移一行后，客户信息从 Excel 第 11 行（NPOI 10）开始；表头在 Excel 18 行、产品从 19 行起
        Set(ws, 10, 0, (zh ? "名称:" : "Client:") + (main.ClientName ?? ""));
        Set(ws, 11, 0, (zh ? "地址:" : "Address:") + (main.Address ?? ""));
        Set(ws, 12, 0, "Tel:" + (main.Tel ?? ""));
        Set(ws, 13, 0, (zh ? "邮箱:" : "Mail:") + (main.Mail ?? ""));
        Set(ws, 14, 0, (zh ? "联系人:" : "Attn:") + (main.Attn ?? ""));

        if (lang == "EN")
        {
            var unit = (main.currencyUnit ?? "").Trim();
            var rate = main.rate ?? "";
            var pair = unit switch
            {
                "€" => "EUR/CNY",
                "CAD" => "CAD/CNY",
                _ => "USD/CNY",
            };
            Set(ws, 24, 2, $"{pair} exchange rate :{rate}, the price will be kept if the flutuation change within ±3%");
        }
    }

    private void WriteItem(WriteContext ctx, QuotationDetailLineDto item, string lang, string? currencyUnit)
    {
        var type = QuotationBaseTypes.Normalize(item.ItemType);
        switch (type)
        {
            case QuotationBaseTypes.Motor:
                WriteMotor(ctx, item, lang, currencyUnit);
                break;
            case QuotationBaseTypes.Remote:
                WriteRemote(ctx, item, lang, currencyUnit);
                break;
            case QuotationBaseTypes.CB:
                WriteCb(ctx, item, lang, currencyUnit);
                break;
            case QuotationBaseTypes.PR:
                WritePr(ctx, item, lang, currencyUnit);
                break;
            default:
                WriteAccessory(ctx, item, lang, currencyUnit);
                break;
        }
    }

    private void WriteMotor(WriteContext ctx, QuotationDetailLineDto item, string lang, string? currencyUnit)
    {
        var L = Labels.For(lang);
        var pictureStart = ctx.Row + 1;
        BeginProduct(ctx, out var seq);

        WriteSpecRow(ctx, seq, item.Part_No, L.RatedTorque + item.Rated_torque, item, currencyUnit, priceTier: 1);
        TryAddPicture(ctx, pictureStart, item.Quotation_logo);
        WriteSpecRow(ctx, null, null, L.RatedSpeed + item.Rated_speed, item, currencyUnit, priceTier: 2);

        var power = L.PowerSupply + item.Power_supply;
        var powerLines = SplitDisplay(power, 50);
        if (powerLines.Length >= 2)
        {
            WriteSpecRow(ctx, null, null, powerLines[0], item, currencyUnit, priceTier: 3);
            WriteSpecRow(ctx, null, null, powerLines[1]);
        }
        else
        {
            WriteSpecRow(ctx, null, null, power, item, currencyUnit, priceTier: 3);
        }

        WriteSpecRow(ctx, null, null, L.RatedPower + item.Rated_Power, item, currencyUnit, priceTier: 4);
        WriteSpecRow(ctx, null, null, L.RatedCurrent + item.Rated_Current);
        WriteSpecRow(ctx, null, null, L.NoiseDba + item.Noise_dBA);
        WriteSpecRow(ctx, null, null, L.MotorLength + item.Motor_Length);
        WriteSpecRow(ctx, null, null, L.TubeDiameter + item.Tube_diameter);

        WriteExtraSpecRows(ctx, L.BatteryCapacity, item.Battery_Capacity);
        WriteExtraSpecRows(ctx, L.Exclude, item.Exclude_text);
        WriteExtraSpecRows(ctx, L.Note, item.Note);

        EnsurePictureSpace(ctx, pictureStart, item.Quotation_logo);
        WriteBlank(ctx);
    }

    private void WriteRemote(WriteContext ctx, QuotationDetailLineDto item, string lang, string? currencyUnit)
    {
        var L = Labels.For(lang);
        var pictureStart = ctx.Row + 1;
        BeginProduct(ctx, out var seq);

        var remote = L.RemoteType + item.Remote_controller_type;
        var remoteLines = SplitDisplay(remote, 50);
        if (remoteLines.Length >= 2)
        {
            WriteSpecRow(ctx, seq, item.Part_No, remoteLines[0], item, currencyUnit, priceTier: 1);
            TryAddPicture(ctx, pictureStart, item.Quotation_logo);
            WriteSpecRow(ctx, null, null, remoteLines[1], item, currencyUnit, priceTier: 2);
            WriteSpecRow(ctx, null, null, L.BatteryType + item.Battery_Type, item, currencyUnit, priceTier: 3);
            WriteSpecRow(ctx, null, null, L.RadioFrequency + item.Radio_Frequency, item, currencyUnit, priceTier: 4);
        }
        else
        {
            WriteSpecRow(ctx, seq, item.Part_No, remote, item, currencyUnit, priceTier: 1);
            TryAddPicture(ctx, pictureStart, item.Quotation_logo);
            WriteSpecRow(ctx, null, null, L.BatteryType + item.Battery_Type, item, currencyUnit, priceTier: 2);
            WriteSpecRow(ctx, null, null, L.RadioFrequency + item.Radio_Frequency, item, currencyUnit, priceTier: 3);
            WriteSpecRow(ctx, null, null, L.WorkingTemperature + item.Working_Temperature, item, currencyUnit, priceTier: 4);
            WriteSpecRow(ctx, null, null, L.NoOfChannels + item.NoOfChannels);
            WriteExtraSpecRows(ctx, L.Note, item.Note);
            EnsurePictureSpace(ctx, pictureStart, item.Quotation_logo);
            WriteBlank(ctx);
            return;
        }
        WriteSpecRow(ctx, null, null, L.WorkingTemperature + item.Working_Temperature);
        WriteSpecRow(ctx, null, null, L.NoOfChannels + item.NoOfChannels);
        WriteExtraSpecRows(ctx, L.Note, item.Note);

        EnsurePictureSpace(ctx, pictureStart, item.Quotation_logo);
        WriteBlank(ctx);
    }

    private void WriteCb(WriteContext ctx, QuotationDetailLineDto item, string lang, string? currencyUnit)
    {
        var L = Labels.For(lang);
        var pictureStart = ctx.Row + 1;
        BeginProduct(ctx, out var seq);

        WriteSpecRow(ctx, seq, item.Part_No, L.RatedVoltage + item.Rated_Voltage, item, currencyUnit, priceTier: 1);
        TryAddPicture(ctx, pictureStart, item.Quotation_logo);
        WriteSpecRow(ctx, null, null, L.Size + item.Size, item, currencyUnit, priceTier: 2);
        WriteSpecRow(ctx, null, null, L.RatedPowerStr + item.Rated_Power, item, currencyUnit, priceTier: 3);
        WriteSpecRow(ctx, null, null, L.NoOfActuator + item.No_Of_Actuator, item, currencyUnit, priceTier: 4);
        WriteSpecRow(ctx, null, null, L.OutputControl + item.Output_Control);
        WriteSpecRow(ctx, null, null, L.Sensor + item.Sensor);
        WriteSpecRow(ctx, null, null, L.ProtectionDegree + item.Protection_Degree);
        WriteExtraSpecRows(ctx, L.Note, item.Note);

        EnsurePictureSpace(ctx, pictureStart, item.Quotation_logo);
        WriteBlank(ctx);
    }

    private void WritePr(WriteContext ctx, QuotationDetailLineDto item, string lang, string? currencyUnit)
    {
        var L = Labels.For(lang);
        var pictureStart = ctx.Row + 1;
        BeginProduct(ctx, out var seq);

        WriteSpecRow(ctx, seq, item.Part_No, L.MaxLoading + item.Max_Loading, item, currencyUnit, priceTier: 1);
        WriteSpecRow(ctx, null, null, L.MaxStroke + item.Max_Stroke, item, currencyUnit, priceTier: 2);
        WriteSpecRow(ctx, null, null, L.ProtectionDegree2 + item.Protection_Degree2, item, currencyUnit, priceTier: 3);
        WriteSpecRow(ctx, null, null, L.Noise + item.Noise, item, currencyUnit, priceTier: 4);
        WriteExtraSpecRows(ctx, L.Note, item.Note);

        WriteBlank(ctx);
        EnsurePictureSpace(ctx, pictureStart, item.Quotation_logo);
        TryAddPicture(ctx, pictureStart, item.Quotation_logo);
    }

    private void WriteAccessory(WriteContext ctx, QuotationDetailLineDto item, string lang, string? currencyUnit)
    {
        var L = Labels.For(lang);
        var pictureStart = ctx.Row + 1;
        BeginProduct(ctx, out var seq);

        WriteSpecRow(ctx, seq, item.Part_No, L.Adaptor + item.adaptor, item, currencyUnit, priceTier: 1);

        var nextTier = 2;
        foreach (var line in SplitLabeledDisplay(L.Note, item.Note, ExtraSpecMaxDisplayWidth))
        {
            var tier = nextTier <= 4 ? nextTier : 0;
            WriteSpecRow(ctx, null, null, line, item, currencyUnit, priceTier: tier);
            if (nextTier <= 4) nextTier++;
        }

        for (; nextTier <= 4; nextTier++)
        {
            if ((item.GetQty(nextTier) ?? 0) > 0)
                WriteSpecRow(ctx, null, null, "", item, currencyUnit, priceTier: nextTier);
        }

        WriteBlank(ctx);
        EnsurePictureSpace(ctx, pictureStart, item.Quotation_logo);
        TryAddPicture(ctx, pictureStart, item.Quotation_logo);
    }

    private static void BeginProduct(WriteContext ctx, out string seq)
    {
        // 分页在所有产品写完后再按块计算（块内绝不拆分），这里只记录块的起始行
        ctx.BeginBlock();
        ctx.ProductCount++;
        seq = ctx.ProductCount.ToString("00");
    }

    private static void WriteSpecRow(
        WriteContext ctx,
        string? seq,
        string? partNo,
        string? spec,
        QuotationDetailLineDto? item = null,
        string? currencyUnit = null,
        int priceTier = 0)
    {
        ctx.InsertBlankAfter();
        if (!string.IsNullOrWhiteSpace(seq))
            Set(ctx.Ws, ctx.Row, 0, seq);
        if (!string.IsNullOrWhiteSpace(partNo))
            Set(ctx.Ws, ctx.Row, 1, partNo);
        if (!string.IsNullOrWhiteSpace(spec))
            Set(ctx.Ws, ctx.Row, 7, spec);

        if (priceTier is >= 1 and <= 4 && item is not null && (item.GetQty(priceTier) ?? 0) > 0)
            WritePrice(ctx.Ws, ctx.Row, item, currencyUnit, priceTier);

        ctx.Advance();
    }

    private static void WriteBlank(WriteContext ctx)
    {
        ctx.InsertBlankAfter();
        ctx.Advance();
    }

    /// <summary>
    /// 非基础规格：按 ExtraSpecMaxDisplayWidth 换行；续行用空格对齐到「字段名:」之后，避免看成新字段。
    /// </summary>
    private static void WriteExtraSpecRows(WriteContext ctx, string label, string? value)
    {
        foreach (var line in SplitLabeledDisplay(label, value, ExtraSpecMaxDisplayWidth))
            WriteSpecRow(ctx, null, null, line);
    }

    /// <summary>
    /// 首行 = 标签 + 内容；续行 = 与标签等显示宽度的空格 + 内容（对齐到冒号后）。
    /// </summary>
    private static string[] SplitLabeledDisplay(string label, string? value, int maxDisplayWidth)
    {
        label ??= "";
        value = value ?? "";
        if (string.IsNullOrWhiteSpace(value))
            return [];

        if (GetDisplayWidth(label + value) <= maxDisplayWidth)
            return [label + value];

        var labelW = GetDisplayWidth(label);
        var contentBudget = Math.Max(1, maxDisplayWidth - labelW);
        var chunks = SplitDisplay(value, contentBudget);
        if (chunks.Length == 0)
            return [label];

        // Excel 中文环境下半角空格偏窄，续行用全角空格对齐「字段名:」后的内容起点
        var indent = BuildLabelIndent(label);
        var result = new List<string>(chunks.Length) { label + chunks[0] };
        for (var i = 1; i < chunks.Length; i++)
            result.Add(indent + chunks[i]);
        return result.ToArray();
    }

    /// <summary>按标签各字符宽度生成缩进：汉字用全角空格，其余用半角空格。</summary>
    private static string BuildLabelIndent(string label)
    {
        if (string.IsNullOrEmpty(label))
            return "";
        var sb = new System.Text.StringBuilder(label.Length);
        foreach (var ch in label)
            sb.Append(ch > 127 ? '\u3000' : ' ');
        return sb.ToString();
    }

    private static void WritePrice(
        IXLWorksheet ws, int npoiRow, QuotationDetailLineDto item, string? currencyUnit, int tier = 1)
    {
        var unit = (currencyUnit ?? "").Trim();
        Set(ws, npoiRow, 14, FmtQty(item.GetQty(tier)) + " PCS");
        Set(ws, npoiRow, 16, unit + FormatMoney(item.GetPrice(tier)));
        Set(ws, npoiRow, 18, FormatDiscount(item.GetDiscount(tier)) + "%");
        Set(ws, npoiRow, 20, unit + FormatMoney(item.GetAmount(tier)));
    }

    private void PlaceSignature(WriteContext ctx, string? signatureUrl)
    {
        ctx.BeginFooterBlock();
        var npoiRow = ctx.Row + 12;
        // 对齐老系统签字锚点（约 3 行高），避免签名图过大压住签章区文字
        TryAddPicture(ctx, npoiRow, signatureUrl, maxWidth: 90, maxHeight: 48);
    }

    /// <summary>
    /// 插入图片：在可用区域内等比缩放（对齐老系统 InsertImageToExcel 保比例），不强制方形拉伸。
    ///
    /// 可用区域默认按模板算，不再写死 200×160：
    /// 纵向 = 预留的 <see cref="PictureRows"/> 行（约 110px），横向 = 锚点 C 列到规格文字 H 列之前的 C~G 列宽。
    /// 图片是浮动对象（MoveTo 只锚左上角），尺寸一旦超过预留区就会盖住下面产品的型号/规格行。
    /// 签名图单独传 maxWidth/maxHeight（90×48），不走这里。
    /// </summary>
    private void TryAddPicture(WriteContext ctx, int npoiRow, string? path, int? maxWidth = null, int? maxHeight = null)
    {
        var url = LegacyFileUrl.Resolve(path, _imageBase);
        if (url.Length == 0 || !ctx.Images.TryGetValue(url, out var bytes))
            return;

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var format = DetectPictureFormat(bytes);
            var name = $"qimg_{ctx.PicSeq++}";
            var pic = format == XLPictureFormat.Unknown
                ? ctx.Ws.AddPicture(ms, name)
                : ctx.Ws.AddPicture(ms, format, name);
            var cell = ctx.Ws.Cell(npoiRow + 1, 2); // npoi col 1
            pic.MoveTo(cell);

            var imgW = Math.Max(1.0, pic.OriginalWidth);
            var imgH = Math.Max(1.0, pic.OriginalHeight);
            var limitW = maxWidth ?? PictureAreaWidthPx(ctx.Ws);
            var limitH = maxHeight ?? PictureAreaHeightPx(ctx.Ws);
            var scale = Math.Min(1.0, Math.Min(limitW / imgW, limitH / imgH));
            var w = Math.Max(1, (int)Math.Round(imgW * scale));
            var h = Math.Max(1, (int)Math.Round(imgH * scale));
            pic.WithSize(w, h);
        }
        catch
        {
            // 单张图失败不影响整份导出
        }
    }

    /// <summary>
    /// 产品图片的横向可用宽度：锚点所在的 C 列到规格文字所在的 H 列之前（C~G）。
    /// 列宽按模板实际值换算成像素（Calibri 11 下 1 个字符 ≈ 7px，另加 5px 内边距），再留 4px 余量。
    /// </summary>
    private static int PictureAreaWidthPx(IXLWorksheet ws)
    {
        var px = 0.0;
        for (var col = 3; col <= 7; col++) // C/D/E/F/G
            px += ws.Column(col).Width * 7 + 5;
        return Math.Max(40, (int)Math.Floor(px) - 4);
    }

    /// <summary>
    /// 产品图片的纵向可用高度：<see cref="PictureRows"/> 行 × 模板默认行高。
    /// 模板行高是 14.25pt（≈19px），6 行约 114px；再留 4px 余量，图片就不会压到下一个产品。
    /// </summary>
    private static int PictureAreaHeightPx(IXLWorksheet ws)
    {
        var rowPt = ws.RowHeight > 0 ? ws.RowHeight : 14.25;
        var px = PictureRows * rowPt * 96.0 / 72.0;
        return Math.Max(30, (int)Math.Floor(px) - 4);
    }

    private static void EnsurePictureSpace(WriteContext ctx, int pictureStartNpoi, string? logo)
    {
        if (LegacyFileUrl.IsBlankOrPlaceholder(logo))
            return;
        var need = (pictureStartNpoi + PictureRows) - ctx.Row;
        while (need-- > 0)
            WriteBlank(ctx);
    }

    /// <summary>
    /// 按产品块分页：表头行（含第 18 行表格列头）与首个产品块绑定，每个产品的全部行不可拆，
    /// 页脚/签章块也不可拆。容量用模板页边距与列宽估算。
    /// 不用打印标题行（它会让「只剩页脚」的页也印表头），而是只给续页上有产品的断点插入一份表头副本。
    /// 分页符落在块首行之前（Excel 行号 = 块首行 - 1），不会再把产品拦腰截断。
    /// </summary>
    private static void ApplyPagination(IXLWorksheet ws, WriteContext ctx)
    {
        if (ctx.Blocks.Count == 0)
            return;
        var capacity = ExcelPagination.EstimatePageCapacity(ws, ExcelPagination.DefaultPageSafety);
        if (capacity <= 0)
            return;

        var lastRow = ExcelPagination.LastTableRow(ws);
        var firstBlockEnd = ctx.Blocks[0].EndExcelRow;
        var units = new List<ExcelPagination.PageUnit>();
        // 表头（公司抬头、客户信息、感谢语 + 表格列头）与首个产品块同页
        units.Add(new ExcelPagination.PageUnit(1, firstBlockEnd,
            ExcelPagination.MeasureRowHeights(ws, 1, firstBlockEnd)));
        for (var i = 1; i < ctx.Blocks.Count; i++)
        {
            var (start, end) = ctx.Blocks[i];
            units.Add(new ExcelPagination.PageUnit(start, end,
                ExcelPagination.MeasureRowHeights(ws, start, end)));
        }

        var productBlocks = ctx.Blocks
            .Take(Math.Max(0, ctx.Blocks.Count - 1))
            .Select(b => b.StartExcelRow)
            .ToHashSet();
        var headerHeight = ExcelPagination.MeasureRowHeights(ws, TableHeaderExcelRow, TableHeaderExcelRow);

        // 续页以产品块开头时会插入一份表头副本，可用高度要扣掉表头高度；只剩页脚的页不插表头，按整页容量算
        double CapacityForPage(int startRow) => startRow > firstBlockEnd && productBlocks.Contains(startRow)
            ? Math.Max(0, capacity - headerHeight)
            : capacity;

        var breaks = ExcelPagination.ComputePageBreaks(
            units, capacity, firstRow: 1, lastRow, capacityForPage: CapacityForPage);
        if (breaks.Count == 0)
            return;

        var breaksNeedingHeader = breaks
            .Where(b => productBlocks.Contains(b + 1))
            .ToList();

        // 从后往前插，避免前面的插入行号变化影响后面的断点；分页符在断点行之后，插入不会改变断点位置
        var headerInsertRows = breaksNeedingHeader
            .Select(b => b + 1)
            .OrderBy(r => r)
            .ToList();
        for (var i = breaksNeedingHeader.Count - 1; i >= 0; i--)
        {
            var breakRow = breaksNeedingHeader[i];
            ws.Row(breakRow + 1).InsertRowsAbove(1);
            var headerRow = ws.Row(breakRow + 1);
            for (var c = 1; c <= 21; c++)
            {
                var src = ws.Cell(TableHeaderExcelRow, c);
                var dst = headerRow.Cell(c);
                dst.Style = src.Style;
                dst.SetValue(src.GetFormattedString());
            }
            headerRow.Height = headerHeight;
        }

        // 插入表头行会把其后所有行下移，分页符位置也要同步加上前面已插入的行数
        foreach (var breakRow in breaks)
        {
            var shift = headerInsertRows.Count(r => r <= breakRow);
            ws.PageSetup.AddHorizontalPageBreak(breakRow + shift);
        }
    }

    private static void ApplyPrintLayout(IXLWorksheet ws)
    {
        var ps = ws.PageSetup;
        ps.PaperSize = XLPaperSize.A4Paper;
        ps.PageOrientation = XLPageOrientation.Portrait;
        ps.PagesWide = 1;
        ps.PagesTall = 0;
        ps.Margins.Top = 0.7;
        ps.Margins.Bottom = 0.7;
        ps.Margins.Left = 0.4;
        ps.Margins.Right = 0.4;
        ps.Margins.Header = 0.3;
        ps.Margins.Footer = 0.3;
    }

    private async Task<Dictionary<string, byte[]>> DownloadImagesAsync(
        ZyqdQuotationMainModel main,
        IReadOnlyList<QuotationDetailLineDto> details,
        CancellationToken ct)
    {
        var urls = details.Select(d => d.Quotation_logo)
            .Append(main.signature_url)
            .Select(p => LegacyFileUrl.Resolve(p, _imageBase))
            .Where(u => u.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (urls.Count == 0) return result;

        var http = _httpFactory.CreateClient(LegacyHttpClient);
        using var gate = new SemaphoreSlim(6);
        var bag = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(urls.Select(async url =>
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
            result[kv.Key] = kv.Value;
        return result;
    }

    private static async Task<byte[]?> TryDownloadImageAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength is > 8 * 1024 * 1024) return null;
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

    private static XLPictureFormat DetectPictureFormat(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8) return XLPictureFormat.Jpeg;
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return XLPictureFormat.Png;
        if (bytes.Length >= 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return XLPictureFormat.Gif;
        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D) return XLPictureFormat.Bmp;
        return XLPictureFormat.Unknown;
    }

    /// <summary>NPOI 0-based → ClosedXML 1-based。</summary>
    private static void Set(IXLWorksheet ws, int npoiRow, int npoiCol, string? value)
    {
        var cell = ws.Cell(npoiRow + 1, npoiCol + 1);
        cell.Style.NumberFormat.Format = "@";
        cell.SetValue(value ?? "");
    }

    private static string FormatMoney(decimal? value)
    {
        var n = value ?? 0m;
        return n.ToString("N2", CultureInfo.GetCultureInfo("en-US"));
    }

    private static string FormatDiscount(decimal? value)
        => (value ?? 0m).ToString("0.##", CultureInfo.InvariantCulture);

    private static string FmtQty(decimal? value)
        => (value ?? 0m).ToString("0.##", CultureInfo.InvariantCulture);

    private static int TypeIndex(string? type)
    {
        var t = QuotationBaseTypes.Normalize(type);
        var i = Array.IndexOf(TypeOrder, t);
        return i < 0 ? TypeOrder.Length : i;
    }

    private static string Sanitize(string? s)
    {
        var t = (s ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            t = t.Replace(c, '_');
        return t;
    }

    private static string[] SplitDisplay(string? input, int maxDisplayWidth)
    {
        if (string.IsNullOrEmpty(input))
            return [];
        if (GetDisplayWidth(input) <= maxDisplayWidth)
            return [input];

        var result = new List<string>();
        var remaining = input;
        while (remaining.Length > 0)
        {
            var width = 0;
            var split = 0;
            for (var i = 0; i < remaining.Length; i++)
            {
                width += remaining[i] > 127 ? 2 : 1;
                if (width > maxDisplayWidth) break;
                split = i + 1;
            }
            if (split <= 0) split = 1;
            result.Add(remaining[..split]);
            remaining = remaining[split..];
        }
        return result.ToArray();
    }

    private static int GetDisplayWidth(string s)
    {
        var w = 0;
        foreach (var ch in s)
            w += ch > 127 ? 2 : 1;
        return w;
    }

    private sealed class WriteContext
    {
        public WriteContext(IXLWorksheet ws, Dictionary<string, byte[]> images)
        {
            Ws = ws;
            Images = images;
            Row = DetailStartNpoi;
        }

        public IXLWorksheet Ws { get; }
        public Dictionary<string, byte[]> Images { get; }
        /// <summary>当前写入行（NPOI 0 基，等于 Excel 行号 - 1）。</summary>
        public int Row { get; private set; }
        public int ProductCount { get; set; }
        public int PicSeq { get; set; }

        /// <summary>已写入的不可拆块（Excel 1 基起止行）：每个产品的全部行，最后是页脚/签字块。</summary>
        public List<(int StartExcelRow, int EndExcelRow)> Blocks { get; } = new();

        private int _blockStartNpoi = -1;

        public void BeginBlock()
        {
            CloseBlock();
            _blockStartNpoi = Row;
        }

        public void CloseBlock()
        {
            if (_blockStartNpoi < 0 || Row <= _blockStartNpoi)
                return;
            // Row 是下一个待写行（0 基），已写内容的最后一行是 Excel 行号 Row
            Blocks.Add((_blockStartNpoi + 1, Row));
            _blockStartNpoi = -1;
        }

        public void BeginFooterBlock()
        {
            CloseBlock();
            _blockStartNpoi = Row;
            FooterStartExcelRow = Row + 1;
        }

        /// <summary>页脚块起点（Excel 行号），未调用过 BeginFooterBlock 时为 0。</summary>
        public int FooterStartExcelRow { get; private set; }

        /// <summary>把所有已写内容规整成最后的不可拆块：页脚（含签字图锚点）一直延伸到表格末行。</summary>
        public void CompleteBlocks(int lastRow)
        {
            CloseBlock();
            if (FooterStartExcelRow <= 0)
            {
                FooterStartExcelRow = Row + 1;
            }
            var end = Math.Max(lastRow, FooterStartExcelRow + 12);
            Blocks.Add((FooterStartExcelRow, end));
        }

        public void InsertBlankAfter()
        {
            var excelRow = Row + 1;
            var src = Ws.Row(excelRow);
            src.InsertRowsBelow(1);
            var dst = Ws.Row(excelRow + 1);
            dst.Height = src.Height;
            for (var c = 1; c <= 22; c++)
                dst.Cell(c).Style = src.Cell(c).Style;
        }

        public void Advance()
        {
            Row++;
        }
    }

    private readonly struct Labels
    {
        public required string RatedTorque { get; init; }
        public required string RatedSpeed { get; init; }
        public required string PowerSupply { get; init; }
        public required string RatedPower { get; init; }
        public required string RatedCurrent { get; init; }
        public required string NoiseDba { get; init; }
        public required string MotorLength { get; init; }
        public required string TubeDiameter { get; init; }
        public required string BatteryCapacity { get; init; }
        public required string Exclude { get; init; }
        public required string Note { get; init; }
        public required string RemoteType { get; init; }
        public required string BatteryType { get; init; }
        public required string RadioFrequency { get; init; }
        public required string WorkingTemperature { get; init; }
        public required string NoOfChannels { get; init; }
        public required string Adaptor { get; init; }
        public required string RatedVoltage { get; init; }
        public required string Size { get; init; }
        public required string RatedPowerStr { get; init; }
        public required string NoOfActuator { get; init; }
        public required string OutputControl { get; init; }
        public required string Sensor { get; init; }
        public required string ProtectionDegree { get; init; }
        public required string MaxLoading { get; init; }
        public required string MaxStroke { get; init; }
        public required string ProtectionDegree2 { get; init; }
        public required string Noise { get; init; }

        public static Labels For(string lang)
        {
            var zh = lang == "ZH";
            return new Labels
            {
                RatedTorque = zh ? "扭矩:" : "Rated torque:",
                RatedSpeed = zh ? "转速:" : "Rated speed:",
                PowerSupply = zh ? "供电方式:" : "Power supply:",
                RatedPower = zh ? "额定电压:" : "Rated Power:",
                RatedCurrent = zh ? "额定电流:" : "Rated Current:",
                NoiseDba = zh ? "噪音值:" : "Noise dBA:",
                MotorLength = zh ? "电机长度:" : "Motor Length:",
                TubeDiameter = zh ? "外管尺寸:" : "Tube diameter:",
                BatteryCapacity = zh ? "电池类型:" : "Battery Capacity:",
                Exclude = zh ? "价格排除:" : "Exclude:",
                Note = zh ? "备注:" : "Note:",
                RemoteType = zh ? "遥控器型号:" : "Remote controller type:",
                BatteryType = zh ? "电池型号:" : "Battery Type:",
                RadioFrequency = zh ? "电机频率:" : "Radio Frequency:",
                WorkingTemperature = zh ? "工作温度:" : "Working Temperature:",
                NoOfChannels = zh ? "通道数:" : "No Of Channels:",
                Adaptor = zh ? "配件:" : "adaptor:",
                RatedVoltage = zh ? "额定电压:" : "Rated Voltage:",
                Size = zh ? "尺寸:" : "Size:",
                RatedPowerStr = zh ? "额定功率:" : "Rated Power:",
                NoOfActuator = zh ? "执行器数量:" : "No Of Actuator:",
                OutputControl = zh ? "输出控制:" : "Output Control:",
                Sensor = zh ? "传感器:" : "Sensor:",
                ProtectionDegree = zh ? "防护等级:" : "Protection Degree:",
                MaxLoading = zh ? "最大负载:" : "Max Loading:",
                MaxStroke = zh ? "最大行程:" : "Max Stroke:",
                ProtectionDegree2 = zh ? "防护等级:" : "Protection Degree:",
                Noise = zh ? "噪音:" : "Noise:",
            };
        }
    }
}
