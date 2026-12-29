using Microsoft.Data.SqlClient;
using ZYQDManager.DataDtos;

namespace ZYQDManager.Services;

public class CrmCustomerService
{
    private readonly string _conn;
    private readonly ILogger<CrmCustomerService> _logger;

    public CrmCustomerService(IConfiguration config, ILogger<CrmCustomerService> logger)
    {
        _conn = config.GetConnectionString("CRM_MSCRM") ?? "";
        _logger = logger;
    }

    /// <summary>CRM 价格组折扣乘数；查不到或异常返回 1。</summary>
    public async Task<double> GetClientPercentAsync(string? clientNo, CancellationToken ct = default)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        if (clientNo.Length == 0)
            return 1;
        EnsureConn();

        const string sql = """
            SELECT TOP(1) b.new_pricegroup
            FROM dbo.Account AS a
            LEFT JOIN dbo.new_accountorganization AS b
                ON b.new_account_id = a.accountid
               AND b.new_Deliveryfactory = 2001
            WHERE b.new_pricegroup IS NOT NULL
              AND a.AccountNumber = @ClientNo
            """;

        try
        {
            await using var conn = new SqlConnection(_conn);
            await conn.OpenAsync(ct);
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@ClientNo", clientNo);
            var raw = await cmd.ExecuteScalarAsync(ct);
            var group = raw?.ToString();
            var percent = CotractPiTypes.MapCrmPriceGroup(group);
            return percent <= 0 ? 1 : percent;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CRM GetClientPercent failed, ClientNo={ClientNo}", clientNo);
            return 1;
        }
    }

    public async Task<CrmClientDto?> GetBillToAsync(string? clientNo, CancellationToken ct = default)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        if (clientNo.Length == 0)
            return null;
        EnsureConn();

        const string sql = """
            SELECT TOP(1)
                AccountNumber AS ClientNo,
                new_address AS Address,
                Name AS ClientName,
                b.new_enname AS Country,
                ISNULL(a.telephone1, a.new_telephone) AS Tel,
                c.FullName,
                a.EMailAddress1,
                new_shortname
            FROM dbo.Account AS a
            LEFT JOIN dbo.new_country AS b ON new_country_idName = new_name
            LEFT JOIN dbo.contact AS c ON c.AccountId = a.AccountId
            WHERE a.AccountNumber = @ClientNo
            """;

        try
        {
            await using var conn = new SqlConnection(_conn);
            await conn.OpenAsync(ct);
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@ClientNo", clientNo);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return null;
            return ReadBill(reader, clientNo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CRM GetBillTo failed, ClientNo={ClientNo}", clientNo);
            throw new InvalidOperationException("读取 CRM 付款方失败：" + ex.Message, ex);
        }
    }

    public async Task<List<CrmClientDto>> GetShipToAsync(string? clientNo, CancellationToken ct = default)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        var list = new List<CrmClientDto>();
        if (clientNo.Length == 0)
            return list;
        EnsureConn();

        const string sql = """
            SELECT
                b.new_name AS ClientNo,
                b.new_address AS Address,
                b.new_Delivery AS ClientName,
                ISNULL(b.new_province_idName, '') + ISNULL(b.new_cityname, '') AS Country,
                b.new_contactphone AS Tel,
                b.new_contact AS FullName
            FROM dbo.Account AS a
            LEFT JOIN dbo.new_address AS b ON a.AccountId = b.new_account_id
            WHERE a.AccountNumber = @ClientNo
            """;

        try
        {
            await using var conn = new SqlConnection(_conn);
            await conn.OpenAsync(ct);
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@ClientNo", clientNo);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = ReadShip(reader);
                if (string.IsNullOrWhiteSpace(row.ClientNo) && string.IsNullOrWhiteSpace(row.ClientName))
                    continue;
                list.Add(row);
            }
            return list;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CRM GetShipTo failed, ClientNo={ClientNo}", clientNo);
            throw new InvalidOperationException("读取 CRM 送达方失败：" + ex.Message, ex);
        }
    }

    /// <summary>
    /// 整合查询：一次打开 CRM 连接、一条批次返回 4 个结果集：
    /// 1) 付款方（售达方）资料  2) 收货地址列表  3) 价格组（2001 工厂）  4) 付款类型（new_ord_payment.new_code）。
    /// 原有 GetBillToAsync / GetShipToAsync / GetClientPercentAsync 保持不变，供旧调用继续使用。
    /// </summary>
    public async Task<CrmCustomerProfileDto> GetCustomerProfileAsync(string? clientNo, CancellationToken ct = default)
    {
        clientNo = CotractPiTypes.NormalizeClientNo(clientNo);
        var profile = new CrmCustomerProfileDto();
        if (clientNo.Length == 0)
            return profile;
        EnsureConn();

        const string sql = """
            -- 1) 付款方（售达方）
            SELECT TOP(1)
                AccountNumber AS ClientNo,
                a.new_address AS Address,
                a.Name AS ClientName,
                cn.new_enname AS Country,
                ISNULL(a.telephone1, a.new_telephone) AS Tel,
                c.FullName,
                a.EMailAddress1,
                a.new_shortname
            FROM dbo.Account AS a
            LEFT JOIN dbo.new_country AS cn ON a.new_country_idName = cn.new_name
            LEFT JOIN dbo.contact AS c ON c.AccountId = a.AccountId
            WHERE a.AccountNumber = @ClientNo;

            -- 2) 收货地址（送达方）
            SELECT
                b.new_name AS ClientNo,
                b.new_address AS Address,
                b.new_Delivery AS ClientName,
                ISNULL(b.new_province_idName, '') + ISNULL(b.new_cityname, '') AS Country,
                b.new_contactphone AS Tel,
                b.new_contact AS FullName
            FROM dbo.Account AS a
            LEFT JOIN dbo.new_address AS b ON a.AccountId = b.new_account_id
            WHERE a.AccountNumber = @ClientNo;

            -- 3) 价格组（2001 工厂，与 GetClientPercentAsync 口径一致）
            SELECT TOP(1) o.new_pricegroup AS PriceGroup
            FROM dbo.Account AS a
            LEFT JOIN dbo.new_accountorganization AS o
                ON o.new_account_id = a.accountid
               AND o.new_Deliveryfactory = 2001
            WHERE o.new_pricegroup IS NOT NULL
              AND a.AccountNumber = @ClientNo;

            -- 4) 付款类型：优先 2001 工厂；没有时取最近修改的一条有付款条件的组织行
            SELECT TOP(1)
                o.new_Deliveryfactory AS DeliveryFactory,
                o.new_paymentconditionidName AS PaymentConditionName,
                p.new_code AS PaymentType,
                p.new_name AS PaymentTypeCode
            FROM dbo.Account a
            JOIN dbo.new_accountorganization o ON o.new_account_id = a.accountid
            LEFT JOIN dbo.new_ord_payment p ON p.new_ord_paymentId = o.new_paymentconditionid
            WHERE a.AccountNumber = @ClientNo
              AND o.new_paymentconditionid IS NOT NULL
            ORDER BY CASE WHEN o.new_Deliveryfactory = 2001 THEN 0 ELSE 1 END, o.ModifiedOn DESC;
            """;

        try
        {
            await using var conn = new SqlConnection(_conn);
            await conn.OpenAsync(ct);
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@ClientNo", clientNo);
            await using var reader = await cmd.ExecuteReaderAsync(ct);

            // 1) 付款方
            if (await reader.ReadAsync(ct))
                profile.BillTo = ReadBill(reader, clientNo);

            // 2) 收货地址
            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var row = ReadShip(reader);
                    if (string.IsNullOrWhiteSpace(row.ClientNo) && string.IsNullOrWhiteSpace(row.ClientName))
                        continue;
                    profile.ShipTo.Add(row);
                }
            }

            // 3) 价格组
            if (await reader.NextResultAsync(ct) && await reader.ReadAsync(ct))
            {
                profile.PriceGroup = Str(reader, "PriceGroup");
                var percent = CotractPiTypes.MapCrmPriceGroup(profile.PriceGroup);
                profile.Percent = percent <= 0 ? 1 : percent;
            }

            // 4) 付款类型
            if (await reader.NextResultAsync(ct) && await reader.ReadAsync(ct))
            {
                profile.PaymentConditionName = Str(reader, "PaymentConditionName");
                profile.PaymentType = Str(reader, "PaymentType");
                profile.PaymentTypeCode = Str(reader, "PaymentTypeCode");
                profile.NewCode = profile.PaymentType;
                profile.NewName = profile.PaymentTypeCode;
                var factory = Str(reader, "DeliveryFactory");
                if (int.TryParse(factory, out var f))
                    profile.PaymentDeliveryFactory = f;
            }

            return profile;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CRM GetCustomerProfile failed, ClientNo={ClientNo}", clientNo);
            throw new InvalidOperationException("读取 CRM 客户资料失败：" + ex.Message, ex);
        }
    }

    private void EnsureConn()
    {
        if (string.IsNullOrWhiteSpace(_conn))
            throw new InvalidOperationException("未配置 ConnectionStrings:CRM_MSCRM");
    }

    private static CrmClientDto ReadBill(SqlDataReader reader, string clientNo)
    {
        return new CrmClientDto
        {
            ClientNo = Str(reader, "ClientNo") ?? clientNo,
            Address = Str(reader, "Address"),
            ClientName = Str(reader, "ClientName"),
            Country = Str(reader, "Country"),
            Tel = Str(reader, "Tel"),
            FullName = Str(reader, "FullName"),
            Mail = Str(reader, "EMailAddress1"),
            ShortName = Str(reader, "new_shortname")
        };
    }

    private static CrmClientDto ReadShip(SqlDataReader reader)
    {
        var country = Str(reader, "Country") ?? "";
        if (country.Contains('/'))
        {
            var parts = country.Split('/', StringSplitOptions.RemoveEmptyEntries);
            country = parts.Length > 1 ? parts[1] : parts[0];
        }

        return new CrmClientDto
        {
            ClientNo = Str(reader, "ClientNo"),
            Address = Str(reader, "Address"),
            ClientName = Str(reader, "ClientName"),
            Country = country,
            Tel = Str(reader, "Tel"),
            FullName = Str(reader, "FullName")
        };
    }

    private static string? Str(SqlDataReader reader, string name)
    {
        try
        {
            var i = reader.GetOrdinal(name);
            if (reader.IsDBNull(i)) return null;
            var v = reader.GetValue(i)?.ToString()?.Trim();
            return string.IsNullOrEmpty(v) ? null : v;
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
