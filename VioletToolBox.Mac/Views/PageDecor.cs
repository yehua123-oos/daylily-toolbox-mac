using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 页面级整洁化体系：每张功能卡片吸收其后的操作控件，卡片内以一条淡白线分隔说明与内容；
/// 日志框统一包成独立面板，页面块间距与线条透明度集中收敛，避免线框套线框与控件散落。
/// </summary>
public static class PageDecor
{
    public const string DividerTag = "page-white-divider";
    public const string CardTag = "page-card";
    public const string CardHeadTag = "page-card-head";
    public const string CardInnerTag = "page-card-inner";
    public const string LogPanelTag = "page-log-panel";

    /// <summary>卡片线条（亮色 30% 暖棕 / 暗色 25% 白）。</summary>
    public static IBrush CardLineBrush => AppTheme.Brush("#4DB59570");

    /// <summary>卡片内部分隔线（亮色 20% 暖棕 / 暗色 18% 白）。</summary>
    public static IBrush DividerBrush => AppTheme.Brush("#33AA8B66");

    /// <summary>输入框 / 表格 / 内部小格的柔和线条。</summary>
    public static IBrush SoftLineBrush => AppTheme.Brush("#40BCA07C");

    /// <summary>卡片与日志面板的统一底色。</summary>
    public static IBrush PanelBackground => AppTheme.Brush("#D9FCF7EE");

    /// <summary>卡片说明文字的淡色。</summary>
    public static IBrush DescBrush => AppTheme.Brush("#8B7660");

    /// <summary>创建一条 1px 白色水平分隔线。</summary>
    public static Border Divider() => new()
    {
        Height = 1,
        Margin = new Thickness(0, 1),
        Background = DividerBrush,
        BorderThickness = new Thickness(0),
        Tag = DividerTag
    };

    /// <summary>在当前页面控件已加入容器后调用：统一下发白边样式、卡片吸收内容、日志成面板。</summary>
    public static void Apply(Control pageRoot)
    {
        // 只替换本模块下发的白线样式，保留 PageTypography 的页面级字体样式
        for (var i = pageRoot.Styles.Count - 1; i >= 0; i--)
        {
            if (pageRoot.Styles[i] is Style style &&
                System.Linq.Enumerable.Any(style.Setters, x => x is Setter setter && setter.Property == Border.BorderBrushProperty))
                pageRoot.Styles.Remove(style);
        }
        AddBorderStyle(pageRoot, s => s.OfType<TextBox>(), SoftLineBrush);
        AddBorderStyle(pageRoot, s => s.OfType<DataGrid>(), SoftLineBrush);

        var panels = new List<StackPanel>();
        CollectMainPanels(pageRoot, panels);
        foreach (var panel in panels) NormalizePanel(panel);
        StyleCardTexts(pageRoot);
    }

    /// <summary>卡片说明统一降级为淡色辅助小字；空说明直接移除，减少页面噪音。</summary>
    private static void StyleCardTexts(Control pageRoot)
    {
        var all = new List<Control>();
        CollectDescendants(pageRoot, all);
        if (pageRoot is TextBlock) all.Add(pageRoot);
        foreach (var c in all)
        {
            if (c is not TextBlock tb || !tb.Classes.Contains("page-card-title")) continue;
            if (tb.Parent is not StackPanel parent) continue;
            var idx = parent.Children.IndexOf(tb);
            if (idx < 0 || idx + 1 >= parent.Children.Count) continue;
            if (parent.Children[idx + 1] is not TextBlock body) continue;
            if (string.IsNullOrWhiteSpace(body.Text))
            {
                parent.Children.Remove(body);
                continue;
            }
            if (!body.Classes.Contains("page-caption")) body.Classes.Add("page-caption");
            body.Foreground = DescBrush;
        }
    }

    private static void NormalizePanel(StackPanel panel)
    {
        if (panel.Tag as string is CardInnerTag or CardHeadTag) return;
        if (panel.Spacing >= 8 && panel.Spacing != 12) panel.Spacing = 12;

        // 卡片吸收其后的操作控件（直到下一张卡片 / Tab / 日志）
        for (var i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is not Border card || card.Tag as string == LogPanelTag || !IsCard(card)) continue;
            if (card.Tag as string == CardTag) continue; // 已吸收过，幂等

            var j = i + 1;
            while (j < panel.Children.Count)
            {
                var next = panel.Children[j];
                if (next is Border nb && (IsCard(nb) || nb.Tag as string == LogPanelTag)) break;
                if (next is TabControl) break;
                if (IsLogBox(next)) break;
                j++;
            }
            if (j == i + 1) continue;
            var absorbed = new List<Control>();
            for (var k = i + 1; k < j; k++) absorbed.Add(panel.Children[k]);
            for (var k = j - 1; k > i; k--) panel.Children.RemoveAt(k);
            AbsorbIntoCard(card, absorbed);
        }

        // 裸日志框统一包成独立面板
        for (var i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is not TextBox tb || !IsLogBox(tb)) continue;
            panel.Children.RemoveAt(i);
            var wrapper = new Border
            {
                Background = PanelBackground,
                BorderBrush = CardLineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Tag = LogPanelTag
            };
            wrapper.Child = tb;
            panel.Children.Insert(i, wrapper);
        }
    }

    private static void AbsorbIntoCard(Border card, List<Control> content)
    {
        if (card.Child is not StackPanel inner) return;
        var oldChildren = new List<Control>(inner.Children);
        inner.Children.Clear();
        var head = new StackPanel { Spacing = 3, Tag = CardHeadTag };
        foreach (var child in oldChildren) head.Children.Add(child);
        inner.Spacing = 10;
        inner.Tag = CardInnerTag;
        inner.Children.Add(head);
        inner.Children.Add(Divider());
        foreach (var c in content) inner.Children.Add(c);
        card.Tag = CardTag;
    }

    private static bool IsCard(Border border)
    {
        if (border.Tag as string == CardTag) return true;
        if (border.Child is not StackPanel sp || sp.Children.Count == 0) return false;
        var first = sp.Children[0];
        if (first is TextBlock t && t.Classes.Contains("page-card-title")) return true;
        if (first is StackPanel head && head.Tag as string == CardHeadTag) return true;
        return false;
    }

    private static bool IsLogBox(Control control)
        => control is TextBox tb && tb.AcceptsReturn && tb.IsReadOnly && tb.Height >= 100;

    private static void AddBorderStyle(Control pageRoot, Func<Selector, Selector> selector, IBrush brush)
    {
        var style = new Style(selector);
        style.Setters.Add(new Setter(Border.BorderBrushProperty, brush));
        style.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1)));
        pageRoot.Styles.Add(style);
    }

    private static void CollectMainPanels(Control root, List<StackPanel> panels)
    {
        var all = new List<Control>();
        CollectDescendants(root, all);
        if (root is StackPanel rp && rp.Orientation == Orientation.Vertical && rp.Children.Count >= 2)
            panels.Add(rp);
        foreach (var c in all)
        {
            if (c is not StackPanel p) continue;
            if (p.Orientation != Orientation.Vertical || p.Children.Count < 2) continue;
            if (p.Spacing < 8) continue; // 卡片标题行等小容器不参与
            if (p.Tag as string is CardInnerTag or CardHeadTag) continue; // 已规范化的卡片内部
            panels.Add(p);
        }
    }

    private static void CollectDescendants(Control control, List<Control> result)
    {
        if (control is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                result.Add(child);
                CollectDescendants(child, result);
            }
        }
        else if (control is ContentControl cc && cc.Content is Control inner)
        {
            result.Add(inner);
            CollectDescendants(inner, result);
        }
        else if (control is ScrollViewer sv && sv.Content is Control svInner)
        {
            result.Add(svInner);
            CollectDescendants(svInner, result);
        }
        else if (control is Decorator dec && dec.Child is Control decChild)
        {
            result.Add(decChild);
            CollectDescendants(decChild, result);
        }
        else if (control is TabControl tc)
        {
            foreach (var item in tc.Items)
            {
                if (item is TabItem ti && ti.Content is Control tabChild)
                {
                    result.Add(tabChild);
                    CollectDescendants(tabChild, result);
                }
            }
        }
    }

    public static string SelfTest()
    {
        var div = Divider();
        if (!ReferenceEquals(div.Background, DividerBrush) || div.Height != 1 || div.Tag as string != DividerTag)
            throw new InvalidOperationException("白色分隔线构造自测失败");

        var card = new Border
        {
            Background = PanelBackground,
            BorderBrush = CardLineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "标题", Classes = { "page-card-title" } },
                    new TextBlock { Text = "说明" }
                }
            }
        };
        var log = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 160 };
        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(card);
        root.Children.Add(new TextBlock { Text = "A" });
        root.Children.Add(new TextBlock { Text = "B" });
        root.Children.Add(log);
        var host = new ContentControl { Content = root };
        var page = new StackPanel();
        page.Children.Add(host);
        PageTypography.Apply(page, PageFontSpec.Default);
        Apply(page);

        var inner = card.Child as StackPanel;
        if (card.Tag as string != CardTag || inner is null || inner.Spacing != 10 ||
            inner.Children.Count != 4 || inner.Children[1] is not Border { Tag: DividerTag })
            throw new InvalidOperationException("卡片吸收内容自测失败");
        if (root.Children.Count != 2 || root.Children[1] is not Border { Tag: LogPanelTag })
            throw new InvalidOperationException("日志独立面板自测失败");
        if (root.Spacing != 12) throw new InvalidOperationException("页面块间距自测失败");
        if (page.Styles.Count != 6) throw new InvalidOperationException("白线与页面级字体样式共存自测失败");
        var head = inner.Children[0] as StackPanel;
        if (head is null || head.Children.Count != 2 || head.Children[1] is not TextBlock desc ||
            !desc.Classes.Contains("page-caption") || !ReferenceEquals(desc.Foreground, DescBrush))
            throw new InvalidOperationException("卡片说明文字淡色小字自测失败");
        var emptyCard = new Border
        {
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "空说明", Classes = { "page-card-title" } },
                    new TextBlock { Text = "" }
                }
            }
        };
        var root2 = new StackPanel { Spacing = 10 };
        root2.Children.Add(emptyCard);
        root2.Children.Add(new TextBlock { Text = "X" });
        var page2 = new StackPanel();
        page2.Children.Add(root2);
        Apply(page2);
        var emptyHead = ((StackPanel)emptyCard.Child!).Children[0] as StackPanel;
        if (emptyHead is null || emptyHead.Children.Count != 1)
            throw new InvalidOperationException("空说明移除自测失败");

        Apply(page);
        if (root.Children.Count != 2 || inner.Children.Count != 4 || page.Styles.Count != 6)
            throw new InvalidOperationException("页面整理幂等自测失败");

        return "页面级整洁化自测通过：卡片吸收控件/内部白线、日志独立面板、样式与间距统一、重复应用幂等";
    }
}
