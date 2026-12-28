using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;

namespace ZYQDManager.Services;

/// <summary>
/// Excel 导出统一分页工具。把原先分散在 PI（ClosedXML 生成）和项目管理单据（直接改模板 XML）
/// 里的两套分页逻辑收敛到这里：
/// 1) 容量估算：纸张尺寸、页边距、列宽（字符单位）→ 缩放比 → 每页可容纳的行高总量（磅）；
/// 2) 分页：按不可拆单元（PageUnit）累加行高，放不下就把整个单元推到下一页；
/// 3) 补线（ClosedXML 侧可选）：分页边界处补齐整行上下边框。
/// 纯算法部分只依赖基础类型，不依赖 ClosedXML，模板 XML 路径也能直接复用。
/// </summary>
public static class ExcelPagination
{
    /// <summary>A4 纸宽高（磅）。</summary>
    public const double A4WidthPt = 595.3;
    public const double A4HeightPt = 841.9;

    /// <summary>列宽（字符单位）换算成磅：1 字符 ≈ 5.8 磅。</summary>
    public const double PtPerColumnChar = 5.8;

    /// <summary>英寸换算成磅。</summary>
    public const double PointsPerInch = 72.0;

    /// <summary>模板未写行高时的默认行高（磅）。</summary>
    public const double DefaultRowHeightPt = 16.5;

    /// <summary>ClosedXML 读到的行高 ≤ 0 时按此值估算（磅）。</summary>
    public const double FallbackRowHeightPt = 14.25;

    /// <summary>ClosedXML 列宽需要额外加上的 padding（字符单位），与 Excel 实际渲染宽度对齐。</summary>
    public const double ColumnWidthPaddingChars = 0.710625;

    /// <summary>PI 分页容量安全系数：留 1.5% 余量，避免估算略大时 LibreOffice 自动分页又把明细块切开。</summary>
    public const double PiPageSafety = 0.985;

    /// <summary>通用导出（报价单 / 检测报告等）分页容量安全系数：留 1.5% 余量，避免 LibreOffice 自动提前分页。</summary>
    public const double DefaultPageSafety = 0.985;

    /// <summary>模板分页容量安全系数：留 0.5% 余量，避免估算略大时 LibreOffice 自动提前分页把合并块切开。</summary>
    public const double TemplatePageSafety = 0.995;

    /// <summary>纸张与页边距（磅）。</summary>
    public readonly record struct PageGeometry(
        double PaperWidthPt,
        double PaperHeightPt,
        double MarginLeftPt,
        double MarginRightPt,
        double MarginTopPt,
        double MarginBottomPt)
    {
        public double PrintableWidthPt => PaperWidthPt - MarginLeftPt - MarginRightPt;

        public double PrintableHeightPt => PaperHeightPt - MarginTopPt - MarginBottomPt;

        public static PageGeometry A4(double leftInch, double rightInch, double topInch, double bottomInch)
            => new(A4WidthPt, A4HeightPt,
                leftInch * PointsPerInch, rightInch * PointsPerInch,
                topInch * PointsPerInch, bottomInch * PointsPerInch);
    }

    /// <summary>
    /// 估算「适应一页宽」打印时每页能容纳的行高总量（磅）。
    /// 缩放比 = min(1, 可打印宽度 / 表格总宽度)，可放行高 = 可打印高度 / 缩放比 × 安全系数。
    /// </summary>
    /// <param name="columnWidthsChars">从第 1 列起每列的字符宽度。</param>
    /// <param name="columnWidthPaddingChars">列宽补偿（ClosedXML 列宽加 padding，模板 XML 列宽不加）。</param>
    /// <param name="safety">容量安全系数。</param>
    public static double ComputePageCapacity(
        PageGeometry geometry,
        IEnumerable<double> columnWidthsChars,
        double columnWidthPaddingChars,
        double safety)
    {
        var printableWidth = geometry.PrintableWidthPt;
        var printableHeight = geometry.PrintableHeightPt;
        if (printableWidth <= 0 || printableHeight <= 0)
            return 0;

        var totalWidth = 0.0;
        foreach (var chars in columnWidthsChars)
            totalWidth += (chars + columnWidthPaddingChars) * PtPerColumnChar;
        if (totalWidth <= 0)
            return 0;

        var scale = Math.Min(1.0, printableWidth / totalWidth);
        if (scale <= 0)
            return 0;
        return printableHeight / scale * safety;
    }

    /// <summary>一个不可拆分的分页单元：页边界只能落在单元之间，不能落在 StartRow..EndRow 内部。</summary>
    /// <param name="StartRow">起始行号（1 基）。</param>
    /// <param name="EndRow">结束行号（含）。</param>
    /// <param name="Height">单元总高度（磅）。</param>
    /// <param name="KeepWithNextHeight">「与下一单元同页」时要额外预留的下一单元高度（磅），如节标题行。</param>
    public readonly record struct PageUnit(int StartRow, int EndRow, double Height, double KeepWithNextHeight = 0);

    /// <summary>
    /// 统一分页算法：按单元顺序累加高度，当前页放不下（已用高度 + 本单元高度 + 需与下一单元同页的高度 &gt; 容量）时，
    /// 在本单元首行之前插入分页符。强制分页符（模板自带）保留，并在对应单元结束后重置已用高度。
    /// 返回排序后的分页符行号（表示该行之后换页），只保留 0 &lt; b &lt; lastRow 的有效分页符。
    /// </summary>
    public static List<int> ComputePageBreaks(
        IReadOnlyList<PageUnit> units,
        double capacity,
        int firstRow,
        int lastRow,
        IEnumerable<int>? forcedBreakAfterRows = null,
        Func<int, double>? capacityForPage = null)
    {
        if (capacity <= 0 || lastRow <= 0)
            return new List<int>();

        var forced = new SortedSet<int>();
        if (forcedBreakAfterRows is not null)
        {
            foreach (var id in forcedBreakAfterRows)
                if (id > 0) forced.Add(id);
        }

        var breaks = new SortedSet<int>(forced);
        var used = 0.0;
        var pageHasContent = false;
        var pageCapacity = units.Count > 0
            ? capacityForPage?.Invoke(units[0].StartRow) ?? capacity
            : capacity;
        foreach (var unit in units)
        {
            if (pageHasContent && used + unit.Height + unit.KeepWithNextHeight > pageCapacity)
            {
                if (unit.StartRow > firstRow)
                    breaks.Add(unit.StartRow - 1);
                used = 0;
                pageHasContent = false;
                pageCapacity = capacityForPage?.Invoke(unit.StartRow) ?? capacity;
            }

            used += unit.Height;
            pageHasContent = true;

            if (forced.Contains(unit.EndRow))
            {
                used = 0;
                pageHasContent = false;
                pageCapacity = capacityForPage?.Invoke(unit.EndRow + 1) ?? capacity;
            }
        }

        return breaks.Where(b => b > 0 && b < lastRow).ToList();
    }

    /// <summary>
    /// 把「明细块」组织成不可拆单元：表头（第 1 行）与首条明细绑定，之后每条明细一块，最后是页脚块。
    /// 适用于 PI 这类已按业务算好明细块范围的单据。
    /// </summary>
    public static List<PageUnit> BuildBlockUnits(
        IReadOnlyList<(int Start, int End)> detailBlocks,
        int lastRow,
        Func<int, int, double> measureBlock)
    {
        var units = new List<PageUnit>();
        if (detailBlocks.Count == 0 || lastRow <= 0)
            return units;

        // 表头（公司抬头 + BILL TO/SHIP TO + 表头行）与首条明细绑定，避免表头单独留在页尾
        var firstEnd = detailBlocks[0].End;
        units.Add(new PageUnit(1, firstEnd, measureBlock(1, firstEnd)));

        for (var i = 1; i < detailBlocks.Count; i++)
        {
            var (start, end) = detailBlocks[i];
            units.Add(new PageUnit(start, end, measureBlock(start, end)));
        }

        var footerStart = detailBlocks[^1].End + 1;
        if (footerStart <= lastRow)
            units.Add(new PageUnit(footerStart, lastRow, measureBlock(footerStart, lastRow)));

        return units;
    }

    /// <summary>
    /// 从模板行高表 + 纵向合并块 + 节标题行构造不可拆单元。
    /// 纵向合并块的高度记到首行累计，块内其余行跳过；节标题行通过 <see cref="PageUnit.KeepWithNextHeight"/>
    /// 把紧随其后的内容行高度一并计入，避免标题孤立留在页尾。
    /// </summary>
    public static List<PageUnit> BuildRowUnits(
        IReadOnlyDictionary<int, double> rowHeights,
        int firstRow,
        int lastRow,
        IReadOnlyDictionary<int, int> blockEnds,
        IReadOnlyDictionary<int, int> blockStartOf,
        IReadOnlySet<int> keepWithNextRows,
        double defaultRowHeight)
    {
        var units = new List<PageUnit>();
        if (lastRow < firstRow)
            return units;

        double HeightOf(int start, int end)
        {
            var height = 0.0;
            for (var k = start; k <= end; k++)
                height += rowHeights.TryGetValue(k, out var bh) ? bh : defaultRowHeight;
            return height;
        }

        for (var r = firstRow; r <= lastRow; r++)
        {
            // 已在块首行处理过
            if (blockStartOf.TryGetValue(r, out var s) && s < r) continue;

            var end = blockEnds.TryGetValue(r, out var e) ? e : r;
            var height = HeightOf(r, end);

            // 节标题行：把下一个非空行（内容行或下一节标题）的高度一并算进来
            var keepWithNext = 0.0;
            if (keepWithNextRows.Contains(r) && r < lastRow)
            {
                var next = r + 1;
                while (next <= lastRow && next <= end) next++;
                if (next <= lastRow)
                {
                    var nextEnd = blockEnds.TryGetValue(next, out var ne) ? ne : next;
                    keepWithNext = HeightOf(next, nextEnd);
                }
            }

            units.Add(new PageUnit(r, end, height, keepWithNext));
        }

        return units;
    }

    /// <summary>
    /// 规整模板自带的强制分页符：丢弃落在空行之后的（避免空白占位行被隔成单独一页），
    /// 落在纵向合并块内部的移到块首之前。
    /// </summary>
    public static SortedSet<int> NormalizeForcedBreaks(
        IEnumerable<int> existingBreakIds,
        IReadOnlySet<int> rowsWithText,
        IReadOnlyDictionary<int, int> blockStartOf)
    {
        var forced = new SortedSet<int>();
        foreach (var id in existingBreakIds)
        {
            if (id <= 0) continue;
            if (!rowsWithText.Contains(id)) continue;
            var forcedId = id;
            if (blockStartOf.TryGetValue(forcedId, out var start) && start < forcedId)
                forcedId = start - 1;
            if (forcedId > 0) forced.Add(forcedId);
        }
        return forced;
    }

    // ==================== ClosedXML 便捷层 ====================

    /// <summary>表格最右列：已用区域与打印区域的较大者，都没有时按 13 列估算。</summary>
    public static int LastTableColumn(IXLWorksheet ws)
    {
        var lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 13;
        foreach (var area in ws.PageSetup.PrintAreas)
            lastCol = Math.Max(lastCol, area.RangeAddress.LastAddress.ColumnNumber);
        return lastCol;
    }

    /// <summary>表格最后一行：已用区域与打印区域的较大者。</summary>
    public static int LastTableRow(IXLWorksheet ws)
    {
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
        foreach (var area in ws.PageSetup.PrintAreas)
            lastRow = Math.Max(lastRow, area.RangeAddress.LastAddress.RowNumber);
        return lastRow;
    }

    /// <summary>按 ClosedXML 行高合计区间高度（磅），隐藏行跳过，行高 ≤ 0 按默认行高估算。</summary>
    public static double MeasureRowHeights(IXLWorksheet ws, int startRow, int endRow, double fallbackHeight = FallbackRowHeightPt)
    {
        var height = 0.0;
        for (var r = startRow; r <= endRow; r++)
        {
            var row = ws.Row(r);
            if (row.IsHidden)
                continue;
            var h = row.Height;
            height += h > 0 ? h : fallbackHeight;
        }
        return height;
    }

    /// <summary>按 ClosedXML 工作表页面设置与列宽估算每页容量（磅）。</summary>
    public static double EstimatePageCapacity(
        IXLWorksheet ws,
        double safety = PiPageSafety,
        double columnWidthPaddingChars = ColumnWidthPaddingChars)
    {
        var page = ws.PageSetup;
        var geometry = PageGeometry.A4(
            page.Margins.Left, page.Margins.Right, page.Margins.Top, page.Margins.Bottom);
        var lastCol = LastTableColumn(ws);
        var columnWidths = Enumerable.Range(1, lastCol).Select(c => ws.Column(c).Width);
        return ComputePageCapacity(geometry, columnWidths, columnWidthPaddingChars, safety);
    }

    /// <summary>
    /// 分页边界补线：上一页最后一行补满下边框，下一页第一行补满上边框。
    /// 模板明细的中间行只有部分列画了上边框，其余列靠上一行的下边框承接；
    /// 分到页边界时这些列就会缺线，这里按同行已有边框的线型/颜色补齐整行（第 1 列到 lastCol）。
    /// </summary>
    public static void CompleteBreakBorders(IXLWorksheet ws, IReadOnlyList<int> breaks, int lastRow)
    {
        var lastCol = LastTableColumn(ws);
        foreach (var breakRow in breaks)
        {
            if (breakRow >= 1 && breakRow <= lastRow)
                EnsureRowEdgeBorder(ws, breakRow, lastCol, top: false);
            var next = breakRow + 1;
            if (next >= 1 && next <= lastRow)
                EnsureRowEdgeBorder(ws, next, lastCol, top: true);
        }
    }

    private static void EnsureRowEdgeBorder(IXLWorksheet ws, int row, int lastCol, bool top)
    {
        // 线型/颜色取同行已有边线（模板边线为浅灰主题色），没有再用默认细线
        var refStyle = XLBorderStyleValues.Thin;
        XLColor? refColor = null;
        for (var c = 1; c <= lastCol; c++)
        {
            var border = ws.Cell(row, c).Style.Border;
            var style = top ? border.TopBorder : border.BottomBorder;
            if (style == XLBorderStyleValues.None)
                continue;
            refStyle = style;
            refColor = top ? border.TopBorderColor : border.BottomBorderColor;
            break;
        }
        refColor ??= XLColor.FromTheme(XLThemeColor.Background1, -0.34998626667073579);

        var handled = new HashSet<int>();
        for (var c = 1; c <= lastCol; c++)
        {
            var cell = ws.Cell(row, c);
            if (cell.IsMerged())
            {
                var range = cell.MergedRange();
                if (row < range.FirstRow().RowNumber() || row > range.LastRow().RowNumber())
                    continue;
                var first = range.FirstColumn().ColumnNumber();
                var last = Math.Min(lastCol, range.LastColumn().ColumnNumber());
                for (var cc = Math.Max(1, first); cc <= last; cc++)
                {
                    if (!handled.Add(cc)) continue;
                    ApplyRowEdgeBorder(ws.Cell(row, cc), top, refStyle, refColor);
                }
                continue;
            }
            if (!handled.Add(c)) continue;
            ApplyRowEdgeBorder(cell, top, refStyle, refColor);
        }
    }

    private static void ApplyRowEdgeBorder(IXLCell cell, bool top, XLBorderStyleValues style, XLColor color)
    {
        if (top)
        {
            if (cell.Style.Border.TopBorder != XLBorderStyleValues.None) return;
            cell.Style.Border.TopBorder = style;
            cell.Style.Border.TopBorderColor = color;
        }
        else
        {
            if (cell.Style.Border.BottomBorder != XLBorderStyleValues.None) return;
            cell.Style.Border.BottomBorder = style;
            cell.Style.Border.BottomBorderColor = color;
        }
    }

    // ==================== 打印标题行 ====================

    /// <summary>
    /// ClosedXML 写出的 <c>_xlnm.Print_Titles</c> 是 <c>Sheet1!44:46</c>（行号不带 $），
    /// LibreOffice 只识别带 $ 的写法（<c>Sheet1!$44:$46</c>），不修正会导致重复表头不生效。
    /// 这里只改 workbook.xml 里 Print_Titles 的定义，其余部件原样搬运。
    /// </summary>
    public static byte[] NormalizePrintTitles(byte[] xlsx)
    {
        try
        {
            using var source = new MemoryStream(xlsx, writable: false);
            using var zip = new ZipArchive(source, ZipArchiveMode.Read);
            using var output = new MemoryStream();
            var changed = false;

            using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                foreach (var entry in zip.Entries)
                {
                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    using var destination = copy.Open();
                    using var origin = entry.Open();
                    if (entry.FullName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase))
                    {
                        var doc = XDocument.Load(origin, System.Xml.Linq.LoadOptions.PreserveWhitespace);
                        changed = AddDollarToPrintTitles(doc);
                        doc.Save(destination);
                    }
                    else
                    {
                        origin.CopyTo(destination);
                    }
                }
            }

            return changed ? output.ToArray() : xlsx;
        }
        catch
        {
            // 修正失败时退回原文件，不阻断导出
            return xlsx;
        }
    }

    private static bool AddDollarToPrintTitles(XDocument workbook)
    {
        var root = workbook.Root;
        if (root is null) return false;
        var changed = false;
        foreach (var def in root.Elements().SelectMany(e => e.Name.LocalName == "definedNames"
                     ? e.Elements()
                     : Enumerable.Empty<XElement>()))
        {
            if (!string.Equals((string?)def.Attribute("name"), "_xlnm.Print_Titles", StringComparison.OrdinalIgnoreCase))
                continue;
            var value = def.Value;
            var bang = value.LastIndexOf('!');
            var sheetPart = bang >= 0 ? value[..(bang + 1)] : "";
            var range = bang >= 0 ? value[(bang + 1)..] : value;
            var fixedRange = string.Join(",", range.Split(',').Select(FixRowRef));
            var next = sheetPart + fixedRange;
            if (next == value) continue;
            def.Value = next;
            changed = true;
        }
        return changed;
    }

    private static string FixRowRef(string part)
    {
        var pieces = part.Split(':');
        for (var i = 0; i < pieces.Length; i++)
        {
            var p = pieces[i].Trim();
            if (p.Length == 0 || p.Contains('$')) continue;
            // 纯行号（如 44、46）或列+行（A44）都补上 $：Excel 标准写法是 $44:$46 / $A$44:$A$46
            if (p.All(char.IsDigit))
            {
                pieces[i] = "$" + p;
            }
            else if (p.Length > 1 && char.IsLetter(p[0]) && p[1..].All(char.IsDigit))
            {
                pieces[i] = "$" + p[0] + "$" + p[1..];
            }
        }
        return string.Join(":", pieces);
    }
}
