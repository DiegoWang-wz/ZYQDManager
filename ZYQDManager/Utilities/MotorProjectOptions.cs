namespace ZYQDManager.Utilities;

/// <summary>立项单/规格书共用的一个可选项。</summary>
public sealed class MotorProjectOption
{
    public MotorProjectOption(string value, string label, params string[] aliases)
    {
        Value = value;
        Label = label;
        Aliases = aliases;
    }

    /// <summary>入库和导出使用的规范值。</summary>
    public string Value { get; }

    /// <summary>页面上显示的文字。</summary>
    public string Label { get; }

    /// <summary>历史版本里出现过的等价写法。</summary>
    public IReadOnlyList<string> Aliases { get; }
}

/// <summary>
/// 电机立项单、规格书、Excel 导出共用的选项表。
/// 这三处曾经各写一套：编辑页存「蓝牙Bluetooth」，规格书写「Bluetooth」，
/// 导出候选又是「蓝牙」，于是旧数据导出时会在候选末尾多出「☑Bluetooth」。
/// 现在统一从这里取候选，旧值用 Aliases 归一。
/// </summary>
public static class MotorProjectOptions
{
    public static readonly IReadOnlyList<MotorProjectOption> Voltages =
    [
        new("5V", "5V"),
        new("8.4V", "8.4V"),
        new("12V", "12V"),
        new("24V", "24V"),
        new("110V", "110V"),
        new("230V", "230V"),
        new("100-240V", "100-240V")
    ];

    public static readonly MotorProjectOption OtherVoltage =
        new("其它电压", "其它", "其它", "Other", "其它Other");

    public static readonly IReadOnlyList<MotorProjectOption> VoltageChoices = [.. Voltages, OtherVoltage];

    public static readonly IReadOnlyList<MotorProjectOption> RadioFrequencies =
    [
        new("433.92 MHz", "433.92 MHz"),
        new("447.x MHz", "447.x MHz"),
        new("868.x MHz", "868.x MHz")
    ];

    public static readonly MotorProjectOption OtherFrequency =
        new("其它Other", "其它", "其它", "Other", "其它频率");

    public static readonly IReadOnlyList<MotorProjectOption> RadioFrequencyChoices = [.. RadioFrequencies, OtherFrequency];

    public static readonly IReadOnlyList<MotorProjectOption> RadioTechnologies =
    [
        new("None", "None"),
        new("单向Single-way", "单向", "单向 Single-way", "Single-way"),
        new("双向Bi-directional", "双向", "双向 Bi-directional", "Bi-directional")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> Protocols =
    [
        new("捷昌Standard", "捷昌", "Standard", "Standard 标准", "捷昌 Standard"),
        new("客户Customized", "客户", "Customized", "Customized 定制", "客户 Customized"),
        new("其它Other", "其它", "其它", "Other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> Functions =
    [
        new("None", "None"),
        new("RS485", "RS485"),
        new("干触点Dry Contact", "干触点", "Dry Contact", "Dry Contact 干接点", "干接点"),
        new("强电开关Power Switch", "强电开关", "Power Switch", "强电开关 Power Switch"),
        new("其它Other", "其它", "其它", "Others", "Others 其它", "Other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> SmartModules =
    [
        new("None", "None"),
        new("蓝牙Bluetooth", "蓝牙", "蓝牙", "Bluetooth", "蓝牙 Bluetooth"),
        new("WiFi", "WiFi", "WIFI", "Wi-Fi"),
        new("Zigbee", "Zigbee", "ZigBee", "ZigBee 3.0", "Zigbee 3.0"),
        new("Matter", "Matter"),
        new("Matter/Bluetooth", "Matter/Bluetooth"),
        new("其它Other", "其它", "其它", "Other", "其他")
    ];

    /// <summary>立项单编辑页原本没有 None，保留原交互，只从统一词表里去掉这一项。</summary>
    public static readonly IReadOnlyList<MotorProjectOption> SmartModuleChoices =
        SmartModules.Where(o => o.Value != "None").ToArray();

    public static readonly IReadOnlyList<MotorProjectOption> IpLevels =
    [
        new("IP40", "IP40"),
        new("IP44", "IP44"),
        new("IP45", "IP45"),
        new("IP66", "IP66"),
        new("IP67", "IP67"),
        new("IP68", "IP68"),
        new("IP20", "IP20"),
        new("IP69K", "IP69K"),
        new("其它Other", "其它", "其它", "Other", "其它other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> YesNo =
    [
        new("是Yes", "是", "是 Yes", "是", "Yes"),
        new("否No", "否", "否 No", "否", "No")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> CordPlugs =
    [
        new("With Plug 有", "With Plug 有"),
        new("Without Plug 无", "Without Plug 无")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> SurfacePrints =
    [
        new("有 YES", "有 YES", "有Yes"),
        new("无 None", "无 None", "无None", "无")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> InputPowers =
    [
        new("AC110V/60Hz", "AC110V/60Hz", "AC 110V/60Hz"),
        new("AC230V/50Hz", "AC230V/50Hz", "AC 230V/50Hz"),
        new("AC100-240V", "AC100-240V", "AC 100-240V"),
        new("Adapter12V/2A", "12V/2A", "12V/2A适配器Adapter12V/2A", "12V/2A Adapter", "Adapter 12V/2A"),
        new("Adapter12V/3A", "12V/3A", "12V/3A适配器Adapter12V/3A", "12V/3A Adapter", "Adapter 12V/3A"),
        new("Adapter12V/4A", "12V/4A", "12V/4A适配器Adapter12V/4A", "12V/4A Adapter", "Adapter 12V/4A"),
        new("Adapter8.4V/1A", "8.4V/1A", "8.4V/1A适配器Adapter8.4V/1A", "8.4V/1A Adapter", "Adapter 8.4V/1A"),
        new("Adapter24V/1A", "24V/1A", "24V/1A适配器Adapter24V/1A", "24V/1A Adapter", "Adapter 24V/1A"),
        new("Li-onBattery2cell", "2节锂电池", "两节锂电池Li-on Battery 2 cell", "Li-ion Battery 2 cell", "Li-ion Battery 2 cells"),
        new("Li-onBattery3cell", "3节锂电池", "三节锂电池Li-on Battery 3 cell", "Li-ion Battery 3 cell", "Li-ion Battery 3 cells"),
        new("Li-onBattery4cell", "4节锂电池", "四节锂电池Li-on Battery 4 cell", "Li-ion Battery 4 cell", "Li-ion Battery 4 cells"),
        new("其它Other", "其它", "其它", "Other", "其它other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> Applications =
    [
        new("卷帘 Roller shade", "卷帘 Roller shade", "卷帘"),
        new("蜂巢帘 Honeycomb Shade", "蜂巢帘 Honeycomb Shade", "蜂巢帘"),
        new("香格里拉帘 Shangri-la Blinds", "香格里拉帘 Shangri-la Blinds", "香格里拉帘"),
        new("罗马帘 Roman Shade", "罗马帘 Roman Shade", "罗马帘"),
        new("木百叶帘 Wooden Venetian Blinds", "木百叶帘 Wooden Venetian Blinds", "木百叶帘"),
        new("斑马帘 Zebra Shade", "斑马帘 Zebra Shade", "斑马帘"),
        new("遮阳篷 Ceiling Blinds", "遮阳篷 Ceiling Blinds", "遮阳篷"),
        new("铝百叶帘 Aluminum Venetian Blinds", "铝百叶帘 Aluminum Venetian Blinds", "铝百叶帘"),
        new("投影屏 Projection screen", "投影屏 Projection screen", "投影屏"),
        new("开合帘 Curtain", "开合帘 Curtain", "开合帘")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> UsageEnvs =
    [
        new("室内 Indoor", "室内 Indoor", "室内Indoor", "室内"),
        new("室外 Outdoor", "室外 Outdoor", "室外Outdoor", "室外"),
        new("特殊环境 Special", "特殊环境 Special", "特殊环境Special environment", "特殊环境", "特殊")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> ChargePorts =
    [
        new("None", "无", "无"),
        new("Type-C", "TypeC", "TypeC"),
        new("Micro-USB", "MicroUSB", "MicroUSB"),
        new("JST Plug", "JST Plug"),
        new("其它Other", "其它", "其它", "Other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> BatteryTypes =
    [
        new("锂电池 Li-ion", "锂电池 Li-ion"),
        new("镍氢电池 Ni-MH", "镍氢电池 Ni-MH"),
        new("其它 Other", "其它", "其它", "其它Other", "Other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> CordCerts =
    [
        new("UL", "UL"),
        new("VDE", "VDE"),
        new("CCC", "CCC")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> CordColors =
    [
        new("Black", "Black"),
        new("White", "White"),
        new("Grey", "Grey"),
        new("Others", "Others", "其它", "其它Other", "Other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> CordTypes =
    [
        new("2-core wire", "2芯", "2-core wire"),
        new("3-core wire", "3芯", "3-core wire"),
        new("4-core wire", "4芯", "4-core wire"),
        new("5-core wire", "5芯", "5-core wire"),
        new("其它Other", "其它", "其它", "Others", "Other")
    ];

    public static readonly IReadOnlyList<MotorProjectOption> Certifications =
    [
        new("CE", "CE"),
        new("UL", "UL"),
        new("KC", "KC"),
        new("FCC", "FCC"),
        new("其它 Other", "其它", "其它", "其它Other", "Other")
    ];

    public static string[] Values(IReadOnlyList<MotorProjectOption> options)
        => options.Select(o => o.Value).ToArray();

    /// <summary>Excel 空白候选格里要画出来的整排选项。</summary>
    public static string CandidateText(IReadOnlyList<MotorProjectOption> options)
        => string.Join("|", options.Select(o => o.Value));

    /// <summary>一个保存值是否等价于某个共享选项（忽略空格、大小写和历史别名）。</summary>
    public static bool Same(string? value, MotorProjectOption option)
    {
        var key = Key(value);
        if (key.Length == 0) return false;
        return key == Key(option.Value) || option.Aliases.Any(a => Key(a) == key);
    }

    /// <summary>把单个保存值归一到本组选项的规范值；不认识的自由填写原样保留。</summary>
    public static string Canonical(string? value, IReadOnlyList<MotorProjectOption> options)
    {
        var text = value?.Trim() ?? "";
        foreach (var option in options)
        {
            if (Same(text, option)) return option.Value;
        }
        return text;
    }

    /// <summary>逗号分隔的多选值逐项归一，供 Excel 勾选匹配使用。</summary>
    public static string? NormalizeList(string? value, IReadOnlyList<MotorProjectOption> options)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var normalized = new List<string>();
        foreach (var part in value.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var item = Canonical(part, options);
            if (item.Length == 0) continue;
            var key = Key(item);
            if (!normalized.Any(x => Key(x) == key)) normalized.Add(item);
        }

        return normalized.Count == 0 ? null : string.Join(",", normalized);
    }

    private static string Key(string? value)
        => new string((value ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
}
