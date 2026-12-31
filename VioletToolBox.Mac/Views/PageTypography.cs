using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 页面级排版配置：字号与字重由页面统一定义，页面内控件只通过语义样式类继承，
/// 不再在单个控件上散落硬编码 FontSize / FontWeight。
/// </summary>
public sealed record PageFontSpec(
    double BaseSize, FontWeight BaseWeight,
    double CardTitleSize, FontWeight CardTitleWeight,
    double CaptionSize, double DialogSize, double EmphasisSize, FontWeight EmphasisWeight)
{
    public static readonly PageFontSpec Default = new(
        13.5, FontWeight.Normal,
        16, FontWeight.SemiBold,
        12.5, 14.5, 14.5, FontWeight.SemiBold);

    /// <summary>按页面键返回该页面的字号与字重；新增页面差异只需在此集中配置。</summary>
    public static PageFontSpec ForPage(string pageKey) => pageKey switch
    {
        "主页" or "关于" => Default with { BaseSize = 14, CardTitleSize = 17 },
        "EDL刷写" or "离线镜像处理" => Default with { BaseSize = 13, CaptionSize = 12 },
        _ => Default
    };
}

public static class PageTypography
{
    /// <summary>将页面级字号/字重应用到页面根容器，并生成该页面专属的层级样式。</summary>
    public static void Apply(Control pageRoot, PageFontSpec spec)
    {
        if (!pageRoot.Classes.Contains("page")) pageRoot.Classes.Add("page");
        pageRoot.SetValue(TextBlock.FontSizeProperty, spec.BaseSize);
        pageRoot.SetValue(TextBlock.FontWeightProperty, spec.BaseWeight);

        pageRoot.Styles.Clear();
        AddClassStyle(pageRoot, "page-card-title", spec.CardTitleSize, spec.CardTitleWeight);
        AddClassStyle(pageRoot, "page-caption", spec.CaptionSize, spec.BaseWeight);
        AddClassStyle(pageRoot, "page-dialog", spec.DialogSize, spec.BaseWeight);
        AddClassStyle(pageRoot, "page-emphasis", spec.EmphasisSize, spec.EmphasisWeight);
    }

    private static void AddClassStyle(Control pageRoot, string className, double size, FontWeight weight)
    {
        var style = new Style(s => s.Class(className));
        style.Setters.Add(new Setter(TextBlock.FontSizeProperty, size));
        style.Setters.Add(new Setter(TextBlock.FontWeightProperty, weight));
        pageRoot.Styles.Add(style);
    }

    public static string SelfTest()
    {
        var home = PageFontSpec.ForPage("主页");
        var edl = PageFontSpec.ForPage("EDL刷写");
        var normal = PageFontSpec.ForPage("基本刷入");
        if (home.BaseSize != 14 || home.CardTitleSize != 17 ||
            edl.BaseSize != 13 || edl.CaptionSize != 12 ||
            normal.BaseSize != 13.5 || normal.CardTitleWeight != FontWeight.SemiBold)
            throw new InvalidOperationException("页面级排版配置自测失败");

        var root = new StackPanel();
        Apply(root, home);
        if (!root.Classes.Contains("page") ||
            Math.Abs(root.GetValue(TextBlock.FontSizeProperty) - 14) > 0.01 ||
            root.Styles.Count != 4)
            throw new InvalidOperationException("页面级样式应用自测失败");
        return "页面级排版自测通过：字号/字重按页面统一定义（正文/卡片标题/辅助/对话框/强调）";
    }
}
