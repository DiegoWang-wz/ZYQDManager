using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 内销合同导出：按 wwwroot/Templates/内销/内销合同模板.xlsx 填值。
///
/// 当前模板（12-15 13:23 版）版式：
///   第 11 行 明细样例行，第 12 行 合计，第 13 行 价税合计；
///   第 15-25 行 条款（15 二、16 三、17 四、18 五、19 五续、20 六、21-23 七分三段、24 八、25 九）；
///   第 27-30 行 供方银行账户；第 32-36 行 签章。
/// 明细多于一行时在 11 行下面插行，下面的块整体下移 (N-1) 行，所以所有坐标都带 shift 偏移。
///
/// 金额单元格写公式（H=F*G、I=G/(1+K)、J=I*F、L=H-J、合计行 SUM），
/// 并把算好的值塞进 &lt;v&gt; 缓存，避免 WPS / LibreOffice 不重算时显示空白。
/// </summary>
public class DomesticContractExcelService
{
    private const string SupplierName = "浙江捷昌线性驱动科技股份有限公司";
    private const string SupplierAddress = "新昌县省级高新技术产业园区";
    private const string SupplierTel = "0575-86297980";
    private const string BankName = "交通银行绍兴分行新昌支行";
    private const string BankAccount = "295 046 100 018 010 079 541";

    /// <summary>模板里明细样例行的行号（Excel 行号，1 起）。</summary>
    private const int ItemRow = 11;

    /// <summary>
    /// 模板第 10 行的表头里带着「（做选项）」「（根据物料号自动产生）」这类编辑批注，
    /// 导出时换成页面上显示的精简表头，避免批注被打进合同。
    /// 含税单价、金额合计两列与模板一致，在括号前换行（单元格样式自带 wrapText）。
    /// </summary>
    private static readonly string[] ColumnHeaders =
    [
        "序号", "名称", "客户型号", "型号", "单位", "数量",
        "含税单价\n（元/台）", "含税合计", "不含税单价", "金额合计\n（不含税）", "税率", "税额"
    ];

    private readonly IWebHostEnvironment _env;
    private readonly List<(string CellRef, double Value)> _formulaCache = new();

    public DomesticContractExcelService(IWebHostEnvironment env)
    {
        _env = env;
    }

    public byte[] Build(ZyqdDomesticContractModel header, List<ZyqdDomesticContractItemModel> items)
    {
        if (items.Count == 0)
            throw new InvalidOperationException("没有可导出的明细");

        _formulaCache.Clear();

        var path = ResolveTemplatePath();
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);

        var count = items.Count;
        var shift = count - 1;
        if (shift > 0)
        {
            ws.Row(ItemRow).InsertRowsBelow(shift);
            for (var i = 1; i <= shift; i++)
            {
                ws.Range(ItemRow, 1, ItemRow, 12).CopyTo(ws.Cell(ItemRow + i, 1));
                ws.Row(ItemRow + i).Height = ws.Row(ItemRow).Height;
            }
        }

        FillHeader(ws, header);
        FillColumnHeaders(ws);
        FillItems(ws, items);

        var sumRow = 12 + shift;
        FillTotalRow(ws, sumRow, header, items);
        FillTerms(ws, shift, header);

        var wordsRow = 13 + shift;
        Set(ws, wordsRow, 1, "价税合计：人民币" + RmbAmountWords.Format(header.TotalInclTax)
                            + $"(￥ {header.TotalInclTax:0.00})");

        FillSignBlock(ws, shift, header);
        KeepTemplatePageSetup(ws);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return EmbedFormulaCachedValues(ms.ToArray(), _formulaCache);
    }

    public static string DownloadName(ZyqdDomesticContractModel header)
    {
        var no = string.IsNullOrWhiteSpace(header.ContractNo) ? "未命名" : header.ContractNo.Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            no = no.Replace(c, '_');
        return $"内销合同  {no}.xlsx";
    }

    public static string DownloadPdfName(ZyqdDomesticContractModel header)
    {
        var name = DownloadName(header);
        return (name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name) + ".pdf";
    }

    private string ResolveTemplatePath()
    {
        var webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? Path.Combine(_env.ContentRootPath, "wwwroot")
            : _env.WebRootPath;
        var path = Path.Combine(webRoot, "Templates", "内销", "内销合同模板.xlsx");
        if (File.Exists(path))
            return path;
        throw new FileNotFoundException("未找到内销合同模板，请确认文件在 wwwroot/Templates/内销/内销合同模板.xlsx");
    }

    private static void FillHeader(IXLWorksheet ws, ZyqdDomesticContractModel header)
    {
        // 第 4/5 行右侧：编号、合同履行地（各自 H:L 合并）
        Set(ws, 4, 8, "编号：" + (header.ContractNo ?? ""));
        Set(ws, 5, 8, "合同履行地：" + Keep(header.PerformancePlace, "浙江新昌县"));
        // 第 5 行左侧：供方（A:F 合并）
        Set(ws, 5, 1, "供方：" + SupplierName);
        // 第 6 行：需方（A:F 合并）
        Set(ws, 6, 1, "需方：" + (header.ClientName ?? ""));
    }

    private static string Keep(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static void FillColumnHeaders(IXLWorksheet ws)
    {
        for (var i = 0; i < ColumnHeaders.Length; i++)
            Set(ws, 10, i + 1, ColumnHeaders[i]);
    }

    /// <summary>
    /// 条款里的供货期（四．，B17）和付款条件（五．，B18）跟着页面走，模板里带批注的示例文字会被覆盖。
    /// 第五条第二段「如需方未能…」在模板里是单独的 B19 行（无编号），属于静态文字，代码不写。
    /// </summary>
    private static void FillTerms(IXLWorksheet ws, int shift, ZyqdDomesticContractModel header)
    {
        Set(ws, 17 + shift, 2, "供货期：" + Keep(header.DeliveryTerm, DomesticContractOptions.DeliveryTerm));
        Set(ws, 18 + shift, 2, "付款条件：" + Keep(header.PaymentTerm, DomesticContractOptions.DefaultPaymentTerm));
    }

    private void FillItems(IXLWorksheet ws, List<ZyqdDomesticContractItemModel> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var row = ItemRow + i;
            var line = items[i];
            DomesticContractCalc.Apply(line);

            Set(ws, row, 1, (i + 1).ToString(CultureInfo.InvariantCulture));
            Set(ws, row, 2, line.MaterialName);
            Set(ws, row, 3, line.ClientModel);
            Set(ws, row, 4, line.Model);
            Set(ws, row, 5, line.Unit);
            SetNumber(ws, row, 6, line.Qty);
            SetNumber(ws, row, 7, line.PriceInclTax);

            SetFormula(ws, row, 8, $"F{row}*G{row}", line.AmountInclTax);
            SetFormula(ws, row, 9, $"G{row}/(1+K{row})", line.PriceExclTax);
            SetFormula(ws, row, 10, $"F{row}*I{row}", line.AmountExclTax);
            SetPercent(ws, row, 11, line.TaxRate);
            SetFormula(ws, row, 12, $"H{row}-J{row}", line.TaxAmount);
        }

        // 客户型号长短差别大，模板固定 39.95 的行高会把长型号压成两三行叠字：
        // 按内容自适应，但不低于样例行高，保证一行的合同看起来一致。
        var rows = ws.Rows(ItemRow, ItemRow + items.Count - 1);
        rows.AdjustToContents();
        foreach (var row in rows)
        {
            if (row.Height < 39.95)
                row.Height = 39.95;
        }
    }

    private void FillTotalRow(
        IXLWorksheet ws, int row, ZyqdDomesticContractModel header, List<ZyqdDomesticContractItemModel> items)
    {
        var first = ItemRow;
        var last = ItemRow + items.Count - 1;

        Set(ws, row, 2, "合计");
        SetFormula(ws, row, 8, $"SUM(H{first}:H{last})", header.TotalInclTax);
        SetFormula(ws, row, 10, $"SUM(J{first}:J{last})", header.TotalExclTax);
        SetFormula(ws, row, 12, $"SUM(L{first}:L{last})", header.TotalTax);
    }

    private static void FillSignBlock(IXLWorksheet ws, int shift, ZyqdDomesticContractModel header)
    {
        var demandRow = 32 + shift;   // 需方 / 供方
        var personRow = 33 + shift;   // 代表
        var addressRow = 34 + shift;  // 地址
        var telRow = 35 + shift;      // 电话
        var dateRow = 36 + shift;     // 日期

        Set(ws, demandRow, 2, "需方：" + (header.ClientName ?? ""));
        Set(ws, demandRow, 7, "供方：" + SupplierName);

        // 需方代表：B:D 合并；供方代表：模板里 G:L 是一整个合并格，标签和姓名写在同一格
        Set(ws, personRow, 2, "代表：" + (header.ClientContact ?? ""));
        Set(ws, personRow, 7, "代表：" + (header.SignPerson ?? ""));

        Set(ws, addressRow, 2, "地址：" + (header.ClientAddress ?? ""));
        Set(ws, addressRow, 7, "地址：" + SupplierAddress);

        Set(ws, telRow, 2, "电话：" + (header.ClientTel ?? ""));
        Set(ws, telRow, 7, "电话：" + SupplierTel);

        var date = CotractPiTypes.FormatDate(header.SignDate);
        var text = ToChineseDate(date);
        Set(ws, dateRow, 2, text);
        Set(ws, dateRow, 7, text);
    }

    private static string ToChineseDate(string isoDate)
    {
        if (DateTime.TryParse(isoDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return $"{d:yyyy年M月d日}";
        return isoDate;
    }

    /// <summary>
    /// 页面设置与模板（内销合同模板.xlsx）保持一致：A4 纵向、左右 0.7in、上下 0.75in、缩放 55%。
    /// ClosedXML 读模板时会把 fitToPage 折成「1 页宽 1 页高」并丢掉 scale，
    /// 明细一多就把整张合同压成一页小字；这里按模板的数值显式写回，多行时自然分页。
    /// </summary>
    private static void KeepTemplatePageSetup(IXLWorksheet ws)
    {
        var page = ws.PageSetup;
        page.PageOrientation = XLPageOrientation.Portrait;
        page.PaperSize = XLPaperSize.A4Paper;
        page.Margins.Left = 0.7;
        page.Margins.Right = 0.7;
        page.Margins.Top = 0.75;
        page.Margins.Bottom = 0.75;
        page.AdjustTo(55);
    }

    private static void Set(IXLWorksheet ws, int excelRow, int excelCol, string? value)
    {
        var cell = ws.Cell(excelRow, excelCol);
        var text = (value ?? "").TrimEnd();
        cell.Style.NumberFormat.Format = "@";
        cell.SetValue(text);
    }

    private static void SetNumber(IXLWorksheet ws, int excelRow, int excelCol, double value)
    {
        var cell = ws.Cell(excelRow, excelCol);
        cell.Value = value;
    }

    /// <summary>税率按百分比显示（与页面上的「13%」一致）。</summary>
    private static void SetPercent(IXLWorksheet ws, int excelRow, int excelCol, double value)
    {
        var cell = ws.Cell(excelRow, excelCol);
        cell.Style.NumberFormat.Format = "0%";
        cell.Value = value;
    }

    private void SetFormula(IXLWorksheet ws, int excelRow, int excelCol, string formula, double cachedValue)
    {
        var cell = ws.Cell(excelRow, excelCol);
        cell.FormulaA1 = formula;
        _formulaCache.Add((cell.Address.ToString() ?? "", cachedValue));
    }

    /// <summary>
    /// ClosedXML 写公式时不带缓存值，这里把算好的结果补进 &lt;v&gt;，
    /// 并让 Excel/WPS 打开时强制重算一次。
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
}
