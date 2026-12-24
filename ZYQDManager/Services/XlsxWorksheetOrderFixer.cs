using System.IO.Compression;
using System.Xml.Linq;

namespace ZYQDManager.Services;

/// <summary>
/// 修正 ClosedXML 保存后的 worksheet 子元素顺序。
/// ClosedXML 把 &lt;drawing&gt; 追加在 &lt;legacyDrawingHF&gt; 之后，而 OOXML 规定 drawing
/// 必须排在 headerFooter 之前、legacyDrawingHF 之前，Excel 因此提示「部分内容有问题」。
/// 只重排根节点直接子元素，其它部件原样搬运。
/// </summary>
internal static class XlsxWorksheetOrderFixer
{
    /// <summary>
    /// OOXML 规定 CT_Worksheet 子元素顺序：sheetData → sheetCalcPr → sheetProtection →
    /// protectedRanges → scenarios → autoFilter → sortState → dataConsolidate → customSheetViews →
    /// mergeCells → phoneticPr → conditionalFormatting → dataValidations → hyperlinks →
    /// printOptions → pageMargins → pageSetup → headerFooter → rowBreaks → colBreaks →
    /// customProperties → cellWatches → ignoredErrors → smartTags → drawing → legacyDrawing →
    /// legacyDrawingHF → picture → oleObjects → controls → webPublishItems → tableParts → extLst。
    /// </summary>
    private static readonly Dictionary<string, int> Order = new(StringComparer.OrdinalIgnoreCase)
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

    public static byte[] Fix(byte[] xlsx)
    {
        try
        {
            using var source = new MemoryStream(xlsx, writable: false);
            using var zip = new ZipArchive(source, ZipArchiveMode.Read);
            using var output = new MemoryStream();

            using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                foreach (var entry in zip.Entries)
                {
                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    using var destination = copy.Open();
                    using var origin = entry.Open();

                    if (entry.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)
                        && entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                        && !entry.FullName.Contains("_rels", StringComparison.OrdinalIgnoreCase))
                    {
                        var doc = XDocument.Load(origin, LoadOptions.PreserveWhitespace);
                        if (doc.Root is not null) Reorder(doc.Root);
                        doc.Save(destination);
                    }
                    else
                    {
                        origin.CopyTo(destination);
                    }
                }
            }

            return output.ToArray();
        }
        catch
        {
            // 重排失败时退回原文件，不阻断导出
            return xlsx;
        }
    }

    private static void Reorder(XElement root)
    {
        var children = root.Elements().ToList();
        var reordered = children
            .Select((e, i) => (Element: e, Rank: Order.TryGetValue(e.Name.LocalName, out var r) ? r : 1000, Index: i))
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Index)
            .Select(x => x.Element)
            .ToList();

        foreach (var child in reordered)
            child.Remove();

        foreach (var child in reordered)
            root.Add(child);
    }
}
