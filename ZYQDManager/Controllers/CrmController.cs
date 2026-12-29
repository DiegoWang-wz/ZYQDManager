using Microsoft.AspNetCore.Mvc;
using ZYQDManager.Services;

namespace ZYQDManager.Controllers;

/// <summary>
/// CRM 客户资料查询接口。
/// GET /api/Crm/CustomerProfile?clientNo=10006663
/// </summary>
[ApiController]
[Route("api/[controller]/[action]")]
public class CrmController : ControllerBase
{
    private readonly CrmCustomerService _crm;

    public CrmController(CrmCustomerService crm)
    {
        _crm = crm;
    }

    /// <summary>整合查询客户资料：付款方 + 收货地址 + 折扣乘数 + 付款类型（new_ord_payment.new_code）。</summary>
    [HttpGet]
    public async Task<IActionResult> CustomerProfile(string? clientNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientNo))
            return BadRequest(new { ok = false, msg = "请传入 clientNo" });
        try
        {
            var profile = await _crm.GetCustomerProfileAsync(clientNo, ct);
            return Ok(new { ok = true, clientNo, data = profile });
        }
        catch (Exception ex)
        {
            return BadRequest(new { ok = false, msg = ex.Message });
        }
    }
}
