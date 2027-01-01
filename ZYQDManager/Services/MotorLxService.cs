using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Utilities;

namespace ZYQDManager.Services;

public class MotorLxService
{
    /// <summary>首个版本号。新建项目时项目表与立项单都写这个值。</summary>
    public const string FirstVersionNo = "V1";

    private readonly SqlServerDbContext _db;
    private readonly MotorPermissionService _perm;
    private readonly OrgDepartmentService _orgs;

    public MotorLxService(SqlServerDbContext db, MotorPermissionService perm, OrgDepartmentService orgs)
    {
        _db = db;
        _perm = perm;
        _orgs = orgs;
    }

    public Task<MotorLxModel?> GetByDocGuidAsync(string docGuid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(docGuid))
            return Task.FromResult<MotorLxModel?>(null);

        return _db.MotorLx.AsNoTracking()
            .FirstOrDefaultAsync(x => x.DocGuid == docGuid && x.DeleteFlag != "X", ct);
    }

    /// <summary>项目表上的当前版本号；项目不存在时返回 null。</summary>
    public Task<string?> GetCurrentVersionNoAsync(string projectGuid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectGuid))
            return Task.FromResult<string?>(null);

        return _db.Projects.AsNoTracking()
            .Where(x => x.ProjectGuid == projectGuid && x.DeleteFlag != "X")
            .Select(x => x.CurrentVersionNo)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>项目编号（项目主表 ProjectNo）；项目不存在时返回 null。</summary>
    public Task<string?> GetProjectNoAsync(string projectGuid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectGuid))
            return Task.FromResult<string?>(null);

        return _db.Projects.AsNoTracking()
            .Where(x => x.ProjectGuid == projectGuid && x.DeleteFlag != "X")
            .Select(x => x.ProjectNo)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// 保存项目编号。只有销售经理可以写；空串按「未填写」存 NULL，
    /// 值没变时不刷新项目审计字段。
    /// </summary>
    public async Task<(bool Ok, string Message)> SaveProjectNoAsync(
        string projectGuid,
        string? projectNo,
        string? empNo,
        string? role,
        CancellationToken ct = default)
    {
        if (!AppRoles.IsSalesManager(role))
            return (false, "只有销售经理可以填写项目编号");

        if (string.IsNullOrWhiteSpace(projectGuid))
            return (false, "缺少项目标识，项目编号未保存");

        var project = await _db.Projects
            .FirstOrDefaultAsync(x => x.ProjectGuid == projectGuid && x.DeleteFlag != "X", ct);
        if (project is null)
            return (false, "未找到项目，项目编号未保存");

        var value = string.IsNullOrWhiteSpace(projectNo) ? null : projectNo.Trim();
        if (string.Equals(project.ProjectNo, value, StringComparison.Ordinal))
            return (true, "项目编号未变化");

        project.ProjectNo = value;
        project.UpdateTime = DateTime.Now;
        project.UpdatePersonCode = empNo;

        await _db.SaveChangesAsync(ct);
        return (true, "项目编号已保存");
    }

    /// <summary>指定版本立项单的 DocGuid；该版本没有立项单时返回 null。</summary>
    public Task<string?> GetLxDocGuidAsync(string projectGuid, string versionNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectGuid) || string.IsNullOrWhiteSpace(versionNo))
            return Task.FromResult<string?>(null);

        return _db.MotorLx.AsNoTracking()
            .Where(x => x.ProjectGuid == projectGuid
                        && x.VersionNo == versionNo
                        && x.DeleteFlag != "X")
            .OrderByDescending(x => x.Id)
            .Select(x => x.DocGuid)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// 项目下实际存在的版本号（按立项单推，最新在前）。
    /// 之所以不用 T_ZYQD_ProjectVersion：V1 是保存立项单时自动建的，从来不写版本记录，
    /// 只查版本表会导致「只有一个项目版本的项目」下拉框空着。
    /// </summary>
    public async Task<List<string>> GetVersionNosAsync(string projectGuid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectGuid)) return [];

        var rows = await _db.MotorLx.AsNoTracking()
            .Where(x => x.ProjectGuid == projectGuid && x.DeleteFlag != "X")
            .Select(x => new { x.VersionNo, x.Id })
            .ToListAsync(ct);

        return rows.OrderByDescending(x => x.Id)
            .Select(x => (x.VersionNo ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 单据页「版本」下拉用的一整份数据：版本号、版本行、项目当前版本号。
    /// 版本号以立项单为准，版本表只补归档等状态；两边并集，避免老数据缺行导致下拉漏项。
    /// 三张单据页共用同一份口径，下拉框长得一样、切过去的行为也一样。
    /// </summary>
    public async Task<(List<string> Nos, List<ProjectVersionModel> Versions, string? CurrentVersionNo)>
        GetVersionOptionsAsync(string? projectGuid, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectGuid)) return ([], [], null);

        var current = await GetCurrentVersionNoAsync(projectGuid!, ct);
        var nos = await GetVersionNosAsync(projectGuid!, ct);

        var versions = await _db.ProjectVersions.AsNoTracking()
            .Where(x => x.ProjectGuid == projectGuid)
            .OrderByDescending(x => x.Id)
            .ToListAsync(ct);

        foreach (var v in versions)
        {
            var no = (v.VersionNo ?? "").Trim();
            if (no.Length == 0) continue;
            if (!nos.Any(x => MotorFlow.Same(x, no))) nos.Add(no);
        }

        return (nos, versions, current);
    }

    /// <summary>
    /// 新建：首次保存才生成 ProjectGuid/DocGuid，同时生成项目主表记录（同一个事务）。
    /// 更新：按 DocGuid 更新草稿内容，并同步项目表上的身份字段。
    /// </summary>
    public async Task<(string ProjectGuid, string DocGuid, bool Created)> SaveDraftAsync(
        MotorLxModel input,
        string? empNo,
        string? empName,
        CancellationToken ct = default)
    {
        var deny = await _perm.CheckEditorAsync(MotorFlow.DocLx, input.ProjectGuid, empNo, ct);
        if (deny is not null) throw new InvalidOperationException(deny);

        var now = DateTime.Now;
        var isNew = string.IsNullOrWhiteSpace(input.DocGuid) || string.IsNullOrWhiteSpace(input.ProjectGuid);

        if (isNew)
        {
            var projectGuid = Guid.NewGuid().ToString("N");
            var row = new MotorLxModel
            {
                ProjectGuid = projectGuid,
                DocGuid = Guid.NewGuid().ToString("N"),
                VersionNo = FirstVersionNo,
                IsDraft = true,
                Status = MotorFlow.LxDraft,
                CreateTime = now,
                UpdateTime = now,
                CreatePersonCode = empNo,
                UpdatePersonCode = empNo,
                DeleteFlag = ""
            };
            CopyBusinessFields(input, row);
            _db.MotorLx.Add(row);

            // 项目主表与立项单同批写入，避免出现「有单据没有项目」的孤儿数据
            _db.Projects.Add(new ProjectModel
            {
                ProjectGuid = projectGuid,
                ProductType = ProjectTypes.Motor,
                Customer = row.Customer,
                CustomerPartCode = row.CustomerPartCode,
                MotorModelSpec = row.MotorModelSpec,
                Description = row.Description,
                DemandPerson = row.DemandPerson,
                OwnerEmpNo = empNo,
                CurrentVersionNo = FirstVersionNo,
                Status = ProjectStatus.Active,
                CreateTime = now,
                CreatePersonCode = empNo,
                UpdateTime = now,
                UpdatePersonCode = empNo,
                DeleteFlag = ""
            });

            // 版本行同批建立：节点是流程的唯一权威，没有这一行节点 1 就没地方落
            var newVersion = new ProjectVersionModel
            {
                ProjectGuid = projectGuid,
                VersionNo = FirstVersionNo,
                Status = MotorFlow.VersionInProgress,
                CurrentNode = MotorNode.LxCreate,
                PendingEmpNo = empNo,
                NodeEnterTime = now,
                NodeUpdateEmpNo = empNo,
                CreateTime = now,
                CreatePersonCode = empNo
            };
            // 「创建立项单」在提交前每次保存都刷新时间，操作人就是保存人
            newVersion.TouchNodeTime(MotorNode.LxCreate, now, empNo);
            _db.ProjectVersions.Add(newVersion);

            await _db.SaveChangesAsync(ct);
            return (row.ProjectGuid, row.DocGuid, true);
        }

        var existing = await _db.MotorLx
            .FirstOrDefaultAsync(x => x.DocGuid == input.DocGuid && x.DeleteFlag != "X", ct)
            ?? throw new InvalidOperationException("未找到立项单，可能已删除");

        CopyBusinessFields(input, existing);
        existing.UpdateTime = now;
        existing.UpdatePersonCode = empNo;
        if (string.IsNullOrWhiteSpace(existing.Status))
            existing.Status = MotorFlow.LxDraft;

        // 客户 / 型号这些项目级字段改在这里，项目表跟着一起变
        var project = await _db.Projects
            .FirstOrDefaultAsync(x => x.ProjectGuid == existing.ProjectGuid && x.DeleteFlag != "X", ct);
        if (project is null)
        {
            // 兼容项目表上线前的老单据
            _db.Projects.Add(new ProjectModel
            {
                ProjectGuid = existing.ProjectGuid,
                ProductType = ProjectTypes.Motor,
                Customer = existing.Customer,
                CustomerPartCode = existing.CustomerPartCode,
                MotorModelSpec = existing.MotorModelSpec,
                Description = existing.Description,
                DemandPerson = existing.DemandPerson,
                OwnerEmpNo = existing.CreatePersonCode ?? empNo,
                CurrentVersionNo = existing.VersionNo,
                Status = ProjectStatus.Active,
                CreateTime = existing.CreateTime ?? now,
                CreatePersonCode = existing.CreatePersonCode,
                UpdateTime = now,
                UpdatePersonCode = empNo,
                DeleteFlag = ""
            });
        }
        else
        {
            project.Customer = existing.Customer;
            project.CustomerPartCode = existing.CustomerPartCode;
            project.MotorModelSpec = existing.MotorModelSpec;
            project.Description = existing.Description;
            project.DemandPerson = existing.DemandPerson;
            project.UpdateTime = now;
            project.UpdatePersonCode = empNo;
        }

        var lxVersionNo = string.IsNullOrWhiteSpace(existing.VersionNo) ? FirstVersionNo : existing.VersionNo!;
        await EnsureVersionRowAsync(
            existing.ProjectGuid, lxVersionNo,
            project?.OwnerEmpNo ?? existing.CreatePersonCode ?? empNo,
            empNo, empName, now, ct);
        // 每次保存刷新「创建立项单」时间
        var lxVersion = await _db.ProjectVersions
            .FirstOrDefaultAsync(x => x.ProjectGuid == existing.ProjectGuid && x.VersionNo == lxVersionNo, ct);
        lxVersion?.TouchNodeTime(MotorNode.LxCreate, now, empNo);

        await _db.SaveChangesAsync(ct);
        return (existing.ProjectGuid, existing.DocGuid, false);
    }

    /// <summary>
    /// 修改立项单：把页面上的编辑结果写进「新建版本」克隆出来的那张立项单，
    /// 同时把修改说明（ChangeReason）与逐字段修改点（ChangeDiff）记到版本表上。
    ///
    /// 只改业务字段，不碰状态 / 提交时间 / 工程师指派 —— 那些由流程服务决定；
    /// 新版本此刻是草稿，业务员确认后照常点提交。
    /// </summary>
    public async Task<(bool Ok, string Message, string? DocGuid)> SaveRevisionAsync(
        string projectGuid,
        string versionNo,
        MotorLxModel edited,
        string changeReason,
        string changeDiffJson,
        string? empNo,
        string? empName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectGuid) || string.IsNullOrWhiteSpace(versionNo))
            return (false, "缺少项目或版本号", null);

        var deny = await _perm.CheckEditorAsync(MotorFlow.DocLx, projectGuid, empNo, ct);
        if (deny is not null) return (false, deny, null);

        var now = DateTime.Now;

        var row = await _db.MotorLx
            .FirstOrDefaultAsync(x => x.ProjectGuid == projectGuid
                                      && x.VersionNo == versionNo
                                      && x.DeleteFlag != "X", ct);
        if (row is null) return (false, $"未找到版本 {versionNo} 的立项单", null);

        CopyBusinessFields(edited, row);
        row.UpdateTime = now;
        row.UpdatePersonCode = empNo;

        // 客户 / 型号这些项目级字段跟着最新版走，列表上看到的才是改后的值
        var project = await _db.Projects
            .FirstOrDefaultAsync(x => x.ProjectGuid == projectGuid && x.DeleteFlag != "X", ct);
        if (project is not null)
        {
            project.Customer = row.Customer;
            project.CustomerPartCode = row.CustomerPartCode;
            project.MotorModelSpec = row.MotorModelSpec;
            project.Description = row.Description;
            project.DemandPerson = row.DemandPerson;
            project.UpdateTime = now;
            project.UpdatePersonCode = empNo;
        }

        var version = await _db.ProjectVersions
            .FirstOrDefaultAsync(x => x.ProjectGuid == projectGuid && x.VersionNo == versionNo, ct);
        if (version is not null)
        {
            version.ChangeReason = changeReason;
            version.ChangeDiff = changeDiffJson;
            version.NodeUpdateEmpNo = empNo;
            // 修改立项单（新版本）每次保存同样刷新「创建立项单」时间
            version.TouchNodeTime(MotorNode.LxCreate, now, empNo);
        }

        await _db.SaveChangesAsync(ct);
        return (true, "立项单修改已保存", row.DocGuid);
    }

    /// <summary>
    /// 读取复制源立项单的业务参数，生成一份尚未入库的新立项单（V1 草稿）模板。
    /// 仅在内存里复制业务字段，不写库；用户点保存时才由 SaveDraftAsync 真正创建项目/立项单/版本行。
    /// </summary>
    public async Task<(bool Ok, string Message, MotorLxModel? Template)> LoadCopyTemplateAsync(
        string? sourceDocGuid, string? empNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceDocGuid))
            return (false, "缺少源立项单", null);
        if (string.IsNullOrWhiteSpace(empNo))
            return (false, "无法获取当前登录工号，请重新登录后再复制", null);

        var src = await _db.MotorLx.AsNoTracking()
            .FirstOrDefaultAsync(x => x.DocGuid == sourceDocGuid.Trim() && x.DeleteFlag != "X", ct);
        if (src is null) return (false, "源立项单不存在或已删除", null);

        var template = new MotorLxModel
        {
            VersionNo = FirstVersionNo,
            IsDraft = true,
            Status = MotorFlow.LxDraft
        };
        CopyBusinessFields(src, template);
        return (true, "已载入复制内容，保存后才会生成新项目", template);
    }

    /// <summary>
    /// 确保版本行存在（老数据 / 只建了立项单没建版本行的情况）。
    /// 节点落到「立项单编制中」，待办人是项目负责人。
    /// </summary>
    private async Task EnsureVersionRowAsync(
        string projectGuid, string versionNo, string? ownerEmpNo,
        string? empNo, string? empName, DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(projectGuid) || string.IsNullOrWhiteSpace(versionNo)) return;

        var exists = await _db.ProjectVersions
            .AnyAsync(x => x.ProjectGuid == projectGuid && x.VersionNo == versionNo, ct);
        if (exists) return;

        _db.ProjectVersions.Add(new ProjectVersionModel
        {
            ProjectGuid = projectGuid,
            VersionNo = versionNo,
            Status = MotorFlow.VersionInProgress,
            CurrentNode = MotorNode.LxCreate,
            PendingEmpNo = string.IsNullOrWhiteSpace(ownerEmpNo) ? null : ownerEmpNo.Trim(),
            NodeEnterTime = now,
            NodeUpdateEmpNo = empNo,
            CreateTime = now,
            CreatePersonCode = empNo
        });
    }

    /// <summary>
    /// 项目列表分页查询：按「项目」而不是按「立项单」分页。
    ///
    /// 一行 = 一个项目 + 它的当前版本，所以同一项目有 V1/V2 时也只出一行。
    /// 过滤与排序走项目表（客户/型号/负责人等都在这里），
    /// 当前版本单据的 DocGuid / 状态再用一次批量查询补齐，避免 N+1。
    /// </summary>
    public async Task<(List<MotorLxListDto> Rows, int Total)> QueryPageAsync(
        MotorLxQueryDto query,
        int skip,
        int take,
        string? sortLabel,
        bool sortDescending,
        CancellationToken ct = default,
        string? productType = null,
        string? myEmpNo = null,
        string? myRole = null,
        bool viewAllProjects = false)
    {
        var type = string.IsNullOrWhiteSpace(productType) ? ProjectTypes.Motor : productType;

        var q = _db.Projects.AsNoTracking()
            .Where(x => x.DeleteFlag != "X"
                        && x.Status != ProjectStatus.Void
                        && x.ProductType == type);
        q = await ApplyVisibility(q, myEmpNo, myRole, viewAllProjects);

        q = ApplyProjectFilters(q, query.Filters, query.FilterColumn, query.Keyword);

        var total = await q.CountAsync(ct);

        var page = await ApplyProjectSort(q, sortLabel, sortDescending)
            .Skip(Math.Max(0, skip))
            .Take(take <= 0 ? 20 : take)
            .ToListAsync(ct);

        var rows = await BuildListRowsAsync(page, ct);
        await FillStageAsync(rows, myEmpNo, myRole, ct);

        return (rows, total);
    }

    /// <summary>
    /// 统计「我的待办」项目数（跨分页）。
    ///
    /// 这里以前是「先把项目表读回来，再把这些项目的**所有版本行**读回来，在内存里分组挑当前版本」，
    /// 版本多了以后一次要拉几千行，列表页要等好几秒才出徽标。
    /// 现在改成一条 SQL：每个项目用相关子查询只带出「当前版本」的四个字段，
    /// 判断仍然走 <see cref="MotorNode.IsMine"/>，口径不变但只拉 N 行。
    /// </summary>
    public async Task<int> CountMyTodoAsync(
        string? myEmpNo,
        string? myRole,
        string? productType = null,
        CancellationToken ct = default,
        bool viewAllProjects = false)
    {
        var me = (myEmpNo ?? "").Trim();
        if (me.Length == 0) return 0;

        var type = string.IsNullOrWhiteSpace(productType) ? ProjectTypes.Motor : productType;

        // 当前版本优先取项目表上的 CurrentVersionNo，取不到就按版本号倒序取最新，
        // 等价于原来的 SameVersion(...) ?? OrderByDescending(VersionNo).First()。
        var todoQ = await ApplyVisibility(
            _db.Projects.AsNoTracking()
                .Where(x => x.DeleteFlag != "X"
                            && x.Status != ProjectStatus.Void
                            && x.ProductType == type),
            myEmpNo, myRole, viewAllProjects);
        var rows = await todoQ
            .Select(x => new
            {
                x.OwnerEmpNo,
                // 研发工程师不再冗余在项目表：取当前版本立项单上登记的那位
                EngineerCode = _db.MotorLx
                    .Where(l => l.ProjectGuid == x.ProjectGuid && l.DeleteFlag != "X")
                    .OrderBy(l => l.VersionNo == x.CurrentVersionNo ? 0 : 1)
                    .ThenByDescending(l => l.VersionNo)
                    .Select(l => l.EngineerCode)
                    .FirstOrDefault(),
                Ver = _db.ProjectVersions
                    .Where(v => v.ProjectGuid == x.ProjectGuid)
                    .OrderBy(v => v.VersionNo == x.CurrentVersionNo ? 0 : 1)
                    .ThenByDescending(v => v.VersionNo)
                    .Select(v => new { v.Status, v.CurrentNode, v.PendingEmpNo, v.PendingRole, v.FinalEmpNo })
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        var todo = 0;
        foreach (var p in rows)
        {
            var ver = p.Ver;

            var node = MotorNode.NormalizeResting(ver?.CurrentNode ?? MotorNode.None);
            if (ver is not null
                && string.Equals(ver.Status, MotorFlow.VersionArchived, StringComparison.OrdinalIgnoreCase))
                node = MotorNode.Archived;

            var pendingEmpNo = ver?.PendingEmpNo;
            var pendingRole = ver?.PendingRole;
            if (string.IsNullOrWhiteSpace(pendingEmpNo) && string.IsNullOrWhiteSpace(pendingRole))
            {
                var (emp, role) = MotorNode.PendingOf(
                    node, p.OwnerEmpNo, p.EngineerCode, p.Ver?.FinalEmpNo);
                pendingEmpNo = emp;
                pendingRole = role;
            }

            if (MotorNode.IsMine(node, pendingEmpNo, pendingRole, me, myRole)) todo++;
        }

        return todo;
    }

    /// <summary>
    /// 「全部」视图用：把已分页的项目行构建成电机列表行。
    /// 供页面统一按主表排序分页后分流调用，避免各产品各自分页再拼接导致同类扎堆。
    /// </summary>
    public async Task<List<MotorLxListDto>> BuildRowsFromProjectsAsync(
        List<ProjectModel> page, string? myEmpNo, string? myRole, CancellationToken ct)
    {
        var rows = await BuildListRowsAsync(page, ct);
        await FillStageAsync(rows, myEmpNo, myRole, ct);
        return rows;
    }

    /// <summary>
    /// 「全部」视图用：按统一条件过滤 / 排序 / 分页项目主表，返回项目行供分流构建。
    /// </summary>
    public async Task<(List<ProjectModel> Page, int Total)> QueryProjectModelsAsync(
        MotorLxQueryDto query, int skip, int take, string? sortLabel, bool sortDescending,
        string[] productTypes, string? myEmpNo, string? myRole, CancellationToken ct,
        bool viewAllProjects = false)
    {
        var q = _db.Projects.AsNoTracking()
            .Where(x => x.DeleteFlag != "X"
                        && x.Status != ProjectStatus.Void
                        && productTypes.Contains(x.ProductType));
        q = await ApplyVisibility(q, myEmpNo, myRole, viewAllProjects);
        q = ApplyProjectFilters(q, query.Filters, query.FilterColumn, query.Keyword);
        var total = await q.CountAsync(ct);
        var page = await ApplyProjectSort(q, sortLabel, sortDescending)
            .Skip(Math.Max(0, skip))
            .Take(take <= 0 ? 20 : take)
            .ToListAsync(ct);
        return (page, total);
    }

    /// <summary>
    /// 把项目行投影成列表行，并补上当前版本的立项单信息
    /// （DocGuid 用于「编辑」跳转，Status 用于阶段与状态列）。
    /// </summary>
    private async Task<List<MotorLxListDto>> BuildListRowsAsync(
        List<ProjectModel> page, CancellationToken ct)
    {
        if (page.Count == 0) return [];

        var guids = page.Select(x => x.ProjectGuid).Distinct().ToList();

        // 只取定位当前版本需要的列，不把 120 多个业务字段拉回来
        var motorLxRows = await _db.MotorLx.AsNoTracking()
            .Where(x => x.DeleteFlag != "X" && guids.Contains(x.ProjectGuid))
            .Select(x => new MotorLxListDto
            {
                Id = x.Id,
                ProjectGuid = x.ProjectGuid,
                DocGuid = x.DocGuid,
                VersionNo = x.VersionNo,
                Status = x.Status,
                IsDraft = x.IsDraft,
                EngineerEmpNo = x.EngineerCode,
                ProductType = ProjectTypes.Motor
            })
            .ToListAsync(ct);

        var byProject = motorLxRows
            .GroupBy(x => x.ProjectGuid)
            .ToDictionary(g => g.Key, g => g.ToList());

        var list = new List<MotorLxListDto>(page.Count);
        foreach (var p in page)
        {
            byProject.TryGetValue(p.ProjectGuid, out var docs);

            // 优先匹配项目表上的 CurrentVersionNo，匹配不到时回落到最新一条
            var lx = docs is null || docs.Count == 0
                ? null
                : docs.FirstOrDefault(x => SameVersion(x.VersionNo, p.CurrentVersionNo))
                  ?? docs.OrderByDescending(x => x.Id).First();

            list.Add(new MotorLxListDto
            {
                ProjectGuid = p.ProjectGuid,
                DocGuid = lx?.DocGuid ?? "",
                VersionNo = lx?.VersionNo ?? p.CurrentVersionNo ?? "",
                ProductType = string.IsNullOrWhiteSpace(p.ProductType) ? ProjectTypes.Motor : p.ProductType,
                Customer = p.Customer,
                DemandPerson = p.DemandPerson,
                CustomerPartCode = p.CustomerPartCode,
                ProjectNo = p.ProjectNo,
                MotorModelSpec = p.MotorModelSpec,
                Description = p.Description,
                OwnerEmpNo = p.OwnerEmpNo,
                EngineerEmpNo = lx?.EngineerEmpNo,
                Status = lx?.Status,
                IsDraft = lx?.IsDraft ?? true,
                UpdatePersonCode = p.UpdatePersonCode,
                UpdateTime = p.UpdateTime,
                CreatePersonCode = p.CreatePersonCode,
                CreateTime = p.CreateTime
            });
        }

        // 展示用姓名统一从员工表批量取（业务表只存工号，员工改名不用回刷业务数据）
        var nameKeys = list
            .SelectMany(x => new[] { x.OwnerEmpNo, x.EngineerEmpNo, x.UpdatePersonCode, x.CreatePersonCode })
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (nameKeys.Count > 0)
        {
            var empRows = await _db.Employees.AsNoTracking()
                .Where(x => nameKeys.Contains(x.EmpNo))
                .Select(x => new { x.EmpNo, x.EmpName })
                .ToListAsync(ct);

            var nameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in empRows)
            {
                if (!string.IsNullOrWhiteSpace(e.EmpName))
                    nameMap[e.EmpNo] = e.EmpName!.Trim();
            }

            foreach (var r in list)
            {
                r.OwnerName = NameOf(nameMap, r.OwnerEmpNo);
                r.EngineerName = NameOf(nameMap, r.EngineerEmpNo);
                r.UpdatePersonName = NameOf(nameMap, r.UpdatePersonCode);
                r.CreatePersonName = NameOf(nameMap, r.CreatePersonCode);
            }
        }

        return list;
    }

    private static bool SameVersion(string? a, string? b)
        => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? NameOf(Dictionary<string, string> names, string? empNo)
        => !string.IsNullOrWhiteSpace(empNo) && names.TryGetValue(empNo.Trim(), out var n) ? n : null;

    /// <summary>
    /// 批量补齐当前页各项目的节点、阶段与待办。
    ///
    /// 流程只认版本表上的 CurrentNode —— 这是「现在走到第几步、在等谁」的唯一权威；
    /// 三张单据在这只用来补 DocGuid（入口跳转）、步骤完成标记和悬停时间，不再参与阶段推导。
    /// 节点没回填（0）时按节点 1 处理，待办人按节点规则从项目表推。
    /// </summary>
    private async Task FillStageAsync(
        List<MotorLxListDto> rows, string? myEmpNo, string? myRole, CancellationToken ct)
    {
        if (rows.Count == 0) return;

        var guids = rows.Select(x => (x.ProjectGuid ?? "").Trim())
                        .Where(x => x.Length > 0)
                        .Distinct()
                        .ToList();
        if (guids.Count == 0) return;

        // 规格书 / 承认书按「项目 + 版本」取最新一条，旧数据没有版本号时会落到同一个 key 上。
        var ggRows = await _db.MotorGg.AsNoTracking()
            .Where(x => x.DeleteFlag != "X" && guids.Contains(x.ProjectGuid))
            .Select(x => new { x.ProjectGuid, x.VersionNo, x.Status, x.Id, x.UpdateTime, x.DocGuid })
            .ToListAsync(ct);

        var crRows = await _db.MotorCr.AsNoTracking()
            .Where(x => x.DeleteFlag != "X" && guids.Contains(x.ProjectGuid))
            .Select(x => new { x.ProjectGuid, x.VersionNo, x.Status, x.Id, x.UpdateTime, x.DocGuid })
            .ToListAsync(ct);

        var verRows = await _db.ProjectVersions.AsNoTracking()
            .Where(x => guids.Contains(x.ProjectGuid))
            .Select(x => new
            {
                x.ProjectGuid,
                x.VersionNo,
                x.Status,
                x.CurrentNode,
                x.PendingEmpNo,
                x.PendingRole,
                x.ManagerEmpNo,
                x.FinalEmpNo,
                x.NodeEnterTime
            })
            .ToListAsync(ct);

        var ggMap = ggRows
            .GroupBy(x => VerKey(x.ProjectGuid, x.VersionNo))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());

        var crMap = crRows
            .GroupBy(x => VerKey(x.ProjectGuid, x.VersionNo))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());

        var verMap = verRows
            .GroupBy(x => VerKey(x.ProjectGuid, x.VersionNo))
            .ToDictionary(g => g.Key, g => g.First());

        // 每个版本最后一条流程记录的状态：用来判断这一版是不是刚被退回（退回后没人再动过）。
        // 时间一并带出，版本表 NodeEnterTime 为空的老数据拿它兜底停留起点。
        var lastLogRows = await _db.ProjectFlowLogs.AsNoTracking()
            .Where(x => guids.Contains(x.ProjectGuid))
            .Select(x => new { x.ProjectGuid, x.VersionNo, x.Seq, x.State, x.ActionTime, x.CreateTime })
            .ToListAsync(ct);

        var lastLogMap = lastLogRows
            .GroupBy(x => VerKey(x.ProjectGuid, x.VersionNo))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Seq).First());

        // 审批节点的显示名（研发经理 / 终审人）也从员工表取
        var approverKeys = verRows
            .SelectMany(x => new[] { x.ManagerEmpNo, x.FinalEmpNo })
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var approverNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (approverKeys.Count > 0)
        {
            var apRows = await _db.Employees.AsNoTracking()
                .Where(x => approverKeys.Contains(x.EmpNo))
                .Select(x => new { x.EmpNo, x.EmpName })
                .ToListAsync(ct);

            foreach (var a in apRows)
            {
                if (!string.IsNullOrWhiteSpace(a.EmpName))
                    approverNames[a.EmpNo] = a.EmpName!.Trim();
            }
        }

        foreach (var row in rows)
        {
            var key = VerKey(row.ProjectGuid, row.VersionNo);
            ggMap.TryGetValue(key, out var gg);
            crMap.TryGetValue(key, out var cr);
            verMap.TryGetValue(key, out var ver);

            // 停在 2/4/8（提交时的伴随节点）的历史数据，按它前面那个可停留节点处理
            var node = MotorNode.NormalizeResting(ver?.CurrentNode ?? MotorNode.None);
            var archived = node == MotorNode.Archived
                           || string.Equals(ver?.Status, MotorFlow.VersionArchived, StringComparison.OrdinalIgnoreCase);
            if (archived) node = MotorNode.Archived;

            row.Node = node;
            row.NodeText = MotorNode.Title(node);
            row.Stage = MotorNode.Stage(node);
            // 节点 6 还在回传签字版；签字版已上传时直接挪到承认书阶段
            if (node == MotorNode.GgSign && MotorFlow.IsGgDone(gg?.Status))
                row.Stage = MotorFlow.StageCr;
            row.StageText = row.NodeText;

            row.StepLxDone = MotorFlow.IsLxDone(row.Status);
            row.StepGgDone = MotorFlow.IsGgDone(gg?.Status);
            row.StepCrDone = MotorFlow.IsCrDone(cr?.Status);
            row.StepArchived = archived;

            row.GgDocGuid = gg?.DocGuid ?? "";
            row.CrDocGuid = cr?.DocGuid ?? "";
            row.GgStatus = gg?.Status;
            row.CrStatus = cr?.Status;

            row.StageTime = cr?.UpdateTime ?? gg?.UpdateTime ?? row.UpdateTime;

            // 进入当前节点的时间：版本表优先；老数据依次用最后一条流程记录时间、阶段时间、创建时间兜底
            var lastLog = lastLogMap.TryGetValue(key, out var log) ? log : null;
            var logTime = lastLog is null ? (DateTime?)null : (lastLog.ActionTime == default ? lastLog.CreateTime : lastLog.ActionTime);
            row.NodeEnterTime = ver?.NodeEnterTime
                                ?? (logTime is { } lt && lt != default ? lt : (DateTime?)null)
                                ?? row.StageTime
                                ?? row.UpdateTime
                                ?? row.CreateTime;

            // 版本表还没回填待办人时（老数据），按节点规则从项目表临时推一个
            var pendingEmpNo = ver?.PendingEmpNo;
            var pendingRole = ver?.PendingRole;
            if (string.IsNullOrWhiteSpace(pendingEmpNo) && string.IsNullOrWhiteSpace(pendingRole))
            {
                var (emp, role) = MotorNode.PendingOf(
                    node, row.OwnerEmpNo, row.EngineerEmpNo, ver?.FinalEmpNo);
                pendingEmpNo = emp;
                pendingRole = role;
            }

            row.PendingEmpNo = pendingEmpNo;
            row.PendingRole = pendingRole;
            row.PendingName = MotorNode.PendingName(
                node, pendingEmpNo, pendingRole,
                row.OwnerName, row.OwnerEmpNo,
                row.EngineerName, row.EngineerEmpNo,
                ver is null ? null : NameOf(approverNames, ver.ManagerEmpNo),
                ver is null ? null : NameOf(approverNames, ver.FinalEmpNo));

            row.IsMyTodo = MotorNode.IsMine(node, pendingEmpNo, pendingRole, myEmpNo, myRole);

            // 这一版最后一步是「退回」：当前处理人标成「被退回，重新编写中」
            row.Rejected = lastLog is not null
                           && string.Equals(lastLog.State, MotorFlow.LogReject, StringComparison.Ordinal);
        }
    }

    private static string VerKey(string? projectGuid, string? versionNo)
        => (projectGuid ?? "").Trim() + "|" + (versionNo ?? "").Trim();

    /// <summary>
    /// 删除项目（软删除）：项目行标 X + 状态置为作废，
    /// 同时把该项目下所有版本的立项单 / 规格书 / 承认书一并标删，
    /// 避免详情页按 DocGuid 打开时还能看到已删项目。
    /// 返回受影响的项目数。
    /// </summary>
    public async Task<int> SoftDeleteAsync(
        IEnumerable<string> docGuids,
        string? empNo,
        IEnumerable<string>? projectGuids = null,
        CancellationToken ct = default)
    {
        var guids = docGuids
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var directProjectGuids = (projectGuids ?? Enumerable.Empty<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 列表给的是当前版本立项单的 DocGuid；立项单缺失（老项目）时 DocGuid 为空，
        // 这时直接用列表行的 ProjectGuid 兜底，避免「有项目却删不掉」。
        var fromDocs = guids.Count > 0
            ? await _db.MotorLx.AsNoTracking()
                .Where(x => guids.Contains(x.DocGuid) && x.DeleteFlag != "X")
                .Select(x => x.ProjectGuid)
                .ToListAsync(ct)
            : new List<string>();

        var targetProjectGuids = directProjectGuids.Concat(fromDocs)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (targetProjectGuids.Count == 0) return 0;

        var now = DateTime.Now;

        var projects = await _db.Projects
            .Where(x => targetProjectGuids.Contains(x.ProjectGuid) && x.DeleteFlag != "X")
            .ToListAsync(ct);

        var lxs = await _db.MotorLx
            .Where(x => targetProjectGuids.Contains(x.ProjectGuid) && x.DeleteFlag != "X")
            .ToListAsync(ct);

        var ggs = await _db.MotorGg
            .Where(x => targetProjectGuids.Contains(x.ProjectGuid) && x.DeleteFlag != "X")
            .ToListAsync(ct);

        var crs = await _db.MotorCr
            .Where(x => targetProjectGuids.Contains(x.ProjectGuid) && x.DeleteFlag != "X")
            .ToListAsync(ct);

        foreach (var row in lxs)
        {
            row.DeleteFlag = "X";
            row.DeleteTime = now;
            row.DeletePersonCode = empNo;
        }

        foreach (var row in ggs)
        {
            row.DeleteFlag = "X";
            row.DeleteTime = now;
            row.DeletePersonCode = empNo;
        }

        foreach (var row in crs)
        {
            row.DeleteFlag = "X";
            row.DeleteTime = now;
            row.DeletePersonCode = empNo;
        }

        foreach (var p in projects)
        {
            p.DeleteFlag = "X";
            p.DeleteTime = now;
            p.DeletePersonCode = empNo;
            p.Status = ProjectStatus.Void;
            p.UpdateTime = now;
            p.UpdatePersonCode = empNo;
        }

        await _db.SaveChangesAsync(ct);

        // 项目行缺失时（老数据）至少回报单据数，避免页面提示「没有可删除的记录」
        return projects.Count > 0 ? projects.Count : lxs.Count;
    }

    /// <summary>
    /// 多条件筛选：每个条件内部是「字段包含关键字」，条件之间 AND。
    /// 没有任何有效条件时回退到老的单一 FilterColumn/Keyword 口径（其它调用方仍在用）。
    /// </summary>
    private static IQueryable<ProjectModel> ApplyProjectFilters(
        IQueryable<ProjectModel> q,
        IReadOnlyCollection<ListFilterCondition>? filters,
        string? fallbackColumn,
        string? fallbackKeyword)
    {
        var applied = 0;
        if (filters is { Count: > 0 })
        {
            foreach (var f in filters)
            {
                var kw = (f.Keyword ?? "").Trim();
                if (kw.Length == 0) continue;
                q = ApplyProjectKeyword(q, f.Column, kw);
                applied++;
            }
        }

        if (applied == 0)
        {
            var kw = (fallbackKeyword ?? "").Trim();
            if (kw.Length > 0)
                q = ApplyProjectKeyword(q, fallbackColumn, kw);
        }

        return q;
    }

    private static IQueryable<ProjectModel> ApplyProjectKeyword(
        IQueryable<ProjectModel> q, string? filterColumn, string keyword)
    {
        return filterColumn switch
        {
            MotorLxFilterColumns.DemandPerson =>
                q.Where(x => x.DemandPerson != null && x.DemandPerson.Contains(keyword)),
            MotorLxFilterColumns.CustomerPartCode =>
                q.Where(x => x.CustomerPartCode != null && x.CustomerPartCode.Contains(keyword)),
            MotorLxFilterColumns.ProjectNo =>
                q.Where(x => x.ProjectNo != null && x.ProjectNo.Contains(keyword)),
            MotorLxFilterColumns.MotorModelSpec =>
                q.Where(x => x.MotorModelSpec != null && x.MotorModelSpec.Contains(keyword)),
            MotorLxFilterColumns.Description =>
                q.Where(x => x.Description != null && x.Description.Contains(keyword)),
            MotorLxFilterColumns.OwnerEmpNo =>
                q.Where(x => x.OwnerEmpNo != null && x.OwnerEmpNo.Contains(keyword)),
            _ => q.Where(x => x.Customer != null && x.Customer.Contains(keyword))
        };
    }

    /// <summary>
    /// 数据范围下推到 SQL：管理员/销售经理看全部；业务员只看负责人是自己；
    /// 研发工程师/研发经理看指派给自己（立项工程师）或自己要审批（版本经理/终审/待办人）的项目。
    /// 人员管理「数据范围」里勾了「全部项目（项目管理）」的也看全部。
    /// 必须在分页前过滤，否则分页总数会包含无权查看的项目。
    /// </summary>
    /// <summary>
    /// 按组织树计算部门范围的可见性：研发经理按「其负责的研发部门节点 + 全部下级科室」匹配工程师，
    /// 销售小组按「研发一部/二部节点 + 全部下级科室」筛选项目。
    /// </summary>
    private async Task<IQueryable<ProjectModel>> ApplyVisibility(
        IQueryable<ProjectModel> q, string? myEmpNo, string? myRole, bool viewAllProjects = false)
    {
        var me = (myEmpNo ?? "").Trim();
        if (me.Length == 0) return q.Where(_ => false);

        if (viewAllProjects) return q;
        if (AppRoles.IsAdmin(myRole, myEmpNo)) return q;

        if (AppRoles.IsRdRole(myRole))
        {
            // 工程师：当前版本立项单上登记的 EngineerCode，且流程已经进到研发环节（节点 3 起）；
            // 审批人：当前版本的研发经理 / 终审人 / 待办工号（三者覆盖指派审批与角色待办落到具体人的情况）。
            // 「全部」视图会复用本方法同时过滤电机 + 遥控器，所以两张立项单表都要查；
            // 单产品视图外层已按 ProductType 限定，多查一张表不影响结果。
            //
            // 节点 ≤ 2（编写立项单 / 指派工程师）是业务员的地盘：规格书被退回立项单后，
            // 项目要从研发侧消失，等业务员重新提交、节点回到 3 再出现。
            var selfScope = q.Where(x =>
                (_db.MotorLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                      && l.DeleteFlag != "X"
                                      && l.VersionNo == x.CurrentVersionNo
                                      && l.EngineerCode == me)
                 && _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                 && v.VersionNo == x.CurrentVersionNo
                                                 && v.CurrentNode > MotorNode.AssignEngineer))
                || (_db.RemoteLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                          && l.DeleteFlag != "X"
                                          && l.VersionNo == x.CurrentVersionNo
                                          && l.EngineerCode == me)
                    && _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                    && v.VersionNo == x.CurrentVersionNo
                                                    && v.CurrentNode > MotorNode.AssignEngineer))
                || _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                && v.VersionNo == x.CurrentVersionNo
                                                && (v.PendingEmpNo == me
                                                    || ((v.ManagerEmpNo == me || v.FinalEmpNo == me)
                                                        && v.CurrentNode > MotorNode.AssignEngineer))));

            // 特殊化：研发部门经理可看「销售提交给本部门工程师」的全部项目。
            // 部门 → 经理组集中配置在 ProjectSpecialSettings，别在这里写死工号。
            var departments = ProjectSpecialSettings.DepartmentsOfManager(me).ToList();
            if (departments.Count == 0) return selfScope;

            var tree = await _orgs.GetTreeAsync();
            var orgIds = departments.SelectMany(d => tree.SubtreeIds(d)).ToList();
            var deptNames = departments.SelectMany(d => tree.SubtreeNames(d)).ToList();
            if (orgIds.Count == 0 && deptNames.Count == 0) return selfScope;

            return q.Where(x =>
                (_db.MotorLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                      && l.DeleteFlag != "X"
                                      && l.VersionNo == x.CurrentVersionNo
                                      && l.EngineerCode == me)
                 && _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                 && v.VersionNo == x.CurrentVersionNo
                                                 && v.CurrentNode > MotorNode.AssignEngineer))
                || (_db.RemoteLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                          && l.DeleteFlag != "X"
                                          && l.VersionNo == x.CurrentVersionNo
                                          && l.EngineerCode == me)
                    && _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                    && v.VersionNo == x.CurrentVersionNo
                                                    && v.CurrentNode > MotorNode.AssignEngineer))
                || _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                && v.VersionNo == x.CurrentVersionNo
                                                && (v.PendingEmpNo == me
                                                    || ((v.ManagerEmpNo == me || v.FinalEmpNo == me)
                                                        && v.CurrentNode > MotorNode.AssignEngineer)))
                || (_db.MotorLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                         && l.DeleteFlag != "X"
                                         && l.VersionNo == x.CurrentVersionNo
                                         && l.EngineerCode != null
                                         && _db.Employees.Any(e => e.EmpNo == l.EngineerCode
                                                                   && ((e.OrgId != null && orgIds.Contains(e.OrgId.Value))
                                                                       || (e.Department != null && deptNames.Contains(e.Department)))))
                    && _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                    && v.VersionNo == x.CurrentVersionNo
                                                    && v.CurrentNode > MotorNode.AssignEngineer))
                || (_db.RemoteLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                          && l.DeleteFlag != "X"
                                          && l.VersionNo == x.CurrentVersionNo
                                          && l.EngineerCode != null
                                          && _db.Employees.Any(e => e.EmpNo == l.EngineerCode
                                                                    && ((e.OrgId != null && orgIds.Contains(e.OrgId.Value))
                                                                        || (e.Department != null && deptNames.Contains(e.Department)))))
                    && _db.ProjectVersions.Any(v => v.ProjectGuid == x.ProjectGuid
                                                    && v.VersionNo == x.CurrentVersionNo
                                                    && v.CurrentNode > MotorNode.AssignEngineer)));
        }

        // 销售：本人提交的始终可见；配置了销售小组时，本组同事提交给研发一部 / 二部的项目也可见。
        // 小组配置在 ProjectSpecialSettings，别在这里写死工号。
        var peers = ProjectSpecialSettings.SalesPeersOf(me).ToList();
        if (peers.Count == 0)
            return q.Where(x => x.OwnerEmpNo == me);

        var rdDepartments = ProjectSpecialSettings.RdDepartments.ToList();
        var tree2 = await _orgs.GetTreeAsync();
        var rdOrgIds = rdDepartments.SelectMany(d => tree2.SubtreeIds(d)).ToList();
        var rdDeptNames = rdDepartments.SelectMany(d => tree2.SubtreeNames(d)).ToList();
        return q.Where(x =>
            x.OwnerEmpNo == me
            || (x.OwnerEmpNo != null
                && peers.Contains(x.OwnerEmpNo)
                && (_db.MotorLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                          && l.DeleteFlag != "X"
                                          && l.VersionNo == x.CurrentVersionNo
                                          && l.EngineerCode != null
                                          && _db.Employees.Any(e => e.EmpNo == l.EngineerCode
                                                                    && ((e.OrgId != null && rdOrgIds.Contains(e.OrgId.Value))
                                                                        || (e.Department != null && rdDeptNames.Contains(e.Department)))))
                    || _db.RemoteLx.Any(l => l.ProjectGuid == x.ProjectGuid
                                             && l.DeleteFlag != "X"
                                             && l.VersionNo == x.CurrentVersionNo
                                             && l.EngineerCode != null
                                             && _db.Employees.Any(e => e.EmpNo == l.EngineerCode
                                                                       && ((e.OrgId != null && rdOrgIds.Contains(e.OrgId.Value))
                                                                           || (e.Department != null && rdDeptNames.Contains(e.Department))))))));
    }

    /// <summary>排序列白名单；统一追加 Id 作为并列时的次序，保证翻页结果稳定。</summary>
    private static IQueryable<ProjectModel> ApplyProjectSort(
        IQueryable<ProjectModel> q, string? sortLabel, bool descending)
    {
        return sortLabel switch
        {
            "Customer" => descending
                ? q.OrderByDescending(x => x.Customer).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.Customer).ThenBy(x => x.Id),
            "DemandPerson" => descending
                ? q.OrderByDescending(x => x.DemandPerson).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.DemandPerson).ThenBy(x => x.Id),
            "CustomerPartCode" => descending
                ? q.OrderByDescending(x => x.CustomerPartCode).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.CustomerPartCode).ThenBy(x => x.Id),
            "MotorModelSpec" => descending
                ? q.OrderByDescending(x => x.MotorModelSpec).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.MotorModelSpec).ThenBy(x => x.Id),
            "Status" => descending
                ? q.OrderByDescending(x => x.Status).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.Status).ThenBy(x => x.Id),
            "UpdateTime" => descending
                ? q.OrderByDescending(x => x.UpdateTime).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.UpdateTime).ThenBy(x => x.Id),
            _ => descending
                ? q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id)
                : q.OrderBy(x => x.CreateTime).ThenBy(x => x.Id)
        };
    }

    private static void CopyBusinessFields(MotorLxModel src, MotorLxModel dest)
    {
        dest.Customer = src.Customer;
        dest.DemandPerson = src.DemandPerson;
        dest.CustomerPartCode = src.CustomerPartCode;
        dest.MotorModelSpec = src.MotorModelSpec;
        dest.Description = src.Description;
        dest.TimeToRequest = src.TimeToRequest;
        dest.RequiredCompletionTime = src.RequiredCompletionTime;

        dest.InputVoltage = src.InputVoltage;
        dest.InputVoltageOther = src.InputVoltageOther;
        dest.RatedCurrentNoLoad = src.RatedCurrentNoLoad;
        dest.RatedCurrentFullLoad = src.RatedCurrentFullLoad;
        dest.RatedPower = src.RatedPower;
        dest.RatedTorque = src.RatedTorque;
        dest.RatedLevelSpeed = src.RatedLevelSpeed;
        dest.DefaultRunningSpeed = src.DefaultRunningSpeed;
        dest.OperatingNoise = src.OperatingNoise;
        dest.FastCharge = src.FastCharge;
        dest.MaxRunningTime = src.MaxRunningTime;
        dest.MotorHead = src.MotorHead;
        dest.Shaft = src.Shaft;
        dest.OuterTubeDiameter = src.OuterTubeDiameter;
        dest.OuterTubeColor = src.OuterTubeColor;
        dest.OuterTubeLengthLimit = src.OuterTubeLengthLimit;
        dest.MotorWeight = src.MotorWeight;
        dest.MotorLength = src.MotorLength;
        dest.OperationMethod = src.OperationMethod;
        dest.ProgramCode = src.ProgramCode;
        dest.CrownAndDrive = src.CrownAndDrive;
        dest.RemoteController = src.RemoteController;
        dest.ChargingMethod = src.ChargingMethod;
        dest.ChargingMethodNo = src.ChargingMethodNo;
        dest.JstPlugV = src.JstPlugV;
        dest.JstPlugA = src.JstPlugA;

        dest.LeadWireSpecification = src.LeadWireSpecification;
        dest.CordCertified = src.CordCertified;
        dest.CordColor = src.CordColor;
        dest.CordColorOther = src.CordColorOther;
        dest.CordType = src.CordType;
        dest.CordTypeOther = src.CordTypeOther;
        dest.CordPlug = src.CordPlug;
        dest.CordLength = src.CordLength;
        dest.CordOtherRequirements = src.CordOtherRequirements;
        dest.WireLength = src.WireLength;

        dest.RemoteFrequency = src.RemoteFrequency;
        dest.RemoteFrequencyOther = src.RemoteFrequencyOther;
        dest.MotorFunction = src.MotorFunction;
        dest.RemoteDistance = src.RemoteDistance;
        dest.RemoteTechnology = src.RemoteTechnology;
        dest.RemoteProtocol = src.RemoteProtocol;
        dest.RemoteProtocolOther = src.RemoteProtocolOther;
        dest.SmartModule = src.SmartModule;
        dest.SmartModuleOther = src.SmartModuleOther;
        dest.SignalReceivingDistance = src.SignalReceivingDistance;
        dest.SignalReceivingProtocol = src.SignalReceivingProtocol;

        dest.BuiltInLithiumWhether = src.BuiltInLithiumWhether;
        dest.BuiltInLithiumBatteryCell = src.BuiltInLithiumBatteryCell;
        dest.BuiltInLithiumBattery2 = src.BuiltInLithiumBattery2;
        dest.InputPower = src.InputPower;
        dest.InputPowerOther = src.InputPowerOther;
        dest.IpLevel = src.IpLevel;
        dest.IpLevelOther = src.IpLevelOther;
        dest.UsageEnv = src.UsageEnv;
        dest.UsageEnvOther = src.UsageEnvOther;

        dest.Application1 = src.Application1;
        dest.Application2 = src.Application2;
        dest.Application3 = src.Application3;
        dest.Application4 = src.Application4;
        dest.Application5 = src.Application5;
        dest.Application6 = src.Application6;
        dest.Application7 = src.Application7;
        dest.Application8 = src.Application8;
        dest.Application9 = src.Application9;
        dest.Application10 = src.Application10;

        dest.MaxWidth = src.MaxWidth;
        dest.MaxHeight = src.MaxHeight;
        dest.PayloadWeight = src.PayloadWeight;
        dest.MarketDemandYear = src.MarketDemandYear;
        dest.MarketDemandQuantity = src.MarketDemandQuantity;
        dest.IsPrototypeNeeded = src.IsPrototypeNeeded;
        dest.PrototypeProvidedTime = src.PrototypeProvidedTime;
        dest.PrototypeQuantity = src.PrototypeQuantity;
        dest.ExpectedPrototypeConfirmTime = src.ExpectedPrototypeConfirmTime;

        dest.SCRequirementUL = src.SCRequirementUL;
        dest.SCRequirementCE = src.SCRequirementCE;
        dest.SCRequirementFCC = src.SCRequirementFCC;
        dest.SCRequirementROHS = src.SCRequirementROHS;
        dest.SCRequirementOtherC = src.SCRequirementOtherC;
        dest.SCRequirementOther = src.SCRequirementOther;

        dest.SpecialFunction = src.SpecialFunction;
        dest.PackageMaxSize = src.PackageMaxSize;
        dest.PackageMaxWeight = src.PackageMaxWeight;
        dest.PackageOther = src.PackageOther;
        dest.OtherRequirement = src.OtherRequirement;
        dest.DemandChange = src.DemandChange;
        dest.Remark = src.Remark;
    }
}
