using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;
using ZYQDManager.DataDtos;

namespace ZYQDManager.Services;

public class LibreOfficePdfService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly IOptionsMonitor<LibreOfficeOptions> _options;
    private readonly FileOperationService _fileOp;
    private readonly IHostEnvironment _env;
    private readonly ILogger<LibreOfficePdfService> _log;

    public LibreOfficePdfService(
        IOptionsMonitor<LibreOfficeOptions> options,
        FileOperationService fileOp,
        IHostEnvironment env,
        ILogger<LibreOfficePdfService> log)
    {
        _options = options;
        _fileOp = fileOp;
        _env = env;
        _log = log;
    }

    /// <summary>启动时后台自检 soffice 可调用（每次导出都用独立配置目录，这里只确认环境可用）。</summary>
    public async Task WarmupAsync(CancellationToken ct = default)
    {
        try
        {
            var (ok, msg) = await TestAsync(ct);
            if (ok)
                _log.LogInformation("LibreOffice 预热完成：{Msg}", msg);
            else
                _log.LogWarning("LibreOffice 预热未成功：{Msg}", msg);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "LibreOffice 预热异常");
        }
    }

    public string? ResolvedPath()
    {
        var configured = (_options.CurrentValue.SofficePath ?? "").Trim().Trim('"');
        // Windows 上 soffice.exe 是 GUI 启动器，重定向 stdout 时经常不退出导致超时；CLI 应用 soffice.com。
        var preferred = PreferConsoleLauncher(configured);
        if (preferred.Length > 0 && File.Exists(preferred))
            return preferred;

        var fallbackCom = @"C:\Program Files\LibreOffice\program\soffice.com";
        if (File.Exists(fallbackCom))
            return fallbackCom;

        var fallbackExe = @"C:\Program Files\LibreOffice\program\soffice.exe";
        if (File.Exists(fallbackExe))
            return fallbackExe;

        return preferred.Length > 0 ? preferred : fallbackCom;
    }

    /// <summary>
    /// 配置若指向 soffice.exe，优先改用同目录 soffice.com（控制台版，适合 Process 调用）。
    /// </summary>
    private static string PreferConsoleLauncher(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        if (!path.EndsWith("soffice.exe", StringComparison.OrdinalIgnoreCase))
            return path;

        var com = Path.Combine(Path.GetDirectoryName(path) ?? "", "soffice.com");
        return File.Exists(com) ? com : path;
    }

    public async Task<(bool Ok, string Message)> TestAsync(CancellationToken ct = default)
    {
        var exe = ResolvedPath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return (false, "未找到 soffice：" + (exe ?? "(空路径)"));

        try
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(15, _options.CurrentValue.TimeoutSeconds));
            var (code, output) = await RunAsync(exe, "--headless --nologo --nofirststartwizard --norestore --version", timeout, ct);
            var line = FirstLine(output);
            if (code == 0 && line.Length > 0)
                return (true, "已连接 " + line);
            if (code == 0)
                return (true, "已连接，soffice 可运行：" + exe);
            return (false, $"调用失败 (exit {code}) {(line.Length > 0 ? line : exe)}");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "LibreOffice 连接测试失败");
            return (false, "调用异常：" + ex.Message);
        }
    }

    public async Task<byte[]> ConvertXlsxToPdfAsync(byte[] xlsx, CancellationToken ct = default)
    {
        var exe = ResolvedPath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new InvalidOperationException("未找到 soffice：" + (exe ?? "(空路径)"));
        if (xlsx is null || xlsx.Length == 0)
            throw new InvalidOperationException("没有可转换的 Excel 内容");

        var timeout = TimeSpan.FromSeconds(Math.Max(60, _options.CurrentValue.TimeoutSeconds));
        var (work, pdfPath) = await ConvertToPdfFileAsync(exe, xlsx, timeout, ct);
        try
        {
            // 本地运行（Development）：soffice 就在本机，产出直接返回，不走 3.246 的解密服务
            // （解密服务只认它自己机器上的路径，看不到本机临时目录，会报「文件不存在」）
            if (_env.IsDevelopment())
            {
                _log.LogInformation("本地运行，直接返回 LibreOffice 生成的 PDF（跳过解密）：{Path}", pdfPath);
                return await File.ReadAllBytesAsync(pdfPath, ct);
            }

            return await _fileOp.ReadDecryptedPdfAsync(pdfPath, _log, ct);
        }
        finally
        {
            TryDeleteDir(work);
        }
    }

    /// <summary>
    /// 调 soffice 把 xlsx 转成 PDF，返回 (工作目录, PDF 路径)；调用方负责删工作目录。
    /// 转换失败（含 soffice 崩溃）会换一份新的工作目录和配置目录重试一次。
    /// </summary>
    private async Task<(string Work, string PdfPath)> ConvertToPdfFileAsync(
        string exe, byte[] xlsx, TimeSpan timeout, CancellationToken ct)
    {
        var failures = new List<string>();
        for (var attempt = 1; ; attempt++)
        {
            var work = Path.Combine(Path.GetTempPath(), "zyqd-lo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var xlsxPath = Path.Combine(work, "pi.xlsx");
            string? error;
            try
            {
                await File.WriteAllBytesAsync(xlsxPath, xlsx, ct);
                var args =
                    "--headless --nologo --nofirststartwizard --norestore --nolockcheck " +
                    "--convert-to pdf:calc_pdf_Export " +
                    $"--outdir \"{work}\" \"{xlsxPath}\"";
                var (code, output) = await RunAsync(exe, args, timeout, ct, work, waitPdfDir: work);
                var pdfPath = Directory.GetFiles(work, "*.pdf").FirstOrDefault();
                if (pdfPath is not null && new FileInfo(pdfPath).Length > 0)
                {
                    if (attempt > 1)
                        _log.LogWarning("LibreOffice 第 {Attempt} 次转换成功（首次失败：{First}）", attempt, failures[0]);
                    return (work, pdfPath);
                }

                error = $"LibreOffice 未生成 PDF (exit {code} / 0x{code:X8}) {FirstLine(output)}".Trim();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDeleteDir(work);
                throw;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            failures.Add(error);
            _log.LogWarning("LibreOffice 转换失败（第 {Attempt} 次，独立配置目录）：{Error}", attempt, error);
            TryDeleteDir(work);
            if (attempt >= 2)
                throw new InvalidOperationException(
                    failures[0] == failures[1] ? failures[1] : failures[0] + " ；重试仍失败：" + failures[1]);
            await Task.Delay(300, ct);
        }
    }

    private async Task<(int ExitCode, string Output)> RunAsync(
        string exe,
        string extraArgs,
        TimeSpan timeout,
        CancellationToken ct,
        string? workDir = null,
        string? waitPdfDir = null)
    {
        await Gate.WaitAsync(ct);
        // 每次调用都用独立的 UserInstallation 配置目录：
        // 固定共享的 profile 一旦被强杀/多实例并发写坏，之后所有转换都会让 soffice 直接崩溃
        //（进程退出码 0xC0000409），且报错里拿不到任何输出，非常难查；独立目录成本仅多约 0.2 秒。
        var profileDir = Path.Combine(Path.GetTempPath(), "zyqd-lo-prof-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(profileDir);
            var profileUri = new Uri(profileDir + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
            var flags = extraArgs.Contains("--nolockcheck", StringComparison.OrdinalIgnoreCase)
                ? extraArgs
                : "--nolockcheck " + extraArgs;
            var args = $"\"-env:UserInstallation={profileUri}\" {flags}";
            using var proc = new Process();
            proc.StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = workDir is { Length: > 0 } ? workDir : Path.GetDirectoryName(exe) ?? "",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            var sb = new StringBuilder();
            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null) sb.AppendLine(e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null) sb.AppendLine(e.Data);
            };

            _log.LogInformation("LibreOffice 启动 {Exe} {Args}", exe, flags);
            if (!proc.Start())
                throw new InvalidOperationException("无法启动 soffice：" + exe);

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            try
            {
                if (waitPdfDir is { Length: > 0 })
                    await WaitUntilPdfReadyAsync(waitPdfDir, proc, timeoutCts.Token);
                else
                    await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                TryKill(proc);
                throw new TimeoutException($"LibreOffice 超时（{timeout.TotalSeconds:0} 秒）");
            }

            if (!proc.HasExited)
            {
                try { await proc.WaitForExitAsync(timeoutCts.Token); }
                catch (OperationCanceledException)
                {
                    TryKill(proc);
                }
            }

            return (proc.HasExited ? proc.ExitCode : -1, sb.ToString());
        }
        finally
        {
            TryDeleteDir(profileDir);
            Gate.Release();
        }
    }

    private static async Task WaitUntilPdfReadyAsync(string dir, Process proc, CancellationToken ct)
    {
        long lastSize = -1;
        var stable = 0;
        while (!ct.IsCancellationRequested)
        {
            var pdf = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.pdf").FirstOrDefault() : null;
            if (pdf is not null)
            {
                long len;
                try { len = new FileInfo(pdf).Length; }
                catch { len = 0; }

                if (len > 0 && len == lastSize)
                {
                    stable++;
                    if (stable >= 2)
                        return;
                }
                else
                {
                    stable = 0;
                    lastSize = len;
                }
            }
            else if (proc.HasExited)
            {
                await Task.Delay(300, ct);
                if (Directory.Exists(dir) && Directory.GetFiles(dir, "*.pdf").Length > 0)
                    continue;
                return;
            }

            await Task.Delay(200, ct);
        }
        ct.ThrowIfCancellationRequested();
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var t = line.Trim();
            if (t.Length > 0) return t;
        }
        return text.Trim();
    }

    private static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // ignore
        }
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch
        {
            // 配置目录可能被 soffice 短暂占用
        }
    }
}
