using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>主题模式：亮色（暖米色晨光）/ 暗色（原深色）/ 跟随系统。</summary>
public enum ThemeMode
{
    Light,
    Dark,
    System
}

/// <summary>
/// 全局主题管理：亮色沿用当前暖米色浅色调色板，暗色还原最初深色配色；
/// 面板代码统一写亮色色值到 <see cref="Brush"/>，暗色时按映射表换回原色。
/// 偏好持久化到 ~/.daylily-toolbox/theme。
/// </summary>
public static class AppTheme
{
    private static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".daylily-toolbox", "theme");

    private static ThemeMode _mode = ThemeMode.System;
    private static bool _isDark;
    private static bool _applying;
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ThemeMode Mode => _mode;
    public static bool IsDark => _isDark;
    public static bool IsApplying => _applying;
    public static event Action? Changed;

    /// <summary>亮色色值 → 暗色（原深色主题）色值。</summary>
    private static readonly Dictionary<string, string> LightToDark = new(StringComparer.OrdinalIgnoreCase)
    {
        // 面板语义色
        ["#A96A2B"] = "#FFC266",   // 强调/标题
        ["#6B5844"] = "#A8B2C6",   // 次级文字
        ["#473828"] = "#B8F0D4",   // 日志文字
        ["#D9FCF6EA"] = "#1C2130", // 卡片底
        ["#FBF6EC"] = "#1B1F2A",   // 对话框/日志窗口底
        ["#F5EBD9"] = "#0E1118",   // 日志底
        ["#87725C"] = "#8A93A8",   // 弱化文字
        ["#F7EFE1"] = "#1B2030",   // 表格行底
        ["#EFE2CE"] = "#1B1F2A",   // 次级按钮底
        ["#54432F"] = "#B8C4D9",   // 主页信息文字
        ["#C98F4E"] = "#4C3A78",   // 激活标签底
        ["#EADCC6"] = "#252B3B",   // 闲置标签底
        ["#3B2D1F"] = "#E6EAF2",   // 主文字
        ["#2E8B57"] = "#6FE3B0",   // 成功/已连接
        ["#9A8874"] = "#808080",   // Gray 替身
        ["#B8641F"] = "#FFA500",   // Orange 替身
        // PageDecor
        ["#D9FCF7EE"] = "#151A24", // 面板底
        ["#8B7660"] = "#7F8AA3",   // 卡片说明
        ["#4DB59570"] = "#40FFFFFF", // 卡片线
        ["#33AA8B66"] = "#2EFFFFFF", // 内部分隔线
        ["#40BCA07C"] = "#2EFFFFFF", // 输入框/表格线
        // 导航与窗口
        ["#57432F"] = "#CDD6E6",
        ["#9A7B54"] = "#9AA5BC"
    };

    /// <summary>亮色主题下各语义色（用于 XAML/全局控件样式资源）。</summary>
    private static readonly Dictionary<string, string> LightPalette = new(StringComparer.Ordinal)
    {
        ["WindowBg"] = "#F4EADA", ["TextPrimary"] = "#3B2D1F",
        ["NavHoverBg"] = "#F0E1C8", ["NavSelectedBg"] = "#E7D2AF",
        ["OverlayBrush"] = "#70F9F2E5",
        ["SidebarBg"] = "#E0F7EEDF", ["SidebarBorder"] = "#33A98D6B",
        ["BrandFg"] = "#A96A2B", ["BrandSubFg"] = "#87725C",
        ["NavTopFg"] = "#3B2D1F", ["NavGroupFg"] = "#A96A2B", ["NavGroupIconFg"] = "#A96A2B",
        ["NavIconFg"] = "#A96A2B", ["NavSubFg"] = "#57432F", ["NavSubIconFg"] = "#9A7B54",
        ["NavGuideLine"] = "#59B79A76",
        ["HeaderBg"] = "#CCFCF6EB", ["HeaderBorder"] = "#40A98D6B",
        ["PageSubtitleFg"] = "#87725C",
        ["StatusBg"] = "#E6F2E7D4", ["StatusBorder"] = "#40A98D6B",
        ["StatusTextFg"] = "#87725C", ["StatusOkFg"] = "#2E8B57",
        ["StatusBtnFg"] = "#6B5844", ["StatusLangFg"] = "#A96A2B",
        ["CtlButtonBg"] = "#F3E6D2", ["CtlButtonFg"] = "#4A3826", ["CtlButtonBorder"] = "#D2BB9B",
        ["CtlButtonHoverBg"] = "#EEDDC4", ["CtlButtonHoverBorder"] = "#C9AE87",
        ["CtlButtonPressedBg"] = "#E4D0B2", ["CtlButtonDisBg"] = "#EFE5D4", ["CtlButtonDisFg"] = "#A89883",
        ["CtlInputBg"] = "#FFFDF7", ["CtlInputFg"] = "#3E3021", ["CtlInputBorder"] = "#D8C5A8",
        ["CtlSelection"] = "#E0B77F", ["CtlCaret"] = "#6B4A24",
        ["CtlComboBg"] = "#FFFDF7", ["CtlComboFg"] = "#3E3021", ["CtlComboBorder"] = "#D8C5A8",
        ["CtlComboItemHover"] = "#F1E2C9", ["CtlComboItemSel"] = "#E7D2AF",
        ["CtlTabFg"] = "#6B5844", ["CtlTabSelFg"] = "#A96A2B", ["CtlCheckFg"] = "#4A3826",
        ["CtlGridBg"] = "#FDF8EF", ["CtlGridFg"] = "#3E3021",
        ["CtlGridRowBg"] = "#F7EFE1", ["CtlGridLine"] = "#3BB5A07F",
        ["AccentColor"] = "#A96A2B", ["AccentDark1"] = "#955C24", ["AccentDark2"] = "#7F4E1E",
        ["AccentDark3"] = "#6A4018", ["AccentLight1"] = "#BC7C3C", ["AccentLight2"] = "#CE9052",
        ["AccentLight3"] = "#DFA76E"
    };

    /// <summary>暗色主题（还原最初深色版本）的窗口/控件配色。</summary>
    private static readonly Dictionary<string, string> DarkPalette = new(StringComparer.Ordinal)
    {
        ["WindowBg"] = "#14171F", ["TextPrimary"] = "#E6EAF2",
        ["NavHoverBg"] = "#232A3B", ["NavSelectedBg"] = "#2E3750",
        ["OverlayBrush"] = "#FF14171F",
        ["SidebarBg"] = "#1B1F2A", ["SidebarBorder"] = "#26FFFFFF",
        ["BrandFg"] = "#FFB84D", ["BrandSubFg"] = "#8A93A8",
        ["NavTopFg"] = "#E6EAF2", ["NavGroupFg"] = "#FFC266", ["NavGroupIconFg"] = "#FFC266",
        ["NavIconFg"] = "#FFC266", ["NavSubFg"] = "#CDD6E6", ["NavSubIconFg"] = "#9AA5BC",
        ["NavGuideLine"] = "#40FFFFFF",
        ["HeaderBg"] = "#1A1E29", ["HeaderBorder"] = "#66FFFFFF",
        ["PageSubtitleFg"] = "#8A93A8",
        ["StatusBg"] = "#10131A", ["StatusBorder"] = "#66FFFFFF",
        ["StatusTextFg"] = "#8A93A8", ["StatusOkFg"] = "#6FE3B0",
        ["StatusBtnFg"] = "#A8B2C6", ["StatusLangFg"] = "#FFC266",
        ["CtlButtonBg"] = "#2D2D30", ["CtlButtonFg"] = "#FFFFFF", ["CtlButtonBorder"] = "#3F3F46",
        ["CtlButtonHoverBg"] = "#3A3A3F", ["CtlButtonHoverBorder"] = "#4A4A52",
        ["CtlButtonPressedBg"] = "#232326", ["CtlButtonDisBg"] = "#252526", ["CtlButtonDisFg"] = "#7A7A7A",
        ["CtlInputBg"] = "#2B2B2E", ["CtlInputFg"] = "#FFFFFF", ["CtlInputBorder"] = "#3F3F46",
        ["CtlSelection"] = "#0078D4", ["CtlCaret"] = "#FFFFFF",
        ["CtlComboBg"] = "#2D2D30", ["CtlComboFg"] = "#FFFFFF", ["CtlComboBorder"] = "#3F3F46",
        ["CtlComboItemHover"] = "#3A3A3F", ["CtlComboItemSel"] = "#44444A",
        ["CtlTabFg"] = "#C8C8C8", ["CtlTabSelFg"] = "#FFFFFF", ["CtlCheckFg"] = "#FFFFFF",
        ["CtlGridBg"] = "#151A24", ["CtlGridFg"] = "#E6EAF2",
        ["CtlGridRowBg"] = "#1B2030", ["CtlGridLine"] = "#26FFFFFF",
        ["AccentColor"] = "#0078D4", ["AccentDark1"] = "#005A9E", ["AccentDark2"] = "#004275",
        ["AccentDark3"] = "#00335C", ["AccentLight1"] = "#1C8CE8", ["AccentLight2"] = "#4CA3F0",
        ["AccentLight3"] = "#7DBBF7"
    };

    /// <summary>取当前主题画刷：入参写亮色色值，暗色时按映射表换回原深色。</summary>
    public static IBrush Brush(string lightHex)
    {
        var key = (_isDark ? "D:" : "L:") + lightHex;
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var hex = lightHex;
        if (_isDark && LightToDark.TryGetValue(lightHex, out var dark)) hex = dark;
        SolidColorBrush brush;
        try { brush = new SolidColorBrush(Color.Parse(hex)); }
        catch { brush = new SolidColorBrush(Colors.Gray); }
        Cache[key] = brush;
        return brush;
    }

    public static string ModeLabel(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "亮色",
        ThemeMode.Dark => "暗色",
        _ => "跟随系统"
    };

    /// <summary>由 App 启动时调用：读取偏好并应用主题与资源。</summary>
    public static void Initialize(Application app)
    {
        var env = Environment.GetEnvironmentVariable("VIOLET_THEME");
        if (!string.IsNullOrWhiteSpace(env))
        {
            _mode = env.Trim().ToLowerInvariant() switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                _ => ThemeMode.System
            };
        }
        else
        {
            Load();
        }
        Apply(app);
        app.ActualThemeVariantChanged += (_, _) =>
        {
            if (_mode == ThemeMode.System && !_applying) Apply(app);
        };
    }

    public static void SetMode(ThemeMode mode, Application? app = null)
    {
        _mode = mode;
        Save();
        Apply(app ?? Application.Current);
    }

    public static void Apply(Application? app)
    {
        if (app is null) return;
        _applying = true;
        try
        {
            app.RequestedThemeVariant = _mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
            _isDark = _mode switch
            {
                ThemeMode.Dark => true,
                ThemeMode.Light => false,
                _ => DetectSystemDark(app)
            };
            Cache.Clear();
            ApplyResources(app);
        }
        finally
        {
            _applying = false;
        }
        Changed?.Invoke();
        MessageBus.Publish(MessageBus.ThemeChanged, _mode);
    }

    private static bool DetectSystemDark(Application app)
    {
        try
        {
            var variant = app.PlatformSettings?.GetColorValues().ThemeVariant;
            if (variant is not null) return variant == PlatformThemeVariant.Dark;
        }
        catch { /* 平台设置不可用时退回 ActualThemeVariant */ }
        return app.ActualThemeVariant == ThemeVariant.Dark;
    }

    private static void ApplyResources(Application app)
    {
        var palette = _isDark ? DarkPalette : LightPalette;
        foreach (var (key, hex) in palette)
        {
            if (key.StartsWith("Accent", StringComparison.Ordinal))
            {
                app.Resources["SystemAccentColor" + (key == "AccentColor" ? "" : key["Accent".Length..])] =
                    Color.Parse(hex);
            }
            else
            {
                app.Resources[key] = new SolidColorBrush(Color.Parse(hex));
            }
        }
    }

    private static void Load()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return;
            var text = File.ReadAllText(ConfigPath).Trim().ToLowerInvariant();
            _mode = text switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                "system" => ThemeMode.System,
                _ => _mode
            };
        }
        catch { /* 忽略读取失败 */ }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, _mode switch
            {
                ThemeMode.Light => "light",
                ThemeMode.Dark => "dark",
                _ => "system"
            });
        }
        catch { /* 忽略保存失败 */ }
    }

    public static string SelfTest()
    {
        foreach (var (light, dark) in LightToDark)
        {
            _ = Color.Parse(light);
            _ = Color.Parse(dark);
        }
        foreach (var (key, hex) in LightPalette) _ = Color.Parse(hex);
        foreach (var (key, hex) in DarkPalette) _ = Color.Parse(hex);
        if (LightToDark["#A96A2B"] != "#FFC266" || LightToDark["#D9FCF6EA"] != "#1C2130" ||
            LightToDark["#FBF6EC"] != "#1B1F2A")
            throw new InvalidOperationException("主题映射自测失败");
        if (LightPalette.Count != DarkPalette.Count ||
            LightPalette.Keys.Any(k => !DarkPalette.ContainsKey(k)))
            throw new InvalidOperationException("主题调色板键不一致");
        return $"主题自测通过：亮/暗 {LightPalette.Count} 个语义色，{LightToDark.Count} 个面板色映射，支持跟随系统";
    }
}
