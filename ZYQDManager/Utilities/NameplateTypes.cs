namespace ZYQDManager.Utilities;

/// <summary>合同基础铭牌类型（可空；非空时仅允许下列值）。</summary>
public static class NameplateTypes
{
    public const string Laser = "镭雕铭牌";
    /// <summary>旧值：历史数据仍可能保存该值，下拉不再提供，但允许读写。</summary>
    public const string LegacySticker = "打印贴纸";
    public const string StickerProduct = "打印贴纸(贴产品)";
    public const string StickerInnerBox = "打印贴纸(贴内盒)";
    public const string Outsourced = "外购铭牌";

    /// <summary>下拉可选项（不含旧值「打印贴纸」）。</summary>
    public static readonly string[] All = [Laser, StickerProduct, StickerInnerBox, Outsourced];

    /// <summary>保存 / 导入时允许的值：新选项 + 历史遗留的旧值。</summary>
    private static readonly string[] Allowed = [Laser, LegacySticker, StickerProduct, StickerInnerBox, Outsourced];

    /// <summary>下拉选项：当前值若为历史旧值「打印贴纸」，额外保留该项以便显示，不主动提供给新数据。</summary>
    public static string[] OptionsFor(string? current)
    {
        var s = (current ?? "").Trim();
        return s == LegacySticker ? [Laser, LegacySticker, StickerProduct, StickerInnerBox, Outsourced] : All;
    }

    public static bool IsAllowedOrEmpty(string? value)
    {
        var s = (value ?? "").Trim();
        return s.Length == 0 || Allowed.Contains(s);
    }

    /// <summary>是否为历史旧值「打印贴纸」：新业务需改为「打印贴纸(贴产品)」或「打印贴纸(贴内盒)」。</summary>
    public static bool IsLegacy(string? value)
        => string.Equals((value ?? "").Trim(), LegacySticker, StringComparison.Ordinal);

    public static string? Normalize(string? value)
    {
        var s = (value ?? "").Trim();
        return s.Length == 0 ? null : s;
    }
}
