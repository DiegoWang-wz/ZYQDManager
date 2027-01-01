using System.Text.Json;
using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using MudBlazor;
using MudBlazor.Services;
using Serilog;
using Serilog.Events;
using Microsoft.Extensions.Options;
using ZYQDManager.Components;
using ZYQDManager.DataDtos;
using ZYQDManager.DataModels;
using ZYQDManager.Services;
using ZYQDManager.Utilities;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(SelectOptions.FileName, optional: true, reloadOnChange: true);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.Configure<CircuitOptions>(options =>
{
    options.DetailedErrors = builder.Configuration.GetValue<bool>("CircuitOptions:DetailedErrors")
                             || builder.Environment.IsDevelopment();
});

const long excelUploadLimit = 32L * 1024 * 1024;
builder.Services.Configure<HubOptions>(options =>
{
    options.MaximumReceiveMessageSize = excelUploadLimit;
});
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = excelUploadLimit;
});

builder.Services.AddMudServices(config =>
{
    config.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomCenter;
    config.SnackbarConfiguration.PreventDuplicates = true;
    config.SnackbarConfiguration.NewestOnTop = false;
});
builder.Services.AddTransient<MudLocalizer, ChineseMudLocalizer>();

builder.Services.AddControllers(options => { options.Filters.Add(new IgnoreAntiforgeryTokenAttribute()); });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ZYQDManager API",
        Version = "v1",
        Description = "致优渠道管理 API"
    });
});

builder.Services.AddDbContext<SqlServerDbContext>(opt =>
{
    var conn = builder.Configuration.GetConnectionString("Sunlight_Management_BU");
    opt.UseSqlServer(conn);
});

var jsonOptions = new JsonSerializerOptions
{
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
};
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNameCaseInsensitive = jsonOptions.PropertyNameCaseInsensitive;
    options.SerializerOptions.PropertyNamingPolicy = jsonOptions.PropertyNamingPolicy;
    options.SerializerOptions.DictionaryKeyPolicy = jsonOptions.DictionaryKeyPolicy;
});

builder.Services.AddHttpClient();
builder.Services.AddHttpClient("LegacyFiles", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(60);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        UseProxy = false,
        Proxy = null
    });
builder.Services.Configure<FileOperationOptions>(builder.Configuration.GetSection(FileOperationOptions.SectionName));
builder.Services.AddHttpClient(FileOperationOptions.HttpClientName, (sp, client) =>
    {
        var opts = sp.GetRequiredService<IOptions<FileOperationOptions>>().Value;
        client.BaseAddress = new Uri(opts.ResolvedBaseUrl() + "/");
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        UseProxy = false,
        Proxy = null
    });
builder.Services.Configure<OaApiOptions>(builder.Configuration.GetSection(OaApiOptions.SectionName));
builder.Services.AddHttpClient(OaApiOptions.HttpClientName, (sp, client) =>
    {
        var opts = sp.GetRequiredService<IOptions<OaApiOptions>>().Value;
        var baseUrl = (opts.BaseUrl ?? "").Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(baseUrl))
            client.BaseAddress = new Uri(baseUrl + "/");
        client.Timeout = TimeSpan.FromMinutes(2);
        client.DefaultRequestHeaders.ExpectContinue = false;
    })
    .ConfigurePrimaryHttpMessageHandler(() =>
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            Proxy = null
        };
        if (handler.SupportsRedirectConfiguration)
            handler.AllowAutoRedirect = false;
        return handler;
    });
builder.Services.Configure<IamOptions>(builder.Configuration.GetSection(IamOptions.SectionName));
builder.Services.AddHttpClient(IamOptions.HttpClientName, (sp, client) =>
    {
        var opts = sp.GetRequiredService<IOptions<IamOptions>>().Value;
        var baseUrl = (opts.BaseUrl ?? "").Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(baseUrl))
            client.BaseAddress = new Uri(baseUrl + "/");
        client.Timeout = TimeSpan.FromSeconds(30);
    })
    .ConfigurePrimaryHttpMessageHandler(sp =>
    {
        var opts = sp.GetRequiredService<IOptions<IamOptions>>().Value;
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            Proxy = null
        };
        if (opts.IgnoreSslCertificateErrors)
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        return handler;
    });
builder.Services.Configure<CentralApiOptions>(builder.Configuration.GetSection(CentralApiOptions.SectionName));
builder.Services.AddHttpClient(CentralApiOptions.HttpClientName, (sp, client) =>
    {
        var opts = sp.GetRequiredService<IOptions<CentralApiOptions>>().Value;
        var baseUrl = (opts.BaseUrl ?? "").Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(baseUrl))
            client.BaseAddress = new Uri(baseUrl + "/");
        client.Timeout = TimeSpan.FromSeconds(30);
    })
    .ConfigurePrimaryHttpMessageHandler(sp =>
    {
        var opts = sp.GetRequiredService<IOptions<CentralApiOptions>>().Value;
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            Proxy = null
        };
        if (opts.IgnoreSslCertificateErrors)
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        return handler;
    });
builder.Services.AddBlazoredLocalStorage();
builder.Services.AddScoped<LocalStorageHelper>();
builder.Services.AddScoped<LastListReturnService>();
builder.Services.AddScoped<NavigationHistoryService>();
builder.Services.AddScoped<TabNavigationService>();
builder.Services.Configure<SelectOptions>(builder.Configuration.GetSection(SelectOptions.SectionName));
builder.Services.Configure<LegacyFilesOptions>(builder.Configuration.GetSection(LegacyFilesOptions.SectionName));
builder.Services.Configure<AdminNotifyOptions>(builder.Configuration.GetSection(AdminNotifyOptions.SectionName));
builder.Services.Configure<LibreOfficeOptions>(builder.Configuration.GetSection(LibreOfficeOptions.SectionName));
builder.Services.Configure<InvoiceKpOptions>(builder.Configuration.GetSection(InvoiceKpOptions.SectionName));
builder.Services.AddHttpClient(InvoiceKpOptions.RateHttpClientName, (sp, client) =>
    {
        var opts = sp.GetRequiredService<IOptions<InvoiceKpOptions>>().Value;
        var baseUrl = (opts.RateApiBaseUrl ?? "").Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(baseUrl))
            client.BaseAddress = new Uri(baseUrl + "/");
        client.Timeout = TimeSpan.FromMinutes(2);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        UseProxy = false,
        Proxy = null,
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
    });
builder.Services.AddSingleton<AdminEmailStore>();
// 项目管理邮件提醒总开关（全局瞬时生效，状态落盘 logs/project-mail-switch.json）
builder.Services.AddSingleton<ProjectMailSwitch>();
builder.Services.AddScoped<IAppService, AppService>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IUserProfileService, UserProfileService>();
builder.Services.AddScoped<CentralUserInformationService>();
builder.Services.AddScoped<CentralAuthService>();
builder.Services.AddScoped<IamAuthService>();
builder.Services.AddScoped<SsoLoginService>();
builder.Services.AddSingleton<IamSsoTicketStore>();
builder.Services.AddScoped<CentralUserManagementService>();
builder.Services.AddScoped<OaDispatchService>();
// 角色判定：统一走 JcCommonApi（ZYQDManager 系统下的 Role），不再维护本地角色成员表
builder.Services.AddScoped<AppRoleService>();
builder.Services.AddScoped<UserCustomerAssignService>();
builder.Services.AddScoped<AdminNotifyService>();
// 项目流转邮件提醒：提交给下一步处理人时发带直达链接的邮件
builder.Services.AddScoped<ProjectTodoNotifyService>();
// 组织架构维护（部门 / 子部门树）
builder.Services.AddScoped<OrgDepartmentService>();
builder.Services.AddScoped<ProjectListService>();
builder.Services.AddScoped<MotorLxService>();
// 项目模块：单据读写、流程流转、签字版落盘、Excel/PDF 导出
builder.Services.AddScoped<MotorDocService>();
builder.Services.AddScoped<MotorFlowService>();
builder.Services.AddScoped<MotorPermissionService>();
builder.Services.AddScoped<MotorSignFileService>();
builder.Services.AddScoped<MotorImageService>();
builder.Services.AddScoped<MotorSheetExportService>();
// 遥控器模块：单据读写、流程流转、签字版落盘、Excel/PDF 导出（与电机模块同构）
builder.Services.AddScoped<RemoteLxService>();
builder.Services.AddScoped<RemoteDocService>();
builder.Services.AddScoped<RemoteFlowService>();
builder.Services.AddScoped<RemotePermissionService>();
builder.Services.AddScoped<RemoteSignFileService>();
builder.Services.AddScoped<RemoteImageService>();
builder.Services.AddScoped<RemoteSheetExportService>();
// 研发工程师名录：跨库读 JcCommonApi 的 CommonApi.dbo.CentralUsers（按 rd_engineer + 部门过滤）
builder.Services.AddScoped<RdEngineerDirectoryService>();
// 通用人员名片：按工号查姓名 / 部门 / 岗位（列表悬停提示用，带 10 分钟缓存）
builder.Services.AddScoped<UserDirectoryService>();
builder.Services.AddScoped<FileOperationService>();
builder.Services.AddScoped<CotractBaseService>();
builder.Services.AddScoped<ClientPaymentService>();
builder.Services.AddScoped<ClientAliasService>();
builder.Services.AddScoped<CrmCustomerService>();
builder.Services.AddScoped<CotractPiExcelService>();
builder.Services.AddScoped<LibreOfficePdfService>();
builder.Services.AddScoped<CotractPiService>();
builder.Services.AddScoped<DomesticContractService>();
builder.Services.AddScoped<DomesticContractExcelService>();
// 内销合同 PDF 的本机回退：LibreOffice 产出的 PDF 被公司加密时，改用 HTML + Edge 打印
builder.Services.AddScoped<DomesticContractPdfService>();
builder.Services.AddScoped<CustomsAndPackingService>();
builder.Services.AddScoped<CustomsAndPackingExcelService>();
builder.Services.AddScoped<SirExcelService>();
builder.Services.AddScoped<SirService>();
builder.Services.AddScoped<SirTemplateService>();
builder.Services.AddScoped<QuotationBaseService>();
builder.Services.AddScoped<QuotationBaseExcelService>();
builder.Services.AddScoped<QuotationService>();
builder.Services.AddScoped<QuotationExcelService>();
builder.Services.AddScoped<InvoiceKpService>();
builder.Services.AddScoped<SnackbarHelper>();
builder.Services.AddHttpContextAccessor();

var app = builder.Build();
CotractPiTypes.Bind(app.Services.GetRequiredService<IOptionsMonitor<SelectOptions>>());

try
{
    using var schemaScope = app.Services.CreateScope();
    var db = schemaScope.ServiceProvider.GetRequiredService<SqlServerDbContext>();
    var schemaLog = schemaScope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbSchema");
    DbSchema.EnsureAsync(db, schemaLog).GetAwaiter().GetResult();
}
catch (Exception ex)
{
    Log.Warning(ex, "启动时检查数据表失败");
}

// 后台预热 LibreOffice（固定配置目录 + --version），不阻塞启动
_ = Task.Run(async () =>
{
    try
    {
        await Task.Delay(1500);
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<LibreOfficePdfService>().WarmupAsync();
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "LibreOffice 后台预热失败");
    }
});

// 员工快照对齐：CommonApi.dbo.CentralUsers（角色真源）→ 本地 T_ZYQD_Employee（姓名/部门/岗位快照），
// 补掉注册、改角色时可能漏掉的行；单条写失败只影响快照，不影响登录。
_ = Task.Run(async () =>
{
    try
    {
        await Task.Delay(2500);
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<UserDirectoryService>().SyncEmployeesFromCentralAsync();
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "员工快照同步失败");
    }
});

var fwd = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor
                       | ForwardedHeaders.XForwardedProto
                       | ForwardedHeaders.XForwardedHost
};
fwd.KnownNetworks.Clear();
fwd.KnownProxies.Clear();
app.UseForwardedHeaders(fwd);

app.UseSwagger(c =>
{
    c.PreSerializeFilters.Add((swagger, httpReq) =>
    {
        var scheme = httpReq.Headers["X-Forwarded-Proto"].FirstOrDefault() ?? httpReq.Scheme;
        var host = httpReq.Headers["X-Forwarded-Host"].FirstOrDefault() ?? httpReq.Host.Value;
        var basePath = httpReq.Headers["X-Forwarded-Prefix"].FirstOrDefault() ?? httpReq.PathBase.Value;
        swagger.Servers = new List<OpenApiServer>
        {
            new() { Url = $"{scheme}://{host}{basePath}" }
        };
    });
});
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "ZYQDManager API V1");
    c.RoutePrefix = "swagger";
});

if (app.Environment.IsDevelopment())
    app.UseDeveloperExceptionPage();
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAntiforgery();

app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
    options.GetLevel = (httpContext, elapsedMs, ex) =>
    {
        var path = httpContext.Request.Path.Value ?? "";
        if (path.StartsWith("/_blazor") || path.StartsWith("/_framework") ||
            path.EndsWith(".js") || path.EndsWith(".css") ||
            path.EndsWith(".png") || path.EndsWith(".jpg") ||
            path.EndsWith(".ico") || path.EndsWith(".map"))
        {
            return LogEventLevel.Verbose;
        }

        if (ex != null) return LogEventLevel.Error;
        if (elapsedMs > 500) return LogEventLevel.Warning;
        return LogEventLevel.Information;
    };
    options.EnrichDiagnosticContext = (diag, http) =>
    {
        diag.Set("RequestHost", http.Request.Host.Value ?? "");
        diag.Set("RequestScheme", http.Request.Scheme);
        diag.Set("UserAgent", http.Request.Headers.UserAgent.ToString());
        diag.Set("RemoteIpAddress", http.Connection.RemoteIpAddress?.ToString() ?? "");
        diag.Set("RequestPath", http.Request.Path.Value ?? "");
        diag.Set("RequestMethod", http.Request.Method ?? "");
        diag.Set("ActionName", http.GetEndpoint()?.DisplayName ?? "");
        var wsMb = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1024d / 1024d;
        diag.Set("MemoryUsageMB", Math.Round(wsMb, 1));
    };
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapControllers();

app.MapGet("/api/db-test", async (IAppService appService, CancellationToken ct) =>
{
    var result = await appService.GetDbStatusAsync(ct);
    return Results.Json(result);
});

app.Run();
