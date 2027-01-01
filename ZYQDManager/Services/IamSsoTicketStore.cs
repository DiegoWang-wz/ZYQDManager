using System.Collections.Concurrent;
using System.Security.Cryptography;
using ZYQDManager.DataDtos;

namespace ZYQDManager.Services;

/// <summary>
/// IAM 回调与 Blazor 登录页之间的一次性票据。
/// 回调接口在服务端完成 IAM 换码、账号校验和 JWT 签发后，把登录态暂存于此，
/// 浏览器跳转到 /sso-login?ticket=... 后由页面取出并写入 localStorage。
/// </summary>
public sealed class IamSsoTicketStore
{
    private static readonly ConcurrentDictionary<string, Entry> Map = new(StringComparer.Ordinal);
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    private readonly ILogger<IamSsoTicketStore> _logger;

    public IamSsoTicketStore(ILogger<IamSsoTicketStore> logger)
    {
        _logger = logger;
    }

    public string Create(StoredCentralAuth auth)
    {
        Cleanup();
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Map[ticket] = new Entry(auth, DateTime.UtcNow.Add(Ttl));
        return ticket;
    }

    public StoredCentralAuth? TryTake(string? ticket)
    {
        Cleanup();
        var key = (ticket ?? "").Trim();
        if (key.Length == 0) return null;
        if (!Map.TryRemove(key, out var entry)) return null;
        if (entry.ExpiresAt <= DateTime.UtcNow)
        {
            _logger.LogWarning("IAM 单点登录票据已过期，empNo={EmpNo}", entry.Auth.EmpNo);
            return null;
        }
        return entry.Auth;
    }

    private static void Cleanup()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in Map)
            if (kv.Value.ExpiresAt <= now)
                Map.TryRemove(kv.Key, out _);
    }

    private sealed record Entry(StoredCentralAuth Auth, DateTime ExpiresAt);
}
