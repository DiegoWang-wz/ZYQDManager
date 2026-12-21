using System.Diagnostics;
using System.Globalization;
using System.Text;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 内销合同 PDF 的本机回退：先生成一份 A4 排版的 HTML（.NET 写盘不会被公司加密客户端加密），
/// 再用 Edge/Chrome 无头模式 --print-to-pdf 转成 PDF。
///
/// 正常路径仍是 <see cref="LibreOfficePdfService.ConvertXlsxToPdfAsync"/>；
/// 只有在那条路拿不到明文 PDF（本机装了文件加密客户端，soffice 产出的 PDF 是密文，
/// 且解密服务 3.246 看不到本机路径）时才走这里。
/// </summary>
public class DomesticContractPdfService
{
    private const string SupplierName = "浙江捷昌线性驱动科技股份有限公司";
    private const string SupplierAddress = "新昌县省级高新技术产业园区";
    private const string SupplierTel = "0575-86297980";

    /// <summary>
    /// 条款正文：与 wwwroot/Templates/内销/内销合同模板.xlsx 第 15-25 行保持一致
    /// （五续、七的续行没有编号，编号数组对应位置留空）。
    /// </summary>
    private static readonly string[] TermTexts =
    [
        "检验标准及时效：技术参数及性能按供方产品技术标准。如对产品有异议，需方须自收到货后三天内向供方以书面传真方式提出，逾时则视为无异议接受。",
        "运输方式及费用分担：产品由供方公路运输至需方所在地，运费由供方承担。",
        "供货期：{0}",
        "付款条件：{1}",
        "如需方未能按本条约定支付货款的，供方有权不发货并解除合同，同时需方要赔偿由此对供方产生的全部损失。",
        "发票：发货后20个工作日内供方向需方开具符合国家税务标准的增值税专用发票。",
        "保修条款：供方自交货之日起对产品提供五年免费质保服务。保质期内，对退回的产品经检验确存在质量缺陷的，供方将免费进行维修或更换。",
        "下列范围不属于免费服务范围：超过保修期限的；未按产品使用说明的要求使用，维护，保管而造成损坏的；用户私自拆装改造的；非使用捷昌配套的控制器，手控器的；因不可抗力造成损坏的。",
        "所有产品维修均为寄到供方工厂进行维修。",
        "争议解决：与本合同有关的一切争议，双方应本着相互理解的原则，尽量通过友好协商解决，若协商未果，双方同意将该等争议提交供原告方所在地法院解决。",
        "本协议一式两份，双方各执一份，经签字盖章后即可生效，传真件同具法律效力。"
    ];

    /// <summary>条款编号：续行（五续、七的续行）留空。</summary>
    private static readonly string[] TermLabels =
        ["二．", "三．", "四．", "五．", "", "六．", "七．", "", "", "八．", "九．"];

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ILogger<DomesticContractPdfService> _log;

    public DomesticContractPdfService(ILogger<DomesticContractPdfService> log)
    {
        _log = log;
    }

    public async Task<byte[]> BuildAsync(
        ZyqdDomesticContractModel header,
        List<ZyqdDomesticContractItemModel> items,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
            throw new InvalidOperationException("没有可导出的明细");

        var exe = ResolvedBrowser();
        if (exe.Length == 0)
            throw new InvalidOperationException("本机找不到 Edge/Chrome，无法用打印方式生成 PDF");

        var html = BuildHtml(header, items);

        var work = Path.Combine(Path.GetTempPath(), "zyqd-edge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var htmlPath = Path.Combine(work, "contract.html");
        var pdfPath = Path.Combine(work, "contract.pdf");
        await File.WriteAllTextAsync(htmlPath, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

        try
        {
            var args =
                "--headless=new --disable-gpu --no-first-run --no-default-browser-check --no-pdf-header-footer " +
                $"--user-data-dir=\"{Path.Combine(Path.GetTempPath(), "zyqd-edge-profile")}\" " +
                $"--print-to-pdf=\"{pdfPath}\" \"{new Uri(htmlPath).AbsoluteUri}\"";

            await Gate.WaitAsync(ct);
            try
            {
                if (!await RunBrowserAsync(exe, args, work, ct))
                    throw new InvalidOperationException("Edge 打印 PDF 超时");
            }
            finally
            {
                Gate.Release();
            }

            if (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length == 0)
                throw new InvalidOperationException("Edge 未生成 PDF");

            var bytes = await File.ReadAllBytesAsync(pdfPath, ct);
            if (!FileOperationService.LooksLikePdf(bytes))
                throw new InvalidOperationException("Edge 打印出的 PDF 仍不可读");
            return bytes;
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* ignore */ }
        }
    }

    private async Task<bool> RunBrowserAsync(string exe, string args, string workDir, CancellationToken ct)
    {
        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        _log.LogInformation("Edge 打印 PDF：{Exe} {Args}", exe, args);
        if (!proc.Start())
            return false;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(90));
            await proc.WaitForExitAsync(timeoutCts.Token);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            return false;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Edge 打印 PDF 异常");
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            return false;
        }
    }

    /// <summary>Edge 优先，其次 Chrome；都找不到时返回空串。</summary>
    private static string ResolvedBrowser()
    {
        var fromEnv = (Environment.GetEnvironmentVariable("ZYQD_BROWSER_PATH") ?? "").Trim().Trim('"');
        if (fromEnv.Length > 0 && File.Exists(fromEnv))
            return fromEnv;

        string[] candidates =
        [
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
        ];
        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }
        return "";
    }

    public string BuildHtml(ZyqdDomesticContractModel header, List<ZyqdDomesticContractItemModel> items)
    {
        var sb = new StringBuilder(16 * 1024);
        sb.Append("""
                  <!DOCTYPE html>
                  <html lang="zh-CN"><head><meta charset="utf-8"/>
                  <title>销售合同书</title>
                  <style>
                  /* A4 纵向单页：按 209mm 版心排版后整体 90% 输出，正文等效 9pt。
                     模板原 52% 缩放打印出来字太小，这里改为铺满 A4 并重排列宽，金额列不再被拆行。 */
                  @page { size: A4 portrait; margin: 10mm; }
                  html, body { margin:0; padding:0; }
                  body { zoom:.9; font-family:"宋体",SimSun,serif; font-size:10pt; color:#000; }
                  table { width:209mm; border-collapse:collapse; table-layout:fixed; }
                  td { border:0; padding:0 1.6mm; vertical-align:middle; word-wrap:break-word; height:23.1pt; }
                  tr { page-break-inside:avoid; }
                  .right { text-align:right; }
                  .center { text-align:center; }
                  tr.title td { height:22.5pt; font-size:18pt; font-weight:bold; text-align:center; }
                  tr.gap td { height:15.95pt; }
                  tr.grid td { border:1px solid #000; padding:0 .9mm; }
                  tr.head td { height:27.95pt; font-size:10pt; font-weight:bold; text-align:center; }
                  tr.item td { height:39.95pt; font-size:11pt; text-align:center; }
                  tr.item td.l { text-align:left; }
                  tr.item td.r { text-align:right; }
                  tr.total td { height:26.1pt; font-size:11pt; text-align:center; }
                  tr.vat td { height:23.1pt; font-size:10pt; }
                  tr.terms td { font-size:10pt; }
                  tr.terms td.body { text-align:justify; }
                  tr.tall td { height:41.25pt; }
                  </style></head><body>
                  <table>
                  <colgroup>
                    <col style="width:4%"/><col style="width:7%"/><col style="width:11%"/><col style="width:8%"/>
                    <col style="width:5%"/><col style="width:5%"/><col style="width:11.5%"/><col style="width:11.5%"/>
                    <col style="width:11.5%"/><col style="width:11.5%"/><col style="width:4%"/><col style="width:10%"/>
                  </colgroup>
                  """);

        // 第 1 行：标题
        sb.Append("<tr class=\"title\"><td colspan=\"12\">销 售 合 同 书</td></tr>\n");
        // 第 2-3 行：模板里的两行空行
        sb.Append("<tr class=\"gap\"><td colspan=\"12\"></td></tr>\n");
        sb.Append("<tr class=\"gap\"><td colspan=\"12\"></td></tr>\n");

        // 第 4 行：编号（H:L）；第 5 行：供方（A:F）+ 合同履行地（H:L）
        sb.Append("<tr><td colspan=\"7\"></td><td colspan=\"5\" class=\"right\">编号：")
          .Append(H(header.ContractNo)).Append("</td></tr>\n");
        sb.Append("<tr><td colspan=\"6\">供方：").Append(SupplierName).Append("</td><td></td>")
          .Append("<td colspan=\"5\" class=\"right\">合同履行地：")
          .Append(H(Keep(header.PerformancePlace, "浙江新昌县"))).Append("</td></tr>\n");

        // 第 6 行：需方（A:F）；第 7 行：引言（A:F）
        sb.Append("<tr><td colspan=\"6\">需方：").Append(H(header.ClientName))
          .Append("</td><td colspan=\"6\"></td></tr>\n");
        sb.Append("<tr><td colspan=\"6\">本着公平友好，互惠互利的原则，经双方友好协商，达成如下协议：</td>")
          .Append("<td colspan=\"6\"></td></tr>\n");

        // 第 9 行：一．
        sb.Append("<tr><td colspan=\"3\">一．</td><td colspan=\"9\"></td></tr>\n");

        // 第 10 行：明细表头
        sb.Append("<tr class=\"head grid\">")
          .Append("<td>序号</td><td>名称</td><td>客户型号</td><td>型号</td><td>单位</td><td>数量</td>")
          .Append("<td>含税单价<br/>（元/台）</td><td>含税合计</td><td>不含税单价</td>")
          .Append("<td>金额合计<br/>（不含税）</td><td>税率</td><td>税额</td></tr>\n");

        // 明细行
        foreach (var (line, index) in items.Select((line, i) => (line, i)))
        {
            DomesticContractCalc.Apply(line);
            sb.Append("<tr class=\"item grid\"><td>").Append(index + 1).Append("</td>")
              .Append("<td class=\"l\">").Append(H(line.MaterialName)).Append("</td>")
              .Append("<td class=\"l\">").Append(H(line.ClientModel)).Append("</td>")
              .Append("<td class=\"l\">").Append(H(line.Model)).Append("</td>")
              .Append("<td>").Append(H(line.Unit)).Append("</td>")
              .Append("<td class=\"r\">").Append(N(line.Qty)).Append("</td>")
              .Append("<td class=\"r\">").Append(N(line.PriceInclTax)).Append("</td>")
              .Append("<td class=\"r\">").Append(N(line.AmountInclTax)).Append("</td>")
              .Append("<td class=\"r\">").Append(N(line.PriceExclTax)).Append("</td>")
              .Append("<td class=\"r\">").Append(N(line.AmountExclTax)).Append("</td>")
              .Append("<td class=\"center\">").Append(P(line.TaxRate)).Append("</td>")
              .Append("<td class=\"r\">").Append(N(line.TaxAmount)).Append("</td></tr>\n");
        }

        // 合计行（B:G 合并）+ 价税合计行（A:L 合并）
        sb.Append("<tr class=\"total grid\"><td></td><td>合计</td><td colspan=\"5\"></td>")
          .Append("<td class=\"r\">").Append(N(header.TotalInclTax)).Append("</td><td></td>")
          .Append("<td class=\"r\">").Append(N(header.TotalExclTax)).Append("</td><td></td>")
          .Append("<td class=\"r\">").Append(N(header.TotalTax)).Append("</td></tr>\n");
        sb.Append("<tr class=\"vat\"><td colspan=\"12\">价税合计：人民币")
          .Append(RmbAmountWords.Format(header.TotalInclTax))
          .Append("(￥ ").Append(N(header.TotalInclTax)).Append(")</td></tr>\n");

        // 第 14 行空行
        sb.Append("<tr><td colspan=\"12\"></td></tr>\n");

        // 二 ~ 九：A 列编号，B:L 合并正文
        var delivery = H(Keep(header.DeliveryTerm, "签订合同起45天内完成生产。"));
        var payment = H(Keep(header.PaymentTerm, "30%定金，70%款到发货"));
        for (var i = 0; i < TermTexts.Length; i++)
        {
            var text = string.Format(CultureInfo.InvariantCulture, TermTexts[i], delivery, payment);
            sb.Append("<tr class=\"terms\"><td>").Append(TermLabels[i]).Append("</td>")
              .Append("<td class=\"body\" colspan=\"11\">")
              .Append(text).Append("</td></tr>\n");
        }

        // 空行 + 供方银行账户（B:D）
        sb.Append("<tr class=\"gap\"><td colspan=\"12\"></td></tr>\n");
        sb.Append("<tr><td colspan=\"12\">供方银行账户资料：</td></tr>\n");
        sb.Append("<tr><td colspan=\"12\">公司名称：").Append(SupplierName).Append("</td></tr>\n");
        sb.Append("<tr><td colspan=\"12\">开 户 行：交通银行绍兴分行新昌支行</td></tr>\n");
        sb.Append("<tr><td colspan=\"12\">账&nbsp;&nbsp;&nbsp;&nbsp;号：295 046 100 018 010 079 541</td></tr>\n");

        // 空行 + 签章：左 B:D，右 G:L
        sb.Append("<tr class=\"gap\"><td colspan=\"12\"></td></tr>\n");
        var date = ToChineseDate(CotractPiTypes.FormatDate(header.SignDate));
        sb.Append("<tr><td></td><td colspan=\"3\">需方：").Append(H(header.ClientName)).Append("</td>")
          .Append("<td colspan=\"2\"></td><td colspan=\"6\">供方：").Append(SupplierName).Append("</td></tr>\n");
        sb.Append("<tr><td></td><td colspan=\"3\">代表：").Append(H(header.ClientContact)).Append("</td>")
          .Append("<td colspan=\"2\"></td><td colspan=\"6\">代表：").Append(H(header.SignPerson)).Append("</td></tr>\n");
        sb.Append("<tr><td></td><td colspan=\"3\">地址：").Append(H(header.ClientAddress)).Append("</td>")
          .Append("<td colspan=\"2\"></td><td colspan=\"6\">地址：").Append(SupplierAddress).Append("</td></tr>\n");
        sb.Append("<tr><td></td><td colspan=\"3\">电话：").Append(H(header.ClientTel)).Append("</td>")
          .Append("<td colspan=\"2\"></td><td colspan=\"6\">电话：").Append(SupplierTel).Append("</td></tr>\n");
        sb.Append("<tr><td></td><td colspan=\"3\">").Append(H(date)).Append("</td>")
          .Append("<td colspan=\"2\"></td><td colspan=\"6\">").Append(H(date)).Append("</td></tr>\n");

        sb.Append("</table></body></html>");
        return sb.ToString();
    }

    private static string Keep(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string N(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string P(double rate) => (rate * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static string H(string? value) => System.Net.WebUtility.HtmlEncode((value ?? "").Trim());

    private static string ToChineseDate(string isoDate)
    {
        if (DateTime.TryParse(isoDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return $"{d:yyyy年M月d日}";
        return isoDate;
    }
}
