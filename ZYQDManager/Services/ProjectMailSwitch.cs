using System.Text.Json;

namespace ZYQDManager.Services;

/// <summary>
/// 项目管理「邮件提醒」总开关：测试时一键关闭，不用发邮件；调完一键打开。
///
/// 状态存在 logs/project-mail-switch.json 并在内存缓存为单例，
/// 所有登录会话共享同一开关；重启后保持上次选择，默认开启。
/// </summary>
public sealed class ProjectMailSwitch
{
    private readonly string _filePath;
    private readonly ILogger<ProjectMailSwitch> _logger;
    private readonly object _gate = new();
    private volatile bool _enabled = true;

    public ProjectMailSwitch(IWebHostEnvironment env, ILogger<ProjectMailSwitch> logger)
    {
        _logger = logger;
        var dir = Path.Combine(env.ContentRootPath, "logs");
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            // 目录创建失败时退化为纯内存开关
        }

        _filePath = Path.Combine(dir, "project-mail-switch.json");
        Load();
    }

    /// <summary>true = 允许发项目提醒邮件；false = 一律不发。</summary>
    public bool Enabled => _enabled;

    /// <summary>设置开关并落盘（失败只记日志，不影响内存状态）。</summary>
    public void Set(bool enabled)
    {
        lock (_gate)
        {
            _enabled = enabled;
            try
            {
                File.WriteAllText(_filePath, JsonSerializer.Serialize(new State { Enabled = enabled }));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "写入项目邮件提醒开关状态失败");
            }
        }

        _logger.LogInformation("项目邮件提醒总开关：{State}", enabled ? "已开启" : "已关闭");
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(_filePath));
            if (state is not null) _enabled = state.Enabled;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取项目邮件提醒开关状态失败，按默认开启处理");
        }
    }

    private sealed class State
    {
        public bool Enabled { get; set; } = true;
    }
}
