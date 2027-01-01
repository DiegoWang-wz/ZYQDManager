using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

/// <summary>
/// 人员名片：按工号查出来的姓名 / 部门 / 岗位，界面上用来做「鼠标悬停看详情」。
/// </summary>
public sealed class UserDirectoryCard
{
    public string EmpNo { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>账号中心里维护的部门原文，可能为空。</summary>
    public string Department { get; init; } = "";

    /// <summary>本系统角色码（operator / inspector / rd_manager / rd_engineer / admin）。</summary>
    public string Role { get; init; } = "";

    public bool IsActive { get; init; } = true;

    /// <summary>岗位：账号中心没有单独的「岗位」字段，取本系统角色中文名。</summary>
    public string Position => AppRoles.Display(Role, EmpNo);
}

/// <summary>
/// 通用人员查询：给一批工号，返回姓名 / 部门 / 岗位。
///
/// 数据源与研发名录一致 —— 跨库读 JcCommonApi 的账号库（CommonApi.dbo.CentralUsers），
/// 不走 HTTP：JcCommonApi 的用户列表接口要 CentralUsersAdmin 权限，业务员账号拿不到，
/// 而且列表不含角色，逐个查详情就是 N+1。
///
/// 列表页一次只查当前页出现的工号（一般十几个），结果按工号缓存 10 分钟，
/// 翻页、来回切换基本不再打库。
/// </summary>
public class UserDirectoryService
{
    /// <summary>一次批量查完，避免按行查库。</summary>
    private const string Sql = """
        SELECT u.EmpNo,
               ISNULL(u.DisplayName, '') AS DisplayName,
               ISNULL(JSON_VALUE(info.value, '$.department'), '') AS Department,
               ISNULL(JSON_VALUE(perm.value, '$.Role'), '') AS Role,
               CASE WHEN ISNULL(u.IsActive, 1) = 0 THEN 0 ELSE 1 END AS IsActive
        FROM CommonApi.dbo.CentralUsers AS u
        OUTER APPLY (
            SELECT TOP (1) j.[value]
            FROM OPENJSON(u.SystemPermissions) AS j
            WHERE j.[key] COLLATE Chinese_PRC_CI_AS = 'ZYQDManager'
        ) AS perm
        OUTER APPLY (
            SELECT TOP (1) j.[value]
            FROM OPENJSON(u.UserInformation) AS j
            WHERE j.[key] COLLATE Chinese_PRC_CI_AS = 'ZYQDManager'
        ) AS info
        WHERE u.EmpNo IN (SELECT [value] FROM STRING_SPLIT(@empNos, N','));
        """;

    private static readonly ConcurrentDictionary<string, (UserDirectoryCard Card, DateTime ExpireAt)> Cache
        = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    /// <summary>缓存上限：账号数量再多也不会把内存吃穿。</summary>
    private const int CacheLimit = 5000;

    private readonly SqlServerDbContext _db;
    private readonly ILogger<UserDirectoryService> _logger;

    public UserDirectoryService(SqlServerDbContext db, ILogger<UserDirectoryService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>单个工号查名片，查不到返回 null（不会抛异常）。</summary>
    public async Task<UserDirectoryCard?> GetAsync(string? empNo, CancellationToken ct = default)
    {
        var key = Normalize(empNo);
        if (key.Length == 0) return null;

        var map = await GetManyAsync([key], ct);
        return map.TryGetValue(key, out var card) ? card : null;
    }

    /// <summary>
    /// 批量查名片：先吃缓存，剩下的合成一条 SQL 查回来。
    /// 返回的字典以工号为键（忽略大小写），查不到的工号不会出现在结果里。
    /// </summary>
    public async Task<Dictionary<string, UserDirectoryCard>> GetManyAsync(
        IEnumerable<string?> empNos, CancellationToken ct = default)
    {
        var result = new Dictionary<string, UserDirectoryCard>(StringComparer.OrdinalIgnoreCase);

        var wanted = new List<string>();
        foreach (var raw in empNos)
        {
            var empNo = Normalize(raw);
            if (empNo.Length == 0) continue;
            if (wanted.Contains(empNo, StringComparer.OrdinalIgnoreCase)) continue;
            wanted.Add(empNo);
        }

        if (wanted.Count == 0) return result;

        var now = DateTime.Now;
        var missing = new List<string>();

        foreach (var empNo in wanted)
        {
            if (Cache.TryGetValue(empNo, out var hit) && hit.ExpireAt > now)
            {
                result[empNo] = hit.Card;
                continue;
            }

            missing.Add(empNo);
        }

        if (missing.Count == 0) return result;

        foreach (var card in await QueryAsync(missing, ct))
        {
            if (Cache.Count >= CacheLimit) Cache.Clear();
            Cache[card.EmpNo] = (card, now.Add(CacheTtl));
            result[card.EmpNo] = card;
        }

        return result;
    }

    private async Task<List<UserDirectoryCard>> QueryAsync(List<string> empNos, CancellationToken ct)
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
            cmd.CommandText = Sql;
            cmd.CommandTimeout = 15;

            var p = cmd.CreateParameter();
            p.ParameterName = "@empNos";
            p.DbType = DbType.String;
            p.Value = string.Join(",", empNos.Where(x => !x.Contains(',')));
            cmd.Parameters.Add(p);

            var list = new List<UserDirectoryCard>(empNos.Count);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new UserDirectoryCard
                {
                    EmpNo = ReadString(reader, 0),
                    Name = ReadString(reader, 1),
                    Department = ReadString(reader, 2),
                    Role = ReadString(reader, 3),
                    IsActive = reader.IsDBNull(4) || Convert.ToInt32(reader.GetValue(4)) != 0
                });
            }

            return list;
        }
        catch (Exception ex)
        {
            // 查不到人只是缺一个悬停提示，不应该把列表拖垮
            _logger.LogError(ex, "按工号查人员名片失败，count={Count}", empNos.Count);
            return [];
        }
        finally
        {
            if (openedHere) await _db.Database.CloseConnectionAsync();
        }
    }

    private static string Normalize(string? empNo) => (empNo ?? "").Trim();

    private static string ReadString(DbDataReader reader, int index)
        => reader.IsDBNull(index) ? "" : (reader.GetValue(index)?.ToString() ?? "").Trim();

    /// <summary>
    /// 单条回写本地员工快照表 T_ZYQD_Employee（姓名 / 部门 / 岗位）。
    /// 角色真源是 CommonApi.dbo.CentralUsers.SystemPermissions[ZYQDManager].Role，
    /// 这张表只是同服务器上的映射快照，注册、改角色时必须一起写，否则业务列表 join 出来还是旧岗位。
    /// 传空值时保留原值，不清空已有档案。
    /// </summary>
    public async Task UpsertEmployeeAsync(
        string? empNo, string? name, string? department, string? role,
        bool isActive = true, CancellationToken ct = default)
    {
        var key = Normalize(empNo);
        if (key.Length == 0) return;

        try
        {
            var orgs = await _db.OrgDepartments.AsNoTracking()
                .Where(x => x.DeleteFlag != "X")
                .Select(x => new OrgDepartmentModel { Id = x.Id, Name = x.Name, IsEnabled = x.IsEnabled })
                .ToListAsync(ct);
            var orgId = OrgDepartmentService.ResolveOrgId(department, orgs);

            await _db.Database.ExecuteSqlRawAsync(
                UpsertEmployeeSql,
                new object[]
                {
                    new SqlParameter("@empNo", key),
                    new SqlParameter("@name", Nullable(name)),
                    new SqlParameter("@department", Nullable(department)),
                    new SqlParameter("@role", Nullable(role)),
                    new SqlParameter("@isActive", isActive),
                    new SqlParameter("@orgId", (object?)orgId ?? DBNull.Value)
                },
                ct);

            Cache.TryRemove(key, out _);
        }
        catch (Exception ex)
        {
            // 快照写失败不影响主流程（账号中心已经写入成功）
            _logger.LogError(ex, "回写 T_ZYQD_Employee 失败，empNo={EmpNo}", key);
        }
    }

    /// <summary>
    /// 全量对齐：把 CommonApi.dbo.CentralUsers 里已开通 ZYQDManager 的账号，
    /// 按角色 / 姓名 / 部门刷新到 T_ZYQD_Employee。启动时跑一次，补掉漏同步的人。
    /// 之后按部门文本回填 OrgId（映射到 T_ZYQD_Org.Id），用于人员管理按组织树筛选。
    /// </summary>
    public async Task<int> SyncEmployeesFromCentralAsync(CancellationToken ct = default)
    {
        try
        {
            var affected = await _db.Database.ExecuteSqlRawAsync(SyncEmployeesSql, ct);
            await SyncEmployeeOrgIdsAsync(ct);
            Cache.Clear();
            _logger.LogInformation("T_ZYQD_Employee 快照同步完成，影响行数={Rows}", affected);
            return affected;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "T_ZYQD_Employee 全量同步失败");
            return 0;
        }
    }

    /// <summary>把 T_ZYQD_Employee.Department 按名称归一化映射到 T_ZYQD_Org.Id，回填 OrgId。</summary>
    private async Task SyncEmployeeOrgIdsAsync(CancellationToken ct)
    {
        var orgs = await _db.OrgDepartments.AsNoTracking()
            .Where(x => x.DeleteFlag != "X")
            .Select(x => new OrgDepartmentModel { Id = x.Id, Name = x.Name, IsEnabled = x.IsEnabled })
            .ToListAsync(ct);

        var rows = await _db.Employees.AsNoTracking()
            .Select(x => new { x.EmpNo, x.Department, x.OrgId })
            .ToListAsync(ct);

        foreach (var r in rows)
        {
            var orgId = OrgDepartmentService.ResolveOrgId(r.Department, orgs);
            if (orgId == r.OrgId) continue;
            await _db.Database.ExecuteSqlRawAsync(
                "UPDATE dbo.T_ZYQD_Employee SET OrgId = @orgId WHERE EmpNo = @empNo;",
                new object[]
                {
                    new SqlParameter("@orgId", (object?)orgId ?? DBNull.Value),
                    new SqlParameter("@empNo", r.EmpNo)
                },
                ct);
        }
    }

    private static object Nullable(string? value)
        => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private const string UpsertEmployeeSql = """
        MERGE dbo.T_ZYQD_Employee AS t
        USING (SELECT @empNo AS EmpNo) AS s
            ON t.EmpNo = s.EmpNo
            WHEN MATCHED THEN UPDATE SET
            EmpName = COALESCE(@name, t.EmpName),
            Department = COALESCE(@department, t.Department),
            Position = COALESCE(@role, t.Position),
            OrgId = CASE WHEN @department IS NULL THEN t.OrgId ELSE @orgId END,
            IsActive = @isActive,
            LastSyncTime = SYSDATETIME()
        WHEN NOT MATCHED THEN INSERT (EmpNo, EmpName, Department, Position, OrgId, IsActive, LastSyncTime)
            VALUES (@empNo, @name, @department, @role, @orgId, @isActive, SYSDATETIME());
        """;

    private const string SyncEmployeesSql = """
        MERGE dbo.T_ZYQD_Employee AS t
        USING (
            SELECT u.EmpNo,
                   NULLIF(LTRIM(RTRIM(u.DisplayName)), N'') AS EmpName,
                   NULLIF(JSON_VALUE(info.value, '$.department'), N'') AS Department,
                   NULLIF(JSON_VALUE(perm.value, '$.Role'), N'') AS Position,
                   CASE WHEN ISNULL(u.IsActive, 1) = 0 THEN 0
                        WHEN LOWER(ISNULL(JSON_VALUE(perm.value, '$.Enabled'), 'true')) = 'false' THEN 0
                        ELSE 1 END AS IsActive
            FROM CommonApi.dbo.CentralUsers AS u
            OUTER APPLY (
                SELECT TOP (1) j.[value]
                FROM OPENJSON(u.SystemPermissions) AS j
                WHERE j.[key] COLLATE Chinese_PRC_CI_AS = 'ZYQDManager'
            ) AS perm
            OUTER APPLY (
                SELECT TOP (1) j.[value]
                FROM OPENJSON(u.UserInformation) AS j
                WHERE j.[key] COLLATE Chinese_PRC_CI_AS = 'ZYQDManager'
            ) AS info
            WHERE EXISTS (
                SELECT 1
                FROM OPENJSON(u.SystemPermissions) AS j
                WHERE j.[key] COLLATE Chinese_PRC_CI_AS = 'ZYQDManager'
            )
        ) AS s
            ON t.EmpNo = s.EmpNo
        WHEN MATCHED AND (
                ISNULL(t.EmpName, N'') <> ISNULL(s.EmpName, N'')
                OR ISNULL(t.Department, N'') <> ISNULL(s.Department, N'')
                OR ISNULL(t.Position, N'') <> ISNULL(s.Position, N'')
                OR t.IsActive <> s.IsActive)
            THEN UPDATE SET
                EmpName = COALESCE(s.EmpName, t.EmpName),
                Department = COALESCE(s.Department, t.Department),
                Position = COALESCE(s.Position, t.Position),
                IsActive = s.IsActive,
                LastSyncTime = SYSDATETIME()
        WHEN NOT MATCHED BY TARGET THEN INSERT (EmpNo, EmpName, Department, Position, IsActive, LastSyncTime)
            VALUES (s.EmpNo, s.EmpName, s.Department, s.Position, s.IsActive, SYSDATETIME());
        """;
}
