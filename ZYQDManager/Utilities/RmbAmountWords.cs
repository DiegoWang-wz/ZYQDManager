using System.Text;

namespace ZYQDManager.Utilities;

/// <summary>
/// 人民币金额大写。内销合同底部的「价税合计：人民币××元整(￥ …)」用它生成。
/// </summary>
public static class RmbAmountWords
{
    private static readonly char[] Digits = "零壹贰叁肆伍陆柒捌玖".ToCharArray();

    /// <summary>从右往左每 4 位一节。</summary>
    private static readonly string[] Sections = ["", "万", "亿", "万亿"];

    private static readonly string[] GroupUnits = ["仟", "佰", "拾", ""];

    /// <summary>格式化成「壹拾壹万玖仟元整」。金额为空或异常时返回「零元整」。</summary>
    public static string Format(double amount)
    {
        if (double.IsNaN(amount) || double.IsInfinity(amount))
            return "零元整";

        var negative = amount < 0;
        var cents = (long)Math.Round(Math.Abs(amount) * 100, MidpointRounding.AwayFromZero);
        if (cents == 0)
            return "零元整";

        var yuan = cents / 100;
        var jiao = (int)(cents % 100 / 10);
        var fen = (int)(cents % 10);

        var sb = new StringBuilder();
        if (negative)
            sb.Append('负');

        if (yuan > 0)
            sb.Append(ConvertInteger(yuan)).Append('元');

        if (jiao == 0 && fen == 0)
        {
            sb.Append('整');
            return sb.ToString();
        }

        if (jiao > 0)
            sb.Append(Digits[jiao]).Append('角');
        else if (yuan > 0)
            sb.Append('零');

        if (fen > 0)
            sb.Append(Digits[fen]).Append('分');
        else
            sb.Append('整');

        return sb.ToString();
    }

    private static string ConvertInteger(long value)
    {
        if (value == 0)
            return "零";

        var groups = new List<int>();
        var rest = value;
        while (rest > 0)
        {
            groups.Add((int)(rest % 10000));
            rest /= 10000;
        }

        var sb = new StringBuilder();
        var pendingZero = false;
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            var group = groups[i];
            if (group == 0)
            {
                // 中间整节为零：只在后面还有非零节时才补一个「零」
                if (sb.Length > 0)
                    pendingZero = true;
                continue;
            }

            // 本节不足 4 位（高位为零）或前面有整节零，都要补「零」
            if (sb.Length > 0 && (pendingZero || group < 1000))
                sb.Append('零');

            pendingZero = false;
            sb.Append(ConvertGroup(group)).Append(Sections[i]);
        }

        return sb.ToString();
    }

    private static string ConvertGroup(int group)
    {
        var digits = new[]
        {
            group / 1000,
            group / 100 % 10,
            group / 10 % 10,
            group % 10
        };

        var sb = new StringBuilder();
        var zeroPending = false;
        for (var i = 0; i < 4; i++)
        {
            if (digits[i] == 0)
            {
                if (sb.Length > 0)
                    zeroPending = true;
                continue;
            }

            if (zeroPending)
            {
                sb.Append('零');
                zeroPending = false;
            }

            sb.Append(Digits[digits[i]]).Append(GroupUnits[i]);
        }

        return sb.ToString();
    }
}
