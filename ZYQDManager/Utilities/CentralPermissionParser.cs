using System.Text.Json;
using ZYQDManager.DataDtos;

namespace ZYQDManager.Utilities;

/// <summary>
/// 解析 JcCommonApi 返回的单个系统权限块（Role / Enabled / Controls）。
/// 账号密码登录和 IAM 单点登录共用同一套解析规则。
/// </summary>
public static class CentralPermissionParser
{
    public static (string? Role, Dictionary<string, ControlPermissionApiDto> Controls) Parse(JsonElement permissions)
    {
        var controls = new Dictionary<string, ControlPermissionApiDto>(StringComparer.OrdinalIgnoreCase);
        if (permissions.ValueKind != JsonValueKind.Object)
            return (null, controls);

        string role = "operator";
        var enabled = true; // 旧数据无 Enabled 字段视为已启用
        foreach (var p in permissions.EnumerateObject())
        {
            if (p.Name.Equals("Role", StringComparison.OrdinalIgnoreCase)
                && p.Value.ValueKind == JsonValueKind.String)
            {
                var r = (p.Value.GetString() ?? "").Trim();
                role = string.IsNullOrEmpty(r) ? "operator" : r;
            }
            else if (p.Name.Equals("Enabled", StringComparison.OrdinalIgnoreCase)
                     && (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False))
            {
                enabled = p.Value.GetBoolean();
            }
            else if (p.Name.Equals("Controls", StringComparison.OrdinalIgnoreCase)
                     && p.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var c in p.Value.EnumerateObject())
                {
                    var key = CentralApiOptions.NormalizeControlKey(c.Name);
                    if (key.Length == 0) continue;
                    var visible = false;
                    var disabled = false;
                    if (c.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var f in c.Value.EnumerateObject())
                        {
                            if (f.Name.Equals("visible", StringComparison.OrdinalIgnoreCase)
                                && (f.Value.ValueKind is JsonValueKind.True or JsonValueKind.False))
                                visible = f.Value.GetBoolean();
                            else if (f.Name.Equals("disabled", StringComparison.OrdinalIgnoreCase)
                                     && (f.Value.ValueKind is JsonValueKind.True or JsonValueKind.False))
                                disabled = f.Value.GetBoolean();
                        }
                    }

                    controls[key] = new ControlPermissionApiDto { Visible = visible, Disabled = disabled };
                }
            }
        }

        if (!enabled)
            return (null, controls);

        return (role, controls);
    }
}
