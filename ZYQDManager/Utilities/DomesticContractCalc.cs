using ZYQDManager.DataModels;

namespace ZYQDManager.Utilities;

/// <summary>
/// 内销合同明细的金额口径，与模板内公式一致：
/// 含税合计 = 数量 × 含税单价；不含税单价 = 含税单价 ÷ (1 + 税率)；
/// 金额合计 = 数量 × 不含税单价；税额 = 含税合计 − 金额合计。
/// 界面每次改动和保存前都调这里，保证「显示的值」与「落库的值」同一套算法。
/// </summary>
public static class DomesticContractCalc
{
    public const double DefaultTaxRate = 0.13;

    public static void Apply(ZyqdDomesticContractItemModel line)
    {
        if (line.TaxRate < 0)
            line.TaxRate = DefaultTaxRate;

        line.AmountInclTax = line.Qty * line.PriceInclTax;
        line.PriceExclTax = line.TaxRate > 0
            ? line.PriceInclTax / (1 + line.TaxRate)
            : line.PriceInclTax;
        line.AmountExclTax = line.PriceExclTax * line.Qty;
        line.TaxAmount = line.AmountInclTax - line.AmountExclTax;
    }

    /// <summary>重算所有行并回填抬头三个合计字段。</summary>
    public static void ApplyAll(ZyqdDomesticContractModel header, IEnumerable<ZyqdDomesticContractItemModel> lines)
    {
        double incl = 0, excl = 0, tax = 0;
        foreach (var line in lines)
        {
            Apply(line);
            incl += line.AmountInclTax;
            excl += line.AmountExclTax;
            tax += line.TaxAmount;
        }

        header.TotalInclTax = incl;
        header.TotalExclTax = excl;
        header.TotalTax = tax;
    }
}
