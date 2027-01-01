using System.Data;
using System.Data.Common;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 项目流转的邮件提醒：提交给下一个人时发一封带链接的邮件，点开直达对应单据。
///
/// 触发点只有两个（都在 FlowService 的提交方法里）：
/// 1. 业务员提交立项单 → 提醒被指派的研发工程师填写规格书；
/// 2. 研发工程师提交规格书 → 提醒研发经理审批（部门经理组时整组都发）。
///
/// 约定：
/// - 收件人邮箱取账号中心 <c>CommonApi.dbo.CentralUsers.UserInformation[ZYQDManager].email</c>，
///   与人员名片同源；没填邮箱的人会被跳过并记日志，绝不阻塞提交；
/// - 邮件里的链接是绝对地址，优先配置 <see cref="AppPublicUrl.ConfigKey"/>，没配就用当前访问地址；
/// - SMTP 发送放到后台线程，慢或者失败都只记日志，不影响提单结果。
/// </summary>
public class ProjectTodoNotifyService
{
    /// <summary>按工号批量取邮箱；账号中心里没开 ZYQDManager 的人查不到。</summary>
    private const string EmailSql = """
        SELECT u.EmpNo,
               ISNULL(u.DisplayName, '') AS DisplayName,
               NULLIF(LTRIM(RTRIM(JSON_VALUE(info.value, '$.email'))), N'') AS Email
        FROM CommonApi.dbo.CentralUsers AS u
        OUTER APPLY (
            SELECT TOP (1) j.[value]
            FROM OPENJSON(u.UserInformation) AS j
            WHERE j.[key] COLLATE Chinese_PRC_CI_AS = 'ZYQDManager'
        ) AS info
        WHERE u.EmpNo IN (SELECT [value] FROM STRING_SPLIT(@empNos, N','));
        """;

    private readonly SqlServerDbContext _db;
    private readonly IConfiguration _config;
    private readonly NavigationManager _nav;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProjectMailSwitch _mailSwitch;
    private readonly ILogger<ProjectTodoNotifyService> _logger;

    public ProjectTodoNotifyService(
        SqlServerDbContext db,
        IConfiguration config,
        NavigationManager nav,
        IServiceScopeFactory scopeFactory,
        ProjectMailSwitch mailSwitch,
        ILogger<ProjectTodoNotifyService> logger)
    {
        _db = db;
        _config = config;
        _nav = nav;
        _scopeFactory = scopeFactory;
        _mailSwitch = mailSwitch;
        _logger = logger;
    }

    /// <summary>当前是否允许发送项目提醒邮件（全局总开关）。</summary>
    public bool IsEnabled => _mailSwitch.Enabled;

    /// <summary>切换全局总开关：true 开启，false 关闭（测试期）。</summary>
    public void SetSwitch(bool enabled) => _mailSwitch.Set(enabled);

    /// <summary>
    /// 给下一步处理人发提醒邮件。调用方只管把「谁、什么事、哪张单」传进来，
    /// 收件人缺邮箱、SMTP 失败都在这里消化掉。
    /// </summary>
    /// <param name="empNos">收件人工号，重名/重复会自动去重。</param>
    /// <param name="title">邮件主题里的事由，如「规格书待填写：XX 客户」。</param>
    /// <param name="intro">正文第一段说明。</param>
    /// <param name="rows">正文里的信息表（标签 / 值）。</param>
    /// <param name="relativeUrl">单据页相对地址，如 /project/motor/gg/{docGuid}。</param>
    /// <returns>已排进发送队列的人数；以及因没维护邮箱被跳过的人（姓名，查不到姓名用工号）。</returns>
    public async Task<(int Queued, IReadOnlyList<string> Missing)> NotifyAsync(
        IEnumerable<string?> empNos,
        string title,
        string intro,
        IEnumerable<(string Label, string? Value)>? rows,
        string relativeUrl,
        CancellationToken ct = default)
    {
        try
        {
            // 全局总开关关闭（测试期）时一律不发邮件，调用方拿到 queued=0
            if (!_mailSwitch.Enabled)
            {
                _logger.LogInformation("项目邮件提醒已关闭，跳过发送：{Title}", title);
                return (0, []);
            }

            var wanted = Normalize(empNos);
            if (wanted.Count == 0) return (0, []);

            var people = await ResolveAsync(wanted, ct);
            var to = people
                .Where(x => IsEmail(x.Email))
                .Select(x => x.Email!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var missing = MissingLabels(wanted, people);

            if (missing.Count > 0)
                _logger.LogWarning(
                    "项目提醒邮件跳过无邮箱人员：{Names}（事由：{Title}）",
                    string.Join("、", missing), title);

            if (to.Count == 0) return (0, missing);

            var url = ResolveUrl(relativeUrl);
            if (string.IsNullOrWhiteSpace(url))
                _logger.LogWarning("项目提醒邮件没有可用链接，单据地址：{Path}", relativeUrl);

            var subject = MailTemplate.Subject(title);
            var body = MailTemplate.Wrap(
                intro,
                rows,
                buttonText: string.IsNullOrWhiteSpace(url) ? null : "打开单据",
                buttonUrl: url);

            // 后台发信：SMTP 超时（30 秒）不能拖住页面提交
            _ = Task.Run(async () =>
            {
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var email = scope.ServiceProvider.GetRequiredService<IEmailService>();
                    var result = await email.SendAsync(new SendEmailDto
                    {
                        To = to,
                        Subject = subject,
                        Body = body,
                        IsHtml = true
                    }, CancellationToken.None);

                    if (result.Code != 1)
                        _logger.LogWarning("项目提醒邮件发送失败：{Message}（{Title}）", result.Message, title);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "项目提醒邮件发送异常：{Title}", title);
                }
            });

            return (to.Count, missing);
        }
        catch (Exception ex)
        {
            // 提醒只是附带动作，任何异常都不能影响提交结果
            _logger.LogError(ex, "项目提醒邮件准备失败：{Title}", title);
            return (0, []);
        }
    }

    /// <summary>绝对地址：配置了 App:PublicBaseUrl 就用它，否则用当前登录人访问的地址。</summary>
    private string? ResolveUrl(string relativePath)
    {
        if (!string.IsNullOrWhiteSpace(_config[AppPublicUrl.ConfigKey]))
            return AppPublicUrl.Absolute(_config, _nav, relativePath);

        try
        {
            return _nav.ToAbsoluteUri(relativePath).AbsoluteUri;
        }
        catch (InvalidOperationException)
        {
            // 没有 Blazor 电路（例如后台任务里调用）时拿不到访问地址
            return null;
        }
    }

    private async Task<List<(string EmpNo, string Name, string? Email)>> ResolveAsync(
        List<string> empNos, CancellationToken ct)
    {
        var conn = _db.Database.GetDbConnection();
        var openedHere = false;
        try
        {
            if (conn.State != ConnectionState.Open)
            {
                await _db.Database.OpenConnectionAsync(ct);
                openedHere = true;
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = EmailSql;
            cmd.CommandTimeout = 15;

            var p = cmd.CreateParameter();
            p.ParameterName = "@empNos";
            p.DbType = DbType.String;
            p.Value = string.Join(",", empNos.Where(x => !x.Contains(',')));
            cmd.Parameters.Add(p);

            var list = new List<(string, string, string?)>(empNos.Count);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var empNo = reader.IsDBNull(0) ? "" : (reader.GetValue(0)?.ToString() ?? "").Trim();
                var name = reader.IsDBNull(1) ? "" : (reader.GetValue(1)?.ToString() ?? "").Trim();
                var email = reader.IsDBNull(2) ? null : (reader.GetValue(2)?.ToString() ?? "").Trim();
                if (empNo.Length > 0)
                    list.Add((empNo, name, string.IsNullOrWhiteSpace(email) ? null : email));
            }

            return list;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "按工号查提醒邮箱失败，count={Count}", empNos.Count);
            return [];
        }
        finally
        {
            if (openedHere) await _db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>把客户、型号等拼成一行事由，空值自动跳过；全空时给个兜底词。</summary>
    public static string Title(params string?[] parts)
    {
        var text = string.Join(" / ", parts
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0));
        return text.Length == 0 ? "项目" : text;
    }

    /// <summary>
    /// 提交前预检：这批人里谁没在账号中心申请 / 维护邮箱。
    /// 返回姓名（查不到姓名回退工号），空集合表示都有邮箱。
    /// </summary>
    public async Task<IReadOnlyList<string>> GetWithoutEmailAsync(
        IEnumerable<string?> empNos, CancellationToken ct = default)
    {
        try
        {
            // 邮件提醒已关闭时不提示缺邮箱，避免提交时弹无意义的确认框
            if (!_mailSwitch.Enabled) return [];

            var wanted = Normalize(empNos);
            if (wanted.Count == 0) return [];

            return MissingLabels(wanted, await ResolveAsync(wanted, ct));
        }
        catch (Exception ex)
        {
            // 预检失败不拦提交，只是少一次提醒
            _logger.LogError(ex, "项目提醒邮件预检失败");
            return [];
        }
    }

    private static List<string> Normalize(IEnumerable<string?> empNos)
        => empNos
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>没邮箱的人 → 显示名（查不到就用工号）。</summary>
    private static List<string> MissingLabels(
        List<string> wanted, List<(string EmpNo, string Name, string? Email)> people)
        => wanted
            .Where(x => !people.Any(p =>
                string.Equals(p.EmpNo, x, StringComparison.OrdinalIgnoreCase) && IsEmail(p.Email)))
            .Select(x =>
            {
                var name = people
                    .Where(p => string.Equals(p.EmpNo, x, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Name)
                    .FirstOrDefault();
                return string.IsNullOrWhiteSpace(name) ? x : name.Trim();
            })
            .ToList();

    /// <summary>把「发了几封」拼成一句附注，跟在提交提示后面；没人可发就不加。</summary>
    public static string Note(int queued)
        => queued > 0 ? "（已发邮件提醒）" : "";

    private static bool IsEmail(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Contains('@') && value.Contains('.');
}
