using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZYQDManager.Services;

namespace ZYQDManager.Controllers;

/// <summary>
/// 临时：客户别名（重塑编号）导入接口。
/// POST /api/ClientAlias/ImportExcel  form-data: file=xxx.xlsx
/// </summary>
[ApiController]
[Route("api/[controller]/[action]")]
public class ClientAliasController : ControllerBase
{
    private readonly ClientAliasService _service;

    public ClientAliasController(ClientAliasService service)
    {
        _service = service;
    }

    [HttpPost]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IActionResult> ImportExcel(IFormFile file, CancellationToken ct = default)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { ok = false, msg = "请选择文件" });

        // 保存到临时目录
        var tmpPath = Path.GetTempFileName() + ".xlsx";
        try
        {
            using (var fs = System.IO.File.Create(tmpPath))
            {
                await file.CopyToAsync(fs, ct);
            }

            var (ok, skip, error) = await _service.ImportFromExcelAsync(
                tmpPath, "import", ct);

            if (error != null)
                return BadRequest(new { ok = false, msg = error });

            return Ok(new { ok = true, msg = $"导入成功 {ok} 条，跳过 {skip} 条" });
        }
        finally
        {
            try { System.IO.File.Delete(tmpPath); } catch { }
        }
    }
}
