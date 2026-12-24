using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace ZYQDManager.Services;

/// <summary>
/// 往现成的 xlsx 模板里填值：只改 <c>xl/worksheets/sheet*.xml</c> 里目标单元格的 XML，
/// 其余部件（logo 图片、drawing、vmlDrawing、ctrlProps、styles）按原始字节搬运。
///
/// 为什么不用 OpenXML SDK 的 SpreadsheetDocument：SDK 保存时会把整张工作表按自己的模型重写，
/// 模板里那些 x14 扩展的「表单复选框控件」(<c>&lt;controls&gt;</c> + ctrlProps + VML) 会被改坏，
/// 导出的 Excel 里控件显示成破损方块。XDocument 只做局部增删，未知元素原样保留；
/// 其它 zip 条目干脆不解析，字节级复制。
///
/// 约定：
/// 1. 值为空时**不写**，保留模板里的原始说明文案；
/// 2. 合并单元格的值写到左上角（如 C8:F8 写 C8）；
/// 3. 统一用 inlineStr，不动 SharedStringTable；
/// 4. 顺手把页面设置改成「适应一页宽」，避免 PDF 右侧被裁。
/// </summary>
public static class ExcelTemplateWriter
{
    /// <summary>勾选后的方框字符：打勾的方框 ☑，与未选中的空方框 ☐ 同属一组字符。</summary>
    private const char CheckedMark = '☑';

    /// <summary>未勾选的空方框 ☐（U+2610）。</summary>
    private const char UncheckedMark = '☐';

    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Xml = XNamespace.Xml;

    /// <summary>Excel 单行高度上限约 409.5 磅，留一点余量按 409 磅算。</summary>
    private const double MaxRowHeight = 409.0;

    /// <summary>MeasureRowHeight 用的行高与上下内边距（与 WrapTextLines 的行数估算保持一致）。</summary>
    private const double LineHeight = 17.5;
    private const double TextPadding = 8.0;

    /// <summary>分页容量留 0.5% 余量，避免估算略大时 LibreOffice 自动提前分页把合并块切开。</summary>
    private const double PageSafety = 0.995;

    private static readonly IReadOnlyDictionary<string, string?> Empty = new Dictionary<string, string?>();

    /// <summary>最近一次失败的原因，供调用方记日志排查。</summary>
    public static string? LastError { get; private set; }

    public static bool TryFill(
        string? templatePath,
        IReadOnlyDictionary<string, string?> cells,
        out byte[] bytes)
        => TryFill(templatePath, cells, null, null, out bytes);

    /// <summary>
    /// 三种写法一起用：
    /// <paramref name="cells"/> 直接覆盖（空白格、单值格）；
    /// <paramref name="checks"/> 勾选型（值为逗号分隔的选项），在模板原有的 □ 上打勾，没有方框就在选项前补一个；
    /// <paramref name="appends"/> 填空型（「Other____」「（自定义填写）」这类）：优先写到模板的下划线上，
    /// 模板没留位置时才另起一行追加。
    /// </summary>
    public static bool TryFill(
        string? templatePath,
        IReadOnlyDictionary<string, string?> cells,
        IReadOnlyDictionary<string, string?>? checks,
        IReadOnlyDictionary<string, string?>? appends,
        out byte[] bytes)
        => TryFill(templatePath, cells, checks, appends, null, out bytes);

    /// <summary>
    /// 相比上一个重载多一个 <paramref name="candidates"/>：坐标 → 该字段的全部可选值（竖线分隔）。
    /// 模板格子里本来就印着选项的，用模板原文打勾；模板是空白的（立项单那几行），
    /// 就按候选列表整排画出来，未选中的也留 ☐，免得单据上只剩一个值看不出可选项。
    /// </summary>
    public static bool TryFill(
        string? templatePath,
        IReadOnlyDictionary<string, string?> cells,
        IReadOnlyDictionary<string, string?>? checks,
        IReadOnlyDictionary<string, string?>? appends,
        IReadOnlyDictionary<string, string?>? candidates,
        out byte[] bytes)
        => TryFill(templatePath, cells, checks, appends, candidates, null, out bytes);

    /// <summary>
    /// 相比上一个重载多一个 <paramref name="rowHeights"/>：模板里写死行高的行，
    /// 候选变多时按行号把高度撑开，避免文字被裁掉或叠在一起。
    /// </summary>
    public static bool TryFill(
        string? templatePath,
        IReadOnlyDictionary<string, string?> cells,
        IReadOnlyDictionary<string, string?>? checks,
        IReadOnlyDictionary<string, string?>? appends,
        IReadOnlyDictionary<string, string?>? candidates,
        IReadOnlyDictionary<int, double>? rowHeights,
        out byte[] bytes,
        IReadOnlyCollection<string>? wrapRanges = null)
    {
        bytes = [];
        LastError = null;

        if (string.IsNullOrWhiteSpace(templatePath))
        {
            LastError = "模板路径为空";
            return false;
        }

        if (!File.Exists(templatePath))
        {
            LastError = "模板不存在：" + templatePath;
            return false;
        }

        try
        {
            var raw = File.ReadAllBytes(templatePath);
            using var source = new MemoryStream(raw, writable: false);
            using var zip = new ZipArchive(source, ZipArchiveMode.Read);

            var sheetEntry = zip.Entries.FirstOrDefault(e => IsWorksheetEntry(e.FullName));
            if (sheetEntry is null)
            {
                LastError = "模板里没有工作表";
                return false;
            }

            XDocument sheet;
            using (var stream = sheetEntry.Open())
            {
                sheet = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
            }

            var sheetData = sheet.Root?.Element(Ns + "sheetData");
            if (sheetData is null)
            {
                LastError = "模板工作表没有 sheetData";
                return false;
            }

            var sharedStrings = LoadSharedStrings(zip);
            var writer = new CellWriter(sheetData, sharedStrings);

            foreach (var (reference, text) in cells)
            {
                if (string.IsNullOrWhiteSpace(text)) continue;
                writer.Write(reference, text.Trim());
            }

            foreach (var (reference, optionText) in checks ?? Empty)
            {
                var options = SplitOptions(optionText);
                if (options.Count == 0) continue;

                var list = Array.Empty<string>();
                if (candidates is not null && candidates.TryGetValue(reference, out var candidateText))
                {
                    list = (candidateText ?? "")
                        .Split(['|', '、'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => x.Trim())
                        .Where(x => x.Length > 0)
                        .ToArray();
                }

                writer.Write(reference, MarkOptions(writer.Read(reference), options, list));
            }

            foreach (var (reference, text) in appends ?? Empty)
            {
                if (string.IsNullOrWhiteSpace(text)) continue;
                writer.Write(reference, MergeAppend(writer.Read(reference), text.Trim()));
            }

            var patched = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase)
            {
                [sheetEntry.FullName] = sheet
            };
            var stylesEntry = zip.GetEntry("xl/styles.xml");
            if (stylesEntry is not null)
            {
                var styles = LoadDocument(stylesEntry);
                var stylesChanged = FixSymbolFontStyles(sheetData, styles);
                // 长文本表头（如 D9「产品名称」）：模板样式没开自动换行、也没合并 D:E，
                // 长文本只能溢出到相邻空格、被边框裁掉。按调用方给的区域补 wrapText + 合并，
                // 并按合并后的宽度撑高行高。
                if (wrapRanges is { Count: > 0 })
                    stylesChanged |= WrapLongCells(sheet, wrapRanges, styles, writer);
                if (stylesChanged)
                    patched[stylesEntry.FullName] = styles;
            }

            // 单行需求超过 409 磅时：不缩字号，而是拆成多行并纵向合并，让文字完整显示。
            // 先拆行，再把 rowHeights 里其余行的行号按新增行数平移后应用。
            // 同时算出「适应一页宽」后每页能容纳的行高总量，供拆行与分页共用。
            var printArea = ReadPrintArea(zip);
            var pageCapacity = ComputePageCapacity(sheet.Root!, printArea.LastCol);
            var expansions = ExpandOverflowRows(sheet, rowHeights, pageCapacity);
            if (printArea.LastRow > 0)
            {
                var addedBefore = expansions.Where(e => e.Key <= printArea.LastRow).Sum(e => e.Value.Added);
                if (addedBefore > 0)
                {
                    printArea = new PrintAreaInfo(printArea.FirstRow, printArea.LastRow + addedBefore, printArea.LastCol);
                    var workbookEntry = zip.GetEntry("xl/workbook.xml");
                    if (workbookEntry is not null)
                    {
                        var workbook = LoadDocument(workbookEntry);
                        UpdatePrintArea(workbook, printArea);
                        patched[workbookEntry.FullName] = workbook;
                    }
                }
            }
            var shiftedRowHeights = new Dictionary<int, double>();
            if (rowHeights is not null)
            {
                foreach (var (rowIndex, height) in rowHeights)
                {
                    if (expansions.ContainsKey(rowIndex)) continue;
                    var shift = expansions.Where(e => e.Key < rowIndex).Sum(e => e.Value.Added);
                    shiftedRowHeights[rowIndex + shift] = height;
                }
            }
            ApplyRowHeights(sheet, shiftedRowHeights);
            FitToOnePageWidth(sheet);
            // 按页高倒推分页符：把高行 / 纵向合并块整体推到下一页，避免页边界把它们切开。
            AddPageBreaks(sheet, pageCapacity, printArea.LastRow, sharedStrings);
            var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            StripFormControls(zip, sheetEntry.FullName, patched, dropped);

            using var output = new MemoryStream();
            using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                foreach (var entry in zip.Entries)
                {
                    if (dropped.Contains(entry.FullName)) continue;

                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    using var destination = copy.Open();
                    if (patched.TryGetValue(entry.FullName, out var document))
                    {
                        document.Save(destination);
                        continue;
                    }

                    using var origin = entry.Open();
                    origin.CopyTo(destination);
                }
            }

            bytes = output.ToArray();
            return bytes.Length > 0;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    // ==================== 符号字体单元格修正 ====================

    /// <summary>
    /// 模板里个别单元格（如电机承认书 C56、规格书 C58「线材长度」）被标成了
    /// Wingdings 2 等符号字体，填进去的中文在 Excel 里会渲染成一串符号乱码。
    /// 这里把这类单元格的样式换成同规格的非符号字体样式（新建一条 cellXfs，不改原样式，
    /// 避免影响别处有意用符号字体的单元格）。
    /// </summary>
    private static bool FixSymbolFontStyles(XElement sheetData, XDocument styles)
    {
        var root = styles.Root;
        if (root is null) return false;
        var ns = root.Name.Namespace;

        var fontsEl = root.Element(ns + "fonts");
        var cellXfsEl = root.Element(ns + "cellXfs");
        if (fontsEl is null || cellXfsEl is null) return false;

        var fonts = fontsEl.Elements(ns + "font").ToList();
        bool IsSymbol(int id)
        {
            if (id < 0 || id >= fonts.Count) return false;
            var name = (string?)fonts[id].Element(ns + "name")?.Attribute("val") ?? "";
            return name.Contains("Wingdings", StringComparison.OrdinalIgnoreCase)
                   || name.Contains("Webdings", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("Symbol", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("Marlett", StringComparison.OrdinalIgnoreCase)
                   || name.Contains("Monotype Sorts", StringComparison.OrdinalIgnoreCase);
        }

        string SzOf(XElement font)
            => (string?)font.Element(ns + "sz")?.Attribute("val") ?? "11";

        var symbolFontIds = new HashSet<int>();
        for (var i = 0; i < fonts.Count; i++)
            if (IsSymbol(i)) symbolFontIds.Add(i);
        if (symbolFontIds.Count == 0) return false;

        // 同字号的非符号字体作为替代；没有就克隆一份符号字体换名字
        var replacementFontIds = new Dictionary<string, int>();
        int SafeFontFor(string sz)
        {
            if (replacementFontIds.TryGetValue(sz, out var cached)) return cached;
            for (var i = 0; i < fonts.Count; i++)
            {
                if (symbolFontIds.Contains(i) || SzOf(fonts[i]) != sz) continue;
                replacementFontIds[sz] = i;
                return i;
            }

            var symbolFont = fonts[symbolFontIds.First()];
            var clone = new XElement(symbolFont);
            var nameEl = clone.Element(ns + "name");
            if (nameEl is not null) nameEl.SetAttributeValue("val", "Arial");
            else clone.Add(new XElement(ns + "name", new XAttribute("val", "Arial")));
            clone.Element(ns + "charset")?.Remove();
            fontsEl.Add(clone);
            fonts.Add(clone);
            fontsEl.SetAttributeValue("count", fonts.Count);
            var newId = fonts.Count - 1;
            replacementFontIds[sz] = newId;
            return newId;
        }

        var xfs = cellXfsEl.Elements(ns + "xf").ToList();
        var styleMap = new Dictionary<int, int>();
        var newStyles = new List<XElement>();
        for (var i = 0; i < xfs.Count; i++)
        {
            var fontIdAttr = xfs[i].Attribute("fontId");
            if (fontIdAttr is null || !int.TryParse(fontIdAttr.Value, out var fontId)) continue;
            if (!symbolFontIds.Contains(fontId)) continue;

            var font = fonts[fontId];
            var safeFontId = SafeFontFor(SzOf(font));
            var clone = new XElement(xfs[i]);
            clone.SetAttributeValue("fontId", safeFontId);
            clone.SetAttributeValue("applyFont", "1");
            newStyles.Add(clone);
            styleMap[i] = xfs.Count + newStyles.Count - 1;
        }
        if (styleMap.Count == 0) return false;

        foreach (var xf in newStyles) cellXfsEl.Add(xf);
        cellXfsEl.SetAttributeValue("count", xfs.Count + newStyles.Count);

        var changed = false;
        foreach (var cell in sheetData.Descendants(ns + "c"))
        {
            var sAttr = cell.Attribute("s");
            if (sAttr is null || !int.TryParse(sAttr.Value, out var s)) continue;
            if (!styleMap.TryGetValue(s, out var mapped)) continue;
            cell.SetAttributeValue("s", mapped);
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// 单行高度需求超过 Excel 单行上限（409.5 磅）时，行高只能封顶在 409，长文本（如第 127 行
    /// “智能配网/入网”整段配网说明）会被裁掉最后几行。
    /// 这里不缩字号，而是在该行下方插入同高度的空行，把该行原有的横向合并区（如 C127:E127）
    /// 纵向扩展成多行（C127:E128），让文字按原字号完整显示；
    /// 后续所有行号（行 / 单元格 / 合并区 / 分页符）整体下移。
    ///
    /// 只处理 <paramref name="rowHeights"/> 中被 409 封顶、且在 sheetData 里真实存在的行。
    /// 返回 旧行号 → (新行号, 新增行数)，供调用方修正图片等按行号定位的数据。
    /// </summary>
    private static Dictionary<int, (int NewRow, int Added)> ExpandOverflowRows(
        XDocument sheet,
        IReadOnlyDictionary<int, double>? rowHeights,
        double pageCapacity)
    {
        var result = new Dictionary<int, (int NewRow, int Added)>();
        if (rowHeights is null || rowHeights.Count == 0) return result;

        // 单块高度上限：既要受 Excel 单行 409 磅的限制，也要受「一页能放多高」的限制。
        var maxBlock = pageCapacity > 0 ? pageCapacity : MaxRowHeight;
        var splitThreshold = Math.Min(MaxRowHeight, maxBlock);

        var capped = rowHeights
            .Where(kv => kv.Value > splitThreshold + 0.01)
            .Select(kv => kv.Key)
            .OrderBy(x => x)
            .ToList();
        if (capped.Count == 0) return result;

        var root = sheet.Root;
        var sheetData = root?.Element(Ns + "sheetData");
        if (root is null || sheetData is null) return result;

        var mergeCells = root.Element(Ns + "mergeCells");
        var rowBreaks = root.Element(Ns + "rowBreaks");

        var addedTotal = 0;
        foreach (var rowNumber in capped)
        {
            // 前面处理过的超长行已经把本行下移了 addedTotal，这里按实际行号定位
            var currentRow = rowNumber + addedTotal;
            var row = sheetData.Elements(Ns + "row")
                .FirstOrDefault(r => (int?)r.Attribute("r") == currentRow);
            if (row is null) continue;

            var neededHeight = rowHeights![rowNumber];
            if (neededHeight <= splitThreshold) continue;

            // 找出这一行里装着内联长文本的合并格（或单元格）：块的高度由它决定
            XElement? anchorMerge = null;
            var anchorColA = "";
            var anchorColB = "";
            string? anchorText = null;
            foreach (var merge in (mergeCells?.Elements(Ns + "mergeCell") ?? Enumerable.Empty<XElement>()).ToList())
            {
                var r = (string?)merge.Attribute("ref");
                if (string.IsNullOrEmpty(r)) continue;
                var pair = r.Split(':');
                if (pair.Length != 2) continue;
                var (colA, rowA) = SplitReference(pair[0]);
                var (colB, rowB) = SplitReference(pair[1]);
                if (rowA != currentRow || rowB != currentRow) continue;
                var anchorCell = row.Elements(Ns + "c").FirstOrDefault(c =>
                    string.Equals(ColumnOf((string?)c.Attribute("r")), colA, StringComparison.OrdinalIgnoreCase));
                var text = ReadInlineText(anchorCell);
                if (text is null || text.Length <= (anchorText?.Length ?? 0)) continue;
                anchorMerge = merge;
                anchorColA = colA;
                anchorColB = colB;
                anchorText = text;
            }
            if (anchorText is null)
            {
                foreach (var cell in row.Elements(Ns + "c"))
                {
                    var text = ReadInlineText(cell);
                    if (text is null || text.Length <= (anchorText?.Length ?? 0)) continue;
                    anchorColA = ColumnOf((string?)cell.Attribute("r"));
                    anchorColB = anchorColA;
                    anchorText = text;
                }
            }

            // 拆成若干「块」：每块高度不超过一页，块与块之间由分页逻辑隔开。
            // 超过一页时按文字行切分，保证页边界落在行与行之间，而不是把文字拦腰截断。
            var chunks = new List<(string? Text, double Height)>();
            if (neededHeight > maxBlock && anchorText is not null)
            {
                // 每行实际可容纳约 24.6 个汉字宽（C:E 合并列宽 61 字符单位、13pt 字体）；
                // 估算略取宽一点，让估算行边界尽量落在实际换行处，避免把一行文字拆到两页。
                var lines = VisualLines(anchorText, 24.6);
                if (lines.Count * LineHeight + TextPadding >= neededHeight - 1.0)
                {
                    // 每块额外留一行余量，防止自动换行比估算多一行时末行被裁
                    var maxLines = Math.Max(1, (int)Math.Floor((maxBlock - TextPadding) / LineHeight) - 1);
                    for (var start = 0; start < lines.Count; start += maxLines)
                    {
                        var take = lines.Skip(start).Take(maxLines).ToList();
                        chunks.Add((string.Join("\n", take), (take.Count + 0.5) * LineHeight + TextPadding));
                    }
                }
            }
            if (chunks.Count == 0)
            {
                if (neededHeight <= maxBlock)
                {
                    chunks.Add((null, neededHeight));
                }
                else
                {
                    // 没有可切分的文本：按高度均分（只能按行切，文字可能被截断）
                    var count = (int)Math.Ceiling(neededHeight / maxBlock);
                    var each = neededHeight / count;
                    for (var i = 0; i < count; i++) chunks.Add((null, each));
                }
            }

            // 每块拆成若干行（单行不超过 409 磅），块内纵向合并
            var blockParts = chunks
                .Select(ch => Math.Max(1, (int)Math.Ceiling(ch.Height / MaxRowHeight)))
                .ToArray();
            var totalRows = blockParts.Sum();
            if (totalRows <= 0) continue;
            var added = totalRows - 1;

            // 1) 后面所有行 / 单元格：行号下移 added
            if (added > 0)
            {
                foreach (var r in sheetData.Elements(Ns + "row"))
                {
                    var n = (int?)r.Attribute("r");
                    if (n is null || n <= currentRow) continue;
                    r.SetAttributeValue("r", n + added);
                }
                foreach (var c in sheetData.Descendants(Ns + "c"))
                {
                    var reference = (string?)c.Attribute("r");
                    if (string.IsNullOrEmpty(reference)) continue;
                    var (col, n) = SplitReference(reference);
                    if (n <= currentRow) continue;
                    c.SetAttributeValue("r", col + (n + added));
                }
            }

            // 2) 合并区重映射：长文本合并格按块分别纵向拉长；同行其它合并格（如 A127:B127 标签）
            //    每一块都要有，否则后续块左侧标签列缺边框/合并；其余行号下移。
            var extraMerges = new List<XElement>();
            var sameRowMerges = new List<(string ColA, string ColB)>();
            if (mergeCells is not null)
            {
                foreach (var merge in mergeCells.Elements(Ns + "mergeCell").ToList())
                {
                    var r = (string?)merge.Attribute("ref");
                    if (string.IsNullOrEmpty(r)) continue;
                    var pair = r.Split(':');
                    if (pair.Length != 2) continue;
                    var (colA, rowA) = SplitReference(pair[0]);
                    var (colB, rowB) = SplitReference(pair[1]);
                    if (rowA == currentRow && rowB == currentRow)
                    {
                        if (anchorMerge is not null && ReferenceEquals(merge, anchorMerge))
                            continue; // 长文本合并格在主循环逐块生成
                        // 第一块由原 merge 改高度；其余块在下面逐块补
                        if (chunks.Count > 1) sameRowMerges.Add((colA, colB));
                        rowB = currentRow + blockParts[0] - 1;
                    }
                    else
                    {
                        if (rowA > currentRow) rowA += added;
                        if (rowB > currentRow) rowB += added;
                    }
                    merge.SetAttributeValue("ref", $"{colA}{rowA}:{colB}{rowB}");
                }
            }

            // 3) 逐块生成行；每块内部按 parts 拆成多行纵向合并，块之间由分页符隔开
            var insertAfter = row;
            var cursor = currentRow;
            var writeChunkText = chunks.Count > 1;
            for (var ci = 0; ci < chunks.Count; ci++)
            {
                var (text, height) = chunks[ci];
                var parts = blockParts[ci];
                var partHeight = Math.Min(MaxRowHeight, Math.Ceiling(height / parts));
                var partHt = partHeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                var blockStart = cursor;
                for (var k = 0; k < parts; k++)
                {
                    var rn = cursor + k;
                    XElement target;
                    if (ci == 0 && k == 0)
                    {
                        target = row;
                    }
                    else
                    {
                        target = new XElement(row);
                        target.SetAttributeValue("r", rn);
                        target.SetAttributeValue("ht", partHt);
                        target.SetAttributeValue("customHeight", "1");
                        target.Attribute("spans")?.Remove();
                        foreach (var c in target.Elements(Ns + "c").ToList())
                            ClearCell(c, rn);
                        insertAfter.AddAfterSelf(target);
                        insertAfter = target;
                    }
                    target.SetAttributeValue("ht", partHt);
                    target.SetAttributeValue("customHeight", "1");
                    if (k == 0 && writeChunkText && anchorColA.Length > 0 && text is not null)
                    {
                        var cell = target.Elements(Ns + "c").FirstOrDefault(c =>
                            string.Equals(ColumnOf((string?)c.Attribute("r")), anchorColA, StringComparison.OrdinalIgnoreCase));
                        if (cell is not null) SetInlineText(cell, text);
                    }
                }

                var blockEnd = blockStart + parts - 1;
                if (anchorColA.Length > 0 && (anchorMerge is not null || parts > 1))
                {
                    var refText = $"{anchorColA}{blockStart}:{anchorColB}{blockEnd}";
                    if (ci == 0 && anchorMerge is not null)
                        anchorMerge.SetAttributeValue("ref", refText);
                    else
                        extraMerges.Add(new XElement(Ns + "mergeCell", new XAttribute("ref", refText)));
                }
                // 同行其它合并格：第一块已经在原 merge 上改好高度，从第二块起补
                if (ci > 0)
                {
                    foreach (var (colA, colB) in sameRowMerges)
                        extraMerges.Add(new XElement(Ns + "mergeCell",
                            new XAttribute("ref", $"{colA}{blockStart}:{colB}{blockEnd}")));
                }
                cursor = blockEnd + 1;
            }

            if (extraMerges.Count > 0)
            {
                if (mergeCells is null)
                {
                    mergeCells = new XElement(Ns + "mergeCells");
                    InsertWorksheetChild(root, mergeCells, "mergeCells");
                }
                foreach (var m in extraMerges) mergeCells.Add(m);
                mergeCells.SetAttributeValue("count", mergeCells.Elements(Ns + "mergeCell").Count());
            }

            // 4) 分页符同步下移
            if (rowBreaks is not null)
            {
                foreach (var brk in rowBreaks.Elements(Ns + "brk"))
                {
                    if (!int.TryParse((string?)brk.Attribute("id"), out var id)) continue;
                    if (id >= currentRow) brk.SetAttributeValue("id", id + added);
                }
            }

            addedTotal += added;
            result[rowNumber] = (currentRow, added);
        }

        if (addedTotal > 0) UpdateDimension(root, addedTotal);
        return result;
    }

    /// <summary>读单元格里的内联文本（TryFill 写入的长文本都是 inlineStr）；没有则返回 null。</summary>
    private static string? ReadInlineText(XElement? cell)
    {
        if (cell is null) return null;
        var isEl = cell.Element(Ns + "is");
        return isEl?.Value;
    }

    /// <summary>
    /// 按估算宽度把文本拆成视觉行，拆法与 <see cref="MeasureRowHeight"/> 一致：
    /// 中文/全角算 1，ASCII 算 0.55。用于超长块跨页时在行边界切断文字。
    /// </summary>
    private static List<string> VisualLines(string? text, double widthChars)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        var limit = Math.Max(1.0, widthChars);
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (raw.Length == 0)
            {
                lines.Add("");
                continue;
            }

            var sb = new StringBuilder();
            var width = 0.0;
            foreach (var ch in raw)
            {
                var w = ch > 0x2E7F ? 1.0 : 0.55;
                if (width + w > limit && sb.Length > 0)
                {
                    lines.Add(sb.ToString());
                    sb.Clear();
                    width = 0;
                }
                sb.Append(ch);
                width += w;
            }
            lines.Add(sb.ToString());
        }
        return lines;
    }

    private static void ClearCell(XElement cell, int newRowNumber)
    {
        cell.Elements().Remove();
        cell.Attribute("t")?.Remove();
        var cref = (string?)cell.Attribute("r");
        if (!string.IsNullOrEmpty(cref))
        {
            var (col, _) = SplitReference(cref);
            cell.SetAttributeValue("r", col + newRowNumber);
        }
    }

    private static void SetInlineText(XElement cell, string text)
    {
        cell.Elements(Ns + "v").Remove();
        cell.Elements(Ns + "f").Remove();
        cell.Elements(Ns + "is").Remove();
        cell.SetAttributeValue("t", "inlineStr");
        cell.Add(new XElement(Ns + "is",
            new XElement(Ns + "t", new XAttribute(Xml + "space", "preserve"), text)));
    }

    /// <summary>行数变多后更新 dimension 的末行（如 A2:E136 → A2:E138）。</summary>
    private static void UpdateDimension(XElement root, int added)
    {
        var dimension = root.Element(Ns + "dimension");
        var refAttr = dimension?.Attribute("ref");
        if (dimension is null || refAttr is null) return;
        var pair = refAttr.Value.Split(':');
        if (pair.Length != 2) return;
        var (_, endRow) = SplitReference(pair[1]);
        if (endRow <= 0) return;
        dimension.SetAttributeValue("ref", $"{pair[0]}:{ColumnOf(pair[1])}{endRow + added}");
    }

    private static double? ParseDouble(XAttribute? attribute)
        => double.TryParse(attribute?.Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    // ==================== 长文本表头换行 ====================

    /// <summary>
    /// 表头里「产品名称」「产品型号」这类值格（模板里值填在 D 列，E 列空着）：
    /// 模板样式没开自动换行、D/E 也没合并，长文本只能溢出到旁边空格，到边框就被裁掉。
    /// 这里按调用方给的区域（如 D9:E9）合并、给涉及单元格补 wrapText 样式，并按合并宽度撑高行高；
    /// 文本本身没超出单列宽度、也不需要换行时不动，避免改变普通短值的版式。
    /// </summary>
    private static bool WrapLongCells(
        XDocument sheet,
        IReadOnlyCollection<string> wrapRanges,
        XDocument styles,
        CellWriter writer)
    {
        var root = sheet.Root;
        var sheetData = root?.Element(Ns + "sheetData");
        if (root is null || sheetData is null) return false;

        var stylesRoot = styles.Root;
        if (stylesRoot is null) return false;
        var sNs = stylesRoot.Name.Namespace;
        var cellXfsEl = stylesRoot.Element(sNs + "cellXfs");
        if (cellXfsEl is null) return false;
        var xfs = cellXfsEl.Elements(sNs + "xf").ToList();

        var mergeCells = root.Element(Ns + "mergeCells");
        var changed = false;
        var wrapStyleCache = new Dictionary<(int StyleIndex, bool NeedWrap), int>();

        int WrapStyleFor(int styleIndex, bool needWrap)
        {
            if (wrapStyleCache.TryGetValue((styleIndex, needWrap), out var cached)) return cached;
            if (styleIndex < 0 || styleIndex >= xfs.Count) return styleIndex;

            var existingAlignment = xfs[styleIndex].Element(sNs + "alignment");
            var hasWrap = existingAlignment is not null
                && string.Equals((string?)existingAlignment.Attribute("wrapText"), "1", StringComparison.Ordinal);
            var hasCenter = existingAlignment is not null
                && string.Equals((string?)existingAlignment.Attribute("vertical"), "center", StringComparison.Ordinal);
            // 已经满足（需要换行时已开 wrapText，且垂直居中）就复用原样式
            if ((!needWrap || hasWrap) && hasCenter)
            {
                wrapStyleCache[(styleIndex, needWrap)] = styleIndex;
                return styleIndex;
            }

            var clone = new XElement(xfs[styleIndex]);
            clone.SetAttributeValue("applyAlignment", "1");
            var alignment = clone.Element(sNs + "alignment");
            if (alignment is null)
            {
                alignment = new XElement(sNs + "alignment");
                clone.Add(alignment);
            }
            if (needWrap) alignment.SetAttributeValue("wrapText", "1");
            alignment.SetAttributeValue("vertical", "center");
            cellXfsEl.Add(clone);
            xfs.Add(clone);
            cellXfsEl.SetAttributeValue("count", xfs.Count);
            var id = xfs.Count - 1;
            wrapStyleCache[(styleIndex, needWrap)] = id;
            return id;
        }

        double ColumnWidthOf(int column)
        {
            var cols = root.Element(Ns + "cols");
            if (cols is not null)
            {
                foreach (var col in cols.Elements(Ns + "col"))
                {
                    if (!int.TryParse((string?)col.Attribute("min"), out var min)) continue;
                    if (!int.TryParse((string?)col.Attribute("max"), out var max)) continue;
                    if (column < min || column > max) continue;
                    if (ParseDouble(col.Attribute("width")) is { } width) return width;
                }
            }
            var fmt = root.Element(Ns + "sheetFormatPr");
            return ParseDouble(fmt?.Attribute("defaultColWidth")) ?? 8.43;
        }

        foreach (var rangeRef in wrapRanges)
        {
            if (string.IsNullOrWhiteSpace(rangeRef)) continue;
            var bounds = rangeRef.Split(':');
            var (firstColName, firstRow) = SplitReference(bounds[0]);
            var (lastColName, lastRow) = bounds.Length > 1 ? SplitReference(bounds[1]) : SplitReference(bounds[0]);
            var firstCol = ColumnIndex(firstColName);
            var lastCol = ColumnIndex(lastColName);
            if (firstCol <= 0 || lastCol < firstCol || firstRow <= 0 || lastRow != firstRow) continue;

            var firstRef = firstColName + firstRow;
            var text = writer.Read(firstRef);
            if (string.IsNullOrWhiteSpace(text)) continue;

            // 只对「单列装不下」的长文本合并 + 换行；短值保持模板原样
            var singleColWidth = ColumnWidthOf(firstCol);
            var singleChars = singleColWidth / 2.5;
            if (EstimateWrappedLineCount(text, singleChars) <= 1) continue;

            // 1) 合并 D:E（已合并则跳过），避免文字溢出被边框裁掉
            var mergeRef = $"{firstColName}{firstRow}:{lastColName}{lastRow}";
            if (mergeCells is not null)
            {
                var already = mergeCells.Elements(Ns + "mergeCell")
                    .Any(m => string.Equals((string?)m.Attribute("ref"), mergeRef, StringComparison.OrdinalIgnoreCase));
                if (!already)
                {
                    // 只合并当前区域内的同一行；若已有跨列合并与区域重叠，先移除
                    foreach (var old in mergeCells.Elements(Ns + "mergeCell").ToList())
                    {
                        var r = (string?)old.Attribute("ref");
                        if (string.IsNullOrEmpty(r) || !r.Contains(':')) continue;
                        var pair = r.Split(':');
                        var (cA, rA) = SplitReference(pair[0]);
                        var (cB, rB) = SplitReference(pair[1]);
                        if (rA != firstRow || rB != firstRow) continue;
                        var iA = ColumnIndex(cA);
                        var iB = ColumnIndex(cB);
                        if (iB < firstCol || iA > lastCol) continue;
                        if (iA >= firstCol && iB <= lastCol) old.Remove();
                    }
                    mergeCells.Add(new XElement(Ns + "mergeCell", new XAttribute("ref", mergeRef)));
                    mergeCells.SetAttributeValue("count", mergeCells.Elements(Ns + "mergeCell").Count());
                    changed = true;
                }
            }

            // 2) 区域内补 wrapText 样式；行高被撑高后整行（含 B 列标签）统一垂直居中，
            //    否则标签会贴着下边框，和换行后的值对不齐。
            foreach (var rowCell in sheetData.Elements(Ns + "row")
                         .Where(r => (int?)r.Attribute("r") == firstRow)
                         .SelectMany(r => r.Elements(Ns + "c")))
            {
                var reference = (string?)rowCell.Attribute("r");
                if (string.IsNullOrEmpty(reference)) continue;
                var (colName, rowNumber) = SplitReference(reference);
                var colIdx = ColumnIndex(colName);
                if (rowNumber != firstRow || colIdx <= 0) continue;
                var inRange = colIdx >= firstCol && colIdx <= lastCol;
                if (!int.TryParse((string?)rowCell.Attribute("s"), out var styleIndex)) continue;
                var wrapped = WrapStyleFor(styleIndex, inRange);
                if (wrapped == styleIndex) continue;
                rowCell.SetAttributeValue("s", wrapped);
                changed = true;
            }

            // 3) 按合并后总宽度撑高行高
            var mergedWidth = 0.0;
            for (var c = firstCol; c <= lastCol; c++) mergedWidth += ColumnWidthOf(c);
            var height = MeasureRowHeight(text, Math.Max(1.0, mergedWidth / 2.5));
            var rowEl = sheetData.Elements(Ns + "row")
                .FirstOrDefault(r => (int?)r.Attribute("r") == firstRow);
            if (rowEl is not null)
            {
                var current = ParseDouble(rowEl.Attribute("ht")) ?? 0;
                if (height > current)
                {
                    rowEl.SetAttributeValue("ht", height.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                    rowEl.SetAttributeValue("customHeight", "1");
                }
            }
        }

        return changed;
    }

    private static int EstimateWrappedLineCount(string text, double widthChars)
    {
        var lines = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var width = 0.0;
            foreach (var ch in raw)
                width += ch > 0x2E7F ? 1.0 : 0.55;
            lines += Math.Max(1, (int)Math.Ceiling(width / Math.Max(1.0, widthChars)));
        }
        return Math.Max(1, lines);
    }

    // ==================== 工作表读写 ====================

    private static bool IsWorksheetEntry(string name)
        => name.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)
           && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
           && !name.Contains("_rels", StringComparison.OrdinalIgnoreCase);

    private static string[] LoadSharedStrings(ZipArchive zip)
    {
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return [];

        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        return document.Root?
                   .Elements(Ns + "si")
                   .Select(si => string.Concat(si.Descendants(Ns + "t").Select(t => t.Value)))
                   .ToArray()
               ?? [];
    }

    // ==================== 移除表单复选框控件 ====================

    /// <summary>
    /// 模板用 Excel 的「复选框控件」做勾选。这些控件是浮在单元格上的独立图形，锚点钉死在
    /// 下划线的空白处，还带着模板作者原来的勾选状态（有几行默认就是勾上的）。数据填进去以后
    /// 控件必然和文字错位、重复，所以导出时整组去掉，勾选状态改由单元格里的 ■ / □ 表达。
    ///
    /// 只处理真的有 ctrlProps 的模板：规格书 / 承认书模板里的 VML 是页眉 logo（legacyDrawingHF），
    /// 删了会丢公司标识。
    /// </summary>
    private static void StripFormControls(
        ZipArchive zip,
        string sheetName,
        Dictionary<string, XDocument> patched,
        HashSet<string> dropped)
    {
        var hasControls = zip.Entries.Any(e =>
            e.FullName.StartsWith("xl/ctrlProps/", StringComparison.OrdinalIgnoreCase));
        if (!hasControls) return;

        // 1) 工作表：去掉 <controls>（被 mc:AlternateContent 包着）和 legacyDrawing 引用
        if (patched.TryGetValue(sheetName, out var sheet) && sheet.Root is { } root)
        {
            foreach (var child in root.Elements().ToList())
            {
                if (child.Name.LocalName == "legacyDrawing")
                {
                    child.Remove();
                    continue;
                }

                if (child.Name.LocalName == "AlternateContent"
                    && child.ToString(SaveOptions.DisableFormatting).Contains("<controls", StringComparison.Ordinal))
                {
                    child.Remove();
                }
            }
        }

        // 2) 工作表关系：去掉指向 vmlDrawing / ctrlProps 的 Relationship
        var relsName = RelsPathOf(sheetName);
        var relsEntry = zip.GetEntry(relsName);
        if (relsEntry is not null)
        {
            var rels = LoadDocument(relsEntry);
            if (rels.Root is { } relsRoot)
            {
                foreach (var rel in relsRoot.Elements().ToList())
                {
                    var type = (string?)rel.Attribute("Type") ?? "";
                    if (type.EndsWith("/vmlDrawing", StringComparison.OrdinalIgnoreCase)
                        || type.Contains("/ctrlProp", StringComparison.OrdinalIgnoreCase))
                    {
                        rel.Remove();
                    }
                }

                patched[relsName] = rels;
            }
        }

        // 3) drawing：Excel 给每个控件留了个 hidden 的形状，一并删掉
        foreach (var entry in zip.Entries.Where(e =>
                     e.FullName.StartsWith("xl/drawings/drawing", StringComparison.OrdinalIgnoreCase)
                     && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var drawing = LoadDocument(entry);
            if (drawing.Root is null) continue;

            var placeholders = drawing.Root
                .Descendants()
                .Where(e => e.Name.LocalName is "twoCellAnchor" or "oneCellAnchor" or "absoluteAnchor")
                .Where(a => (a.Descendants().FirstOrDefault(d => d.Name.LocalName == "cNvPr")
                                 ?.Attribute("name")?.Value ?? "")
                    .StartsWith("Check Box", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (placeholders.Count == 0) continue;

            foreach (var anchor in placeholders)
                anchor.Remove();

            patched[entry.FullName] = drawing;
        }

        // 4) 部件本体与 [Content_Types] 里的登记一并清掉
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.StartsWith("xl/ctrlProps/", StringComparison.OrdinalIgnoreCase)
                || (entry.FullName.StartsWith("xl/drawings/vmlDrawing", StringComparison.OrdinalIgnoreCase)
                    && entry.FullName.EndsWith(".vml", StringComparison.OrdinalIgnoreCase)))
            {
                dropped.Add(entry.FullName);
            }
        }

        var typesEntry = zip.GetEntry("[Content_Types].xml");
        if (typesEntry is null) return;

        var types = LoadDocument(typesEntry);
        if (types.Root is null) return;

        foreach (var item in types.Root.Elements().ToList())
        {
            var partName = (string?)item.Attribute("PartName") ?? "";
            if (partName.StartsWith("/xl/ctrlProps/", StringComparison.OrdinalIgnoreCase)
                || partName.StartsWith("/xl/drawings/vmlDrawing", StringComparison.OrdinalIgnoreCase))
            {
                item.Remove();
            }
        }

        patched[typesEntry.FullName] = types;
    }

    private static XDocument LoadDocument(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    /// <summary>xl/worksheets/sheet1.xml → xl/worksheets/_rels/sheet1.xml.rels</summary>
    private static string RelsPathOf(string partName)
    {
        var slash = partName.LastIndexOf('/');
        var dir = slash < 0 ? "" : partName[..slash];
        var file = slash < 0 ? partName : partName[(slash + 1)..];
        return $"{dir}/_rels/{file}.rels";
    }

    /// <summary>把单元格当「坐标 → 文本」读写；只碰 sheetData，其余节点原样保留。</summary>
    private sealed class CellWriter(XElement sheetData, string[] sharedStrings)
    {
        public string? Read(string reference)
        {
            var cell = Find(reference);
            if (cell is null) return null;

            var type = (string?)cell.Attribute("t");
            if (type == "inlineStr")
                return cell.Element(Ns + "is")?.Value;

            var value = cell.Element(Ns + "v")?.Value;
            if (type == "s" && int.TryParse(value, out var index)
                && index >= 0 && index < sharedStrings.Length)
                return sharedStrings[index];

            return value;
        }

        public void Write(string reference, string text)
        {
            var (column, rowIndex) = SplitReference(reference);
            if (rowIndex <= 0 || column.Length == 0) return;

            var row = sheetData.Elements(Ns + "row")
                .FirstOrDefault(r => (int?)r.Attribute("r") == rowIndex);
            if (row is null) return;

            var cell = row.Elements(Ns + "c")
                .FirstOrDefault(c => string.Equals((string?)c.Attribute("r"), reference, StringComparison.OrdinalIgnoreCase));

            if (cell is null)
            {
                cell = new XElement(Ns + "c", new XAttribute("r", reference));
                var target = ColumnIndex(column);
                var before = row.Elements(Ns + "c")
                    .FirstOrDefault(c => ColumnIndex(ColumnOf((string?)c.Attribute("r"))) > target);
                if (before is null) row.Add(cell);
                else before.AddBeforeSelf(cell);
            }

            // 清掉旧的共享字符串引用 / 公式，换成 inlineStr，样式索引 s 保持不动
            cell.Elements(Ns + "v").Remove();
            cell.Elements(Ns + "f").Remove();
            cell.Elements(Ns + "is").Remove();
            cell.SetAttributeValue("t", "inlineStr");
            cell.Add(new XElement(Ns + "is",
                new XElement(Ns + "t", new XAttribute(Xml + "space", "preserve"), text)));
        }

        private XElement? Find(string reference)
            => sheetData.Elements(Ns + "row")
                .SelectMany(r => r.Elements(Ns + "c"))
                .FirstOrDefault(c => string.Equals((string?)c.Attribute("r"), reference, StringComparison.OrdinalIgnoreCase));
    }

    // ==================== 分页保护 ====================

    /// <summary>模板 workbook.xml 里 _xlnm.Print_Area 指定的打印区域（如 Sheet1!$A$1:$E$121）。</summary>
    private readonly record struct PrintAreaInfo(int FirstRow, int LastRow, int LastCol);

    private static PrintAreaInfo ReadPrintArea(ZipArchive zip)
    {
        try
        {
            var entry = zip.GetEntry("xl/workbook.xml");
            if (entry is null) return default;
            using var stream = entry.Open();
            var doc = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root is null) return default;
            var ns = root.Name.Namespace;
            var defined = root.Element(ns + "definedNames");
            if (defined is null) return default;
            foreach (var def in defined.Elements(ns + "definedName"))
            {
                if (!string.Equals((string?)def.Attribute("name"), "_xlnm.Print_Area", StringComparison.OrdinalIgnoreCase))
                    continue;
                var value = def.Value ?? "";
                var bang = value.LastIndexOf('!');
                var rangeRef = bang >= 0 ? value[(bang + 1)..] : value;
                var pair = rangeRef.Replace("$", "").Split(':');
                if (pair.Length == 0) continue;
                var (_, firstRow) = SplitReference(pair[0]);
                var (_, lastRow) = pair.Length > 1 ? SplitReference(pair[1]) : SplitReference(pair[0]);
                var (lastColName, _) = pair.Length > 1 ? SplitReference(pair[1]) : SplitReference(pair[0]);
                if (firstRow <= 0) continue;
                return new PrintAreaInfo(firstRow, Math.Max(firstRow, lastRow), Math.Max(1, ColumnIndex(lastColName)));
            }
        }
        catch
        {
            // 读不到打印区域就按整张表算
        }
        return default;
    }

    private static void UpdatePrintArea(XDocument workbook, PrintAreaInfo area)
    {
        var root = workbook.Root;
        if (root is null) return;
        var ns = root.Name.Namespace;
        var defined = root.Element(ns + "definedNames");
        if (defined is null) return;
        foreach (var def in defined.Elements(ns + "definedName"))
        {
            if (!string.Equals((string?)def.Attribute("name"), "_xlnm.Print_Area", StringComparison.OrdinalIgnoreCase))
                continue;
            var value = def.Value ?? "";
            var bang = value.LastIndexOf('!');
            var sheetName = bang >= 0 ? value[..bang] : "";
            var rangeRef = bang >= 0 ? value[(bang + 1)..] : value;
            var pair = rangeRef.Replace("$", "").Split(':');
            if (pair.Length == 0) continue;
            var (firstColName, firstRow) = SplitReference(pair[0]);
            var (lastColName, _) = pair.Length > 1 ? SplitReference(pair[1]) : SplitReference(pair[0]);
            def.Value = $"{sheetName}!${firstColName}${firstRow}:${lastColName}${area.LastRow}";
        }
    }

    /// <summary>
    /// 估算「适应一页宽」打印时每页能容纳的行高总量（磅）。
    /// 原理：A4 纸 595.3×841.9 磅，减去上下页边距得到正文高度；缩放到一页宽时，
    /// 缩放比 = 可打印宽度 / 表格总宽度，正文能放的行高 = 正文高度 / 缩放比。
    /// 套模板实测：电机类约 843 磅，遥控器类约 783 磅，与这里按列宽估算的结果一致。
    /// </summary>
    private static double ComputePageCapacity(XElement root, int printLastCol)
    {
        const double paperWidth = 595.3;
        const double paperHeight = 841.9;
        const double defaultMargin = 0.75 * 72.0;

        double Margin(string name, double fallback)
        {
            var margins = root.Element(Ns + "pageMargins");
            return ParseDouble(margins?.Attribute(name)) is { } v ? v * 72.0 : fallback;
        }

        var left = Margin("left", defaultMargin);
        var right = Margin("right", defaultMargin);
        var top = Margin("top", defaultMargin);
        var bottom = Margin("bottom", defaultMargin);
        var printableWidth = paperWidth - left - right;
        var printableHeight = paperHeight - top - bottom;
        if (printableWidth <= 0 || printableHeight <= 0) return 0;

        // 表格实际用到的列宽（字符宽度，Excel 列宽单位近似 7 像素 = 5.25 磅）
        var widths = new Dictionary<int, double>();
        var cols = root.Element(Ns + "cols");
        if (cols is not null)
        {
            foreach (var col in cols.Elements(Ns + "col"))
            {
                if (!int.TryParse((string?)col.Attribute("min"), out var min)) continue;
                if (!int.TryParse((string?)col.Attribute("max"), out var max)) continue;
                if (ParseDouble(col.Attribute("width")) is not { } w) continue;
                // 只展开前 64 列的区间，足够覆盖单据的表头区
                var cap = Math.Min(max, Math.Max(min + 63, 64));
                for (var i = min; i <= cap; i++) widths[i] = w;
            }
        }
        var defaultWidth = ParseDouble(root.Element(Ns + "sheetFormatPr")?.Attribute("defaultColWidth")) ?? 8.43;

        // 打印区域末尾列号；没有打印区域时按表格里横向合并区的最右列估算
        var lastCol = Math.Max(1, printLastCol);
        var maxMergeCol = 0;
        foreach (var merge in root.Element(Ns + "mergeCells")?.Elements(Ns + "mergeCell") ?? Enumerable.Empty<XElement>())
        {
            var r = (string?)merge.Attribute("ref");
            if (string.IsNullOrEmpty(r)) continue;
            var pair = r.Split(':');
            if (pair.Length != 2) continue;
            var (lastColName, _) = SplitReference(pair[1]);
            maxMergeCol = Math.Max(maxMergeCol, ColumnIndex(lastColName));
        }
        if (maxMergeCol > lastCol) lastCol = maxMergeCol;

        // 列宽（字符数）换成磅：LibreOffice 实测 A4 这一组列宽（合计 97.625 字符）对应约 566 磅，
        // 即 1 字符 ≈ 5.8 磅；用它算出的缩放比与 PDF 里实测的 0.871（电机）/0.84（遥控器）一致。
        const double ptPerChar = 5.8;
        var totalWidthPt = 0.0;
        for (var c = 1; c <= lastCol; c++)
        {
            var chars = widths.TryGetValue(c, out var w) ? w : defaultWidth;
            totalWidthPt += chars * ptPerChar;
        }
        if (totalWidthPt <= 0) return 0;

        var scale = Math.Min(1.0, printableWidth / totalWidthPt);
        if (scale <= 0) return 0;
        // 页眉/页脚会占掉正文区的一部分，留一点余量避免估算略大时 LibreOffice 提前分页。
        return printableHeight / scale * PageSafety;
    }

    /// <summary>
    /// 按行高倒推手动分页符，保证：
    /// 1) 普通页边界落在行与行之间；
    /// 2) 纵向合并块 / 高行整体挪到下一页，不跨页切开；
    /// 3) 单个块本身超过一页时无法避免跨页，前面已按文字行拆成多块，页边界落在文字行之间；
    /// 4) 节标题行（A:E 全行合并、文字以 ①～⑩ 开头，或加粗小节行）不单独留在页尾，跟着它的内容行同页。
    /// 模板原有分页符（如确认栏后的分页）作为强制分页保留；若它恰好落在块内部，前移到块首之前。
    /// </summary>
    private static void AddPageBreaks(XDocument sheet, double capacity, int printLastRow, string[] sharedStrings)
    {
        var root = sheet.Root;
        var sheetData = root?.Element(Ns + "sheetData");
        if (root is null || sheetData is null || capacity <= 0) return;

        // 行高表
        var heights = new Dictionary<int, double>();
        var lastRow = 0;
        foreach (var row in sheetData.Elements(Ns + "row"))
        {
            var n = (int?)row.Attribute("r");
            if (n is null) continue;
            heights[n.Value] = ParseDouble(row.Attribute("ht")) ?? 16.5;
            lastRow = Math.Max(lastRow, n.Value);
        }
        if (lastRow <= 0) return;
        if (printLastRow > 0 && printLastRow < lastRow) lastRow = printLastRow;

        // 纵向合并块：高度记到首行累计，块内其余行跳过；页边界不能落在块内部
        var blockEnds = new Dictionary<int, int>();
        var blockStartOf = new Dictionary<int, int>();
        foreach (var merge in root.Element(Ns + "mergeCells")?.Elements(Ns + "mergeCell") ?? Enumerable.Empty<XElement>())
        {
            var r = (string?)merge.Attribute("ref");
            if (string.IsNullOrEmpty(r)) continue;
            var pair = r.Split(':');
            if (pair.Length != 2) continue;
            var (_, rowA) = SplitReference(pair[0]);
            var (_, rowB) = SplitReference(pair[1]);
            if (rowB <= rowA) continue;
            if (!blockEnds.TryGetValue(rowA, out var old) || rowB > old) blockEnds[rowA] = rowB;
            for (var k = rowA; k <= rowB; k++) blockStartOf[k] = rowA;
        }

        // 节标题行：A:E 全行合并且文本以圈号数字开头（如「⑥ 智能接入 Smart Connectivity」）。
        // 这类行单独落在页尾会让下一页开头缺标题，分页时把它与紧随其后的内容行绑成一组。
        var headerRows = FindSectionHeaderRows(root, sheetData, sharedStrings);

        // 有文字的行。模板里有些行只是留白占位（如电机承认书第 26、27 行：无文字、仅有一根上边框线），
        // 模板自带的强制分页符落在这类空行之后时，上一页放满后空行会被单独挤成一页空白页。
        // 这类强制分页符在排版前就丢弃，让空行跟着后面的内容走，不单独占页。
        var rowsWithText = new HashSet<int>();
        foreach (var row in sheetData.Elements(Ns + "row"))
        {
            var n = (int?)row.Attribute("r");
            if (n is null) continue;
            foreach (var cell in row.Elements(Ns + "c"))
            {
                if (!string.IsNullOrWhiteSpace(ReadCellText(cell, sharedStrings)))
                {
                    rowsWithText.Add(n.Value);
                    break;
                }
            }
        }

        // 模板原有分页符作为强制分页；落在块内部的移到块首之前
        var forced = new SortedSet<int>();
        var existingBreaks = root.Element(Ns + "rowBreaks");
        var hadExisting = existingBreaks is not null;
        if (existingBreaks is not null)
        {
            foreach (var brk in existingBreaks.Elements(Ns + "brk"))
            {
                if (!int.TryParse((string?)brk.Attribute("id"), out var id)) continue;
                if (id <= 0) continue;
                // 分页符所在行本身是空行：说明它只是把空白占位行隔成一页，丢弃
                if (!rowsWithText.Contains(id)) continue;
                var forcedId = id;
                if (blockStartOf.TryGetValue(forcedId, out var start) && start < forcedId)
                    forcedId = start - 1;
                if (forcedId > 0) forced.Add(forcedId);
            }
        }

        var firstRow = heights.Keys.Where(k => k > 0).DefaultIfEmpty(1).Min();
        var breaks = new SortedSet<int>(forced);
        double used = 0;
        var pageHasContent = false;
        foreach (var r in Enumerable.Range(firstRow, lastRow - firstRow + 1))
        {
            // 已在块首行处理过
            if (blockStartOf.TryGetValue(r, out var s) && s < r) continue;

            var end = blockEnds.TryGetValue(r, out var e) ? e : r;
            var unitHeight = 0.0;
            for (var k = r; k <= end; k++) unitHeight += heights.TryGetValue(k, out var bh) ? bh : 16.5;

            // 节标题行：把下一个非空行（内容行或下一节标题）的高度一并算进来，
            // 当前页放不下「标题+内容」时把标题挪到下一页，避免孤立标题留在页尾。
            var keepWithNext = headerRows.Contains(r) && r < lastRow;
            var nextHeight = 0.0;
            if (keepWithNext)
            {
                var next = r + 1;
                while (next <= lastRow && next <= end) next++;
                if (next <= lastRow)
                {
                    var nextEnd = blockEnds.TryGetValue(next, out var ne) ? ne : next;
                    for (var k = next; k <= nextEnd; k++) nextHeight += heights.TryGetValue(k, out var bh) ? bh : 16.5;
                }
            }

            // 不是一页起点，且当前页放不下：把整块推到下一页
            if (pageHasContent && used + unitHeight + nextHeight > capacity)
            {
                if (r > firstRow) breaks.Add(r - 1);
                used = 0;
                pageHasContent = false;
            }

            used += unitHeight;
            pageHasContent = true;

            // 强制分页：第 end 行之后另起一页，但若下一行本身也是块的一部分则忽略
            if (forced.Contains(end))
            {
                used = 0;
                pageHasContent = false;
            }
        }

        var rowBreaks = existingBreaks;
        if (rowBreaks is null)
        {
            rowBreaks = new XElement(Ns + "rowBreaks");
            InsertWorksheetChild(root, rowBreaks, "rowBreaks");
        }
        var kept = breaks.Where(b => b > 0 && b < lastRow).ToList();
        if (!hadExisting && kept.Count == 0) return;
        rowBreaks.RemoveNodes();
        foreach (var b in kept)
        {
            rowBreaks.Add(new XElement(Ns + "brk",
                new XAttribute("id", b), new XAttribute("max", 16383), new XAttribute("man", "1")));
        }
        rowBreaks.SetAttributeValue("count", kept.Count);
        rowBreaks.SetAttributeValue("manualBreakCount", kept.Count);
    }

    // 圈号数字 ① 到 ⑳（U+2460..U+2473），以及 ⑴ 等括号数字（U+2474..U+2487）也当作节标题
    private static readonly HashSet<char> SectionNumberMarks = new(
        Enumerable.Range(0x2460, 20).Select(c => (char)c)
            .Concat(Enumerable.Range(0x2474, 20).Select(c => (char)c)));

    /// <summary>
    /// 找「节标题行」：整行合并（A:E 这种横跨全宽的合并区）、行内只有一两行短文字、
    /// 且文字以圈号数字开头（模板里小节标题统一写成「① 控制器按键与运行 Controller Keys…」）。
    /// </summary>
    private static HashSet<int> FindSectionHeaderRows(XElement root, XElement sheetData, string[] sharedStrings)
    {
        var result = new HashSet<int>();
        var merges = root.Element(Ns + "mergeCells");
        if (merges is null) return result;

        // 行号 → 该行合并区跨度最大的列数
        var rowMergeSpan = new Dictionary<int, int>();
        foreach (var merge in merges.Elements(Ns + "mergeCell"))
        {
            var r = (string?)merge.Attribute("ref");
            if (string.IsNullOrEmpty(r)) continue;
            var pair = r.Split(':');
            if (pair.Length != 2) continue;
            var (colA, rowA) = SplitReference(pair[0]);
            var (colB, rowB) = SplitReference(pair[1]);
            if (rowA != rowB) continue;
            var span = ColumnIndex(colB) - ColumnIndex(colA) + 1;
            rowMergeSpan[rowA] = rowMergeSpan.TryGetValue(rowA, out var old) ? Math.Max(old, span) : span;
        }

        foreach (var row in sheetData.Elements(Ns + "row"))
        {
            var n = (int?)row.Attribute("r");
            if (n is null || !rowMergeSpan.TryGetValue(n.Value, out var span) || span < 4) continue;
            var cell = row.Elements(Ns + "c").FirstOrDefault();
            if (cell is null) continue;
            var text = ReadCellText(cell, sharedStrings);
            if (string.IsNullOrWhiteSpace(text)) continue;
            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (trimmed.Length == 0 || !SectionNumberMarks.Contains(trimmed[0])) continue;
            result.Add(n.Value);
        }
        return result;
    }

    /// <summary>读单元格文本：兼容 inlineStr 与共享字符串（模板里的标题都是共享字符串）。</summary>
    private static string? ReadCellText(XElement cell, string[] sharedStrings)
    {
        var isEl = cell.Element(Ns + "is");
        if (isEl is not null) return isEl.Value;
        var type = (string?)cell.Attribute("t");
        var value = cell.Element(Ns + "v")?.Value;
        if (type == "s" && int.TryParse(value, out var idx) && idx >= 0 && idx < sharedStrings.Length)
            return sharedStrings[idx];
        return value;
    }

    private static void InsertWorksheetChild(XElement root, XElement child, string name)
    {
        // OOXML CT_Worksheet 的元素顺序（与 XlsxWorksheetOrderFixer 保持一致）
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["sheetPr"] = 1, ["dimension"] = 2, ["sheetViews"] = 3, ["sheetFormatPr"] = 4,
            ["cols"] = 5, ["sheetData"] = 6, ["sheetCalcPr"] = 7, ["sheetProtection"] = 8,
            ["protectedRanges"] = 9, ["scenarios"] = 10, ["autoFilter"] = 11, ["sortState"] = 12,
            ["dataConsolidate"] = 13, ["customSheetViews"] = 14, ["mergeCells"] = 15,
            ["phoneticPr"] = 16, ["conditionalFormatting"] = 17, ["dataValidations"] = 18,
            ["hyperlinks"] = 19, ["printOptions"] = 20, ["pageMargins"] = 21, ["pageSetup"] = 22,
            ["headerFooter"] = 23, ["rowBreaks"] = 24, ["colBreaks"] = 25, ["customProperties"] = 26,
            ["cellWatches"] = 27, ["ignoredErrors"] = 28, ["smartTags"] = 29, ["drawing"] = 30,
            ["legacyDrawing"] = 31, ["legacyDrawingHF"] = 32, ["picture"] = 33, ["oleObjects"] = 34,
            ["controls"] = 35, ["webPublishItems"] = 36, ["tableParts"] = 37, ["extLst"] = 38
        };
        var rank = order.TryGetValue(name, out var r) ? r : 1000;
        var before = root.Elements().FirstOrDefault(e =>
            (order.TryGetValue(e.Name.LocalName, out var er) ? er : 1000) > rank);
        if (before is not null) before.AddBeforeSelf(child);
        else root.Add(child);
    }

    /// <summary>PDF 右侧被裁的根因：模板按固定缩放打印，表格比 A4 宽。改成适应一页宽。</summary>
    private static void FitToOnePageWidth(XDocument sheet)
    {
        var root = sheet.Root;
        if (root is null) return;

        var sheetPr = root.Element(Ns + "sheetPr");
        if (sheetPr is null)
        {
            sheetPr = new XElement(Ns + "sheetPr");
            root.AddFirst(sheetPr);
        }

        var pageSetupPr = sheetPr.Element(Ns + "pageSetUpPr");
        if (pageSetupPr is null)
        {
            pageSetupPr = new XElement(Ns + "pageSetUpPr");
            sheetPr.Add(pageSetupPr);
        }

        pageSetupPr.SetAttributeValue("fitToPage", "1");

        var pageSetup = root.Element(Ns + "pageSetup");
        if (pageSetup is null) return;

        pageSetup.SetAttributeValue("fitToWidth", "1");
        pageSetup.SetAttributeValue("fitToHeight", "0");
        pageSetup.Attribute("scale")?.Remove();
    }

    /// <summary>
    /// 按行号抬高模板里写死的行高；只在现有高度不够时才改，不压缩原版式。
    /// </summary>
    private static void ApplyRowHeights(XDocument sheet, IReadOnlyDictionary<int, double>? rowHeights)
    {
        if (rowHeights is null || rowHeights.Count == 0) return;

        var sheetData = sheet.Root?.Element(Ns + "sheetData");
        if (sheetData is null) return;

        foreach (var (rowIndex, height) in rowHeights)
        {
            if (height <= 0) continue;
            var row = sheetData.Elements(Ns + "row")
                .FirstOrDefault(r => (int?)r.Attribute("r") == rowIndex);
            if (row is null) continue;

            var current = (double?)row.Attribute("ht") ?? 0;
            if (current >= height) continue;

            row.SetAttributeValue("ht", height.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            row.SetAttributeValue("customHeight", "1");
        }
    }

    /// <summary>
    /// 按文本长度估算合并单元格需要的行高（磅）。C:E 合并格宽约 61 字符单位，
    /// 13pt 字体下每行约容 24 个汉字，每行约 17.5 磅高，加上下边距；显式换行与自动折行都计入。
    /// 业务上「产品操作说明」及以下的行都用它撑高，避免模板写死 60 磅把长文本裁掉。
    /// 返回值不封顶：超过 Excel 单行上限（409 磅）时，<c>TryFill</c> 会自动拆成多行并纵向合并。
    /// </summary>
    public static double MeasureRowHeight(string? text, double widthChars = 24.0)
    {
        if (string.IsNullOrWhiteSpace(text)) return 17.5;
        const double lineHeight = 17.5;
        const double padding = 8.0;

        var lines = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var width = 0.0;
            foreach (var ch in raw)
            {
                // 中文/全角算 1 个汉字宽，ASCII 算半个
                width += ch > 0x2E7F ? 1.0 : 0.55;
            }
            lines += Math.Max(1, (int)Math.Ceiling(width / Math.Max(1.0, widthChars)));
        }

        return lines * lineHeight + padding;
    }

    // ==================== 填空：写到模板的下划线上 ====================

    private static readonly string[] CustomHints = ["（自定义填写）", "(自定义填写)", "自定义填写"];

    /// <summary>
    /// 「□Other________」「□其它Other（自定义填写）」这类格子，模板已经印好了填写位置。
    /// 有下划线就把值写在横线上（两侧留等长下划线，像手写填进去），
    /// 没有下划线但有「自定义填写」字样就替换那几个字，两者都没有才另起一行追加。
    /// </summary>
    private static string MergeAppend(string? current, string text)
    {
        if (string.IsNullOrWhiteSpace(current)) return text;

        if (FindUnderline(current) is { } blank)
        {
            var padTotal = Math.Max(0, blank.Length - text.Length);
            var left = padTotal / 2;
            var right = padTotal - left;
            var filled = new string('_', left) + text + new string('_', right);
            return current[..blank.Start] + filled + current[(blank.Start + blank.Length)..];
        }

        foreach (var hint in CustomHints)
        {
            var index = current.IndexOf(hint, StringComparison.Ordinal);
            if (index < 0) continue;
            return current[..index] + " " + text + current[(index + hint.Length)..];
        }

        return current.TrimEnd() + "\n" + text;
    }

    /// <summary>找连续 3 个以上的下划线（模板的填写横线）。</summary>
    private static (int Start, int Length)? FindUnderline(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] != '_')
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && text[i] == '_') i++;
            if (i - start >= 3) return (start, i - start);
        }

        return null;
    }

    // ==================== 勾选：在模板原有说明上打勾 ====================

    /// <summary>
    /// 模板格子里的「□433.92 MHz  □447.x MHz」这类说明原样保留，
    /// 只把用户选中的选项前面换成 ☑；模板里没方框的（「室内　室外」）就在选项前补一个。
    /// 一个都没对上时补在末尾，数据不丢。
    /// </summary>
    private static string MarkOptions(
        string? templateText,
        IReadOnlyList<string> options,
        IReadOnlyList<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(templateText))
        {
            // 模板这一行是空白的：按候选整排画出来，未选中的留 ☐
            if (candidates.Count == 0)
                return string.Join("  ", options.Select(o => CheckedMark + o));

            var rendered = candidates
                .Select(c => (options.Any(o => SameOption(o, c)) ? CheckedMark : UncheckedMark) + c)
                .ToList();

            // 候选里没有的自由填写值补在末尾，别丢
            var extras = options.Where(o => !candidates.Any(c => SameOption(o, c))).ToList();
            if (extras.Count > 0)
                rendered.Add(string.Join("  ", extras.Select(o => CheckedMark + o)));

            return string.Join("  ", rendered);
        }

        var chars = templateText.ToCharArray();
        var inserts = new List<int>();
        var hits = 0;

        foreach (var option in options)
        {
            var span = FindOption(chars, option);
            if (span is null) continue;

            // 每个选项都以方框开头，往前找最近的方框就是它自己的；
            // 中间隔着「是 JST」「（Li-ion）」这类前后缀文字也照样认。
            var mark = FindMarkBefore(chars, span.Value.Start);
            if (mark >= 0)
            {
                chars[mark] = CheckedMark;
                hits++;
                continue;
            }

            inserts.Add(span.Value.Start);
            hits++;
        }

        var result = new string(chars);
        foreach (var index in inserts.OrderByDescending(x => x))
            result = result.Insert(index, CheckedMark.ToString());

        if (hits == 0)
            result += "\n" + string.Join("  ", options.Select(o => CheckedMark + o));

        // 未勾选的方框统一成 ☐（U+2610），与已勾选的 ☑（U+2611）同属一个字符区段，
        // 字体回落一致，大小和基线才对得齐；模板里残留的 '£' 乱码方框也一并归一。
        return result.Replace('£', '☐').Replace('□', '☐');
    }

    private static (int Start, int Length)? FindOption(char[] text, string option)
    {
        var source = new string(text);

        foreach (var needle in Needles(option))
        {
            var exact = source.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (exact >= 0) return (exact, needle.Length);
        }

        // 模板里的选项常带不定长空格，压缩空白后再比一次
        var map = new List<int>(source.Length);
        var compact = new StringBuilder(source.Length);
        for (var i = 0; i < source.Length; i++)
        {
            if (char.IsWhiteSpace(source[i])) continue;
            map.Add(i);
            compact.Append(char.ToLowerInvariant(source[i]));
        }

        var flat = compact.ToString();
        foreach (var needle in Needles(option))
        {
            var target = new string(needle.Where(c => !char.IsWhiteSpace(c))
                .Select(char.ToLowerInvariant).ToArray());
            if (target.Length == 0) continue;

            var pos = flat.IndexOf(target, StringComparison.Ordinal);
            if (pos >= 0)
                return (map[pos], map[pos + target.Length - 1] - map[pos] + 1);
        }

        return null;
    }

    /// <summary>同一选项的几种写法：原文、中文片段、英文片段（页面上「With Plug 有」对应模板「□With Plug 是」）。</summary>
    private static IEnumerable<string> Needles(string option)
    {
        var raw = option.Trim();
        if (raw.Length == 0) yield break;
        yield return raw;

        var cn = new string(raw.Where(IsChinese).ToArray());
        if (cn.Length >= 2 && !string.Equals(cn, raw, StringComparison.Ordinal))
            yield return cn;

        var en = new string(raw
                .Where(c => c < 128 && (char.IsLetterOrDigit(c) || c == ' ' || c == '.' || c == '/' || c == '-'))
                .ToArray())
            .Trim();
        if (en.Length >= 2
            && !string.Equals(en, raw, StringComparison.Ordinal)
            && !string.Equals(en, cn, StringComparison.Ordinal))
            yield return en;
    }

    /// <summary>选项与候选是否是同一个东西：忽略空白与大小写，允许「Standard」对上「捷昌Standard」。</summary>
    private static bool SameOption(string option, string candidate)
    {
        static string Normalize(string value)
            => new(value.Where(c => !char.IsWhiteSpace(c)).ToArray());

        var a = Normalize(option).ToLowerInvariant();
        var b = Normalize(candidate).ToLowerInvariant();
        if (a.Length == 0 || b.Length == 0) return false;
        return a == b || b.Contains(a, StringComparison.Ordinal) || a.Contains(b, StringComparison.Ordinal);
    }

    private static bool IsChinese(char c) => c >= 0x4E00 && c <= 0x9FFF;

    private static bool IsMark(char c) => c is '□' or '£' or '口' or '☐' or '◻' or '■' or '☒' or '☑' or '√';

    /// <summary>匹配点往前 12 个字符内最近的方框；模板里最长的选项块也不会超过这个跨度。</summary>
    private static int FindMarkBefore(char[] chars, int start)
    {
        for (var i = start - 1; i >= 0 && i >= start - 12; i--)
        {
            if (IsMark(chars[i])) return i;
        }

        return -1;
    }

    private static List<string> SplitOptions(string? raw)
        => (raw ?? "")
            .Split([',', '，', ';', '；', '、', '|'], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();

    // ==================== 坐标工具 ====================

    private static (string Column, int Row) SplitReference(string reference)
    {
        var i = 0;
        while (i < reference.Length && char.IsLetter(reference[i])) i++;
        var column = reference[..i].ToUpperInvariant();
        var rest = reference[i..];
        return int.TryParse(rest, out var row) ? (column, row) : (column, 0);
    }

    private static string ColumnOf(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return "";
        var i = 0;
        while (i < reference.Length && char.IsLetter(reference[i])) i++;
        return reference[..i].ToUpperInvariant();
    }

    /// <summary>A=1, B=2 ... Z=26, AA=27（1 基，便于比较顺序）。</summary>
    private static int ColumnIndex(string columnName)
    {
        var index = 0;
        foreach (var ch in columnName)
        {
            if (ch < 'A' || ch > 'Z') return 0;
            index = index * 26 + (ch - 'A' + 1);
        }

        return index;
    }
}
