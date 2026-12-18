using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ZenMonitorWin;

/// <summary>主题与卡片构建（纯代码 WPF，无 XAML 依赖）</summary>
public static class Ui
{
    public static readonly FontFamily Font = new("Segoe UI, Microsoft YaHei UI");
    public static readonly CultureInfo Zh = new("zh-CN");

    public static readonly Brush TextPrimary = Frozen(Color.FromRgb(0x1F, 0x23, 0x29));
    public static readonly Brush TextSecondary = Frozen(Color.FromRgb(0x6B, 0x72, 0x80));
    public static readonly Brush TextFaint = Frozen(Color.FromRgb(0x9A, 0xA0, 0xA6));
    public static readonly Brush Blue = Frozen(Color.FromRgb(0x00, 0x78, 0xD4));
    public static readonly Brush Orange = Frozen(Color.FromRgb(0xE8, 0x8B, 0x00));
    public static readonly Brush Red = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D));
    public static readonly Brush Green = Frozen(Color.FromRgb(0x2F, 0xA8, 0x4F));
    public static readonly Brush CardBg = Frozen(Colors.White);
    public static readonly Brush WindowBg = Frozen(Color.FromRgb(0xF1, 0xF2, 0xF4));
    public static readonly Brush TrackBg = Frozen(Color.FromRgb(0xDD, 0xE0, 0xE5));
    public static readonly Brush PanelBg = Frozen(Color.FromRgb(0xF6, 0xF7, 0xF9));

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static Brush PctBrush(double pct) => pct < 0.8 ? Blue : pct < 0.95 ? Orange : Red;

    public static TextBlock Text(string s, double size, Brush brush, bool bold = false) => new()
    {
        Text = s,
        FontSize = size,
        Foreground = brush,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        FontFamily = Font,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>品牌徽章：色块 + 首字（不内嵌各平台商标图）</summary>
    public static Border Badge(string sourceId, double size = 22)
    {
        var color = sourceId.StartsWith("custom_") ? Brand.CustomColor(sourceId) : Brand.ColorOf(sourceId);
        return Badge(sourceId, Brand.BadgeOf(sourceId), color, size);
    }

    public static Border Badge(string sourceId, string text, Color color, double size = 22)
    {
        var t = Text(text, size * 0.55, Frozen(Colors.White), true);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.TextAlignment = TextAlignment.Center;
        return new Border
        {
            Width = size, Height = size,
            CornerRadius = new CornerRadius(size * 0.28),
            Background = Frozen(color),
            Child = t,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>卡片头：徽章 + 名称 + 状态点 + 到期文案</summary>
    public static Grid CardHeader(MonitorSource src)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = src is CustomSource cs
            ? Badge(src.Id, Brand.CustomBadge(cs.Def.Name), Brand.CustomColor(src.Id))
            : Badge(src.Id);
        badge.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(badge, 0);
        grid.Children.Add(badge);

        var namePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        namePanel.Children.Add(Text(src.Snapshot?.Title ?? src.DisplayName, 13.5, TextPrimary, true));
        if (src.Snapshot?.ExpiryText is { } expiry)
        {
            var e = Text(expiry, 11, TextFaint);
            e.Margin = new Thickness(8, 1, 10, 0);
            namePanel.Children.Add(e);
        }
        Grid.SetColumn(namePanel, 1);
        grid.Children.Add(namePanel);

        var statusPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        StatusLevel level; string label;
        if (src.Snapshot == null && src.LastError != null) { level = StatusLevel.Error; label = "异常"; }
        else if (src.Snapshot?.Status == StatusLevel.Suspended) { level = StatusLevel.Suspended; label = "已暂停"; }
        else if (src.Snapshot != null) { level = StatusLevel.Healthy; label = "正常"; }
        else { level = StatusLevel.Error; label = "待刷新"; }
        var dotColor = level switch { StatusLevel.Healthy => Green, StatusLevel.Suspended => Red, _ => Orange };
        statusPanel.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = dotColor, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
        statusPanel.Children.Add(Text(label, 11.5, TextSecondary));
        Grid.SetColumn(statusPanel, 2);
        grid.Children.Add(statusPanel);
        return grid;
    }

    /// <summary>配额窗口行：标签 + 重置时间 + 百分比 + 进度条（时间标记/预测阴影）+ 已用明细</summary>
    public static Border WindowRow(QuotaWindowData w)
    {
        var stack = new StackPanel();

        // 行 1：标签 · 重置时间 …… 百分比
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Text(w.Label, 12, TextSecondary, true));
        if (w.ResetsAt != null)
        {
            var reset = Text("· " + w.ResetsAt.Value.ToString("ddd MM/dd HH:mm", Zh), 11, TextFaint);
            reset.Margin = new Thickness(6, 1, 0, 0);
            left.Children.Add(reset);
        }
        Grid.SetColumn(left, 0);
        head.Children.Add(left);
        var pctText = Text(w.PercentText.Length > 0 ? w.PercentText : (w.Pct * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%", 12.5, PctBrush(w.Pct), true);
        Grid.SetColumn(pctText, 1);
        head.Children.Add(pctText);
        stack.Children.Add(head);

        // 行 2：进度条 + 时间进度三角
        var barArea = new Grid { Margin = new Thickness(0, 7, 0, 0), Height = 13 };
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = TrackBg, VerticalAlignment = VerticalAlignment.Top };
        var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = PctBrush(w.Pct), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Border? projection = null;
        if (w.ProjectedPct is > 0 && w.ProjectedPct > w.Pct)
        {
            projection = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = Frozen(Color.FromArgb(0x30, 0x00, 0x78, 0xD4)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
        }
        Polygon? marker = null;
        if (w.ResetsAt != null && w.WindowSeconds > 0)
        {
            marker = new Polygon
            {
                Points = new PointCollection { new Point(0, 5), new Point(4.5, 0), new Point(9, 5) },
                Fill = TextFaint,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
        }
        barArea.Children.Add(track);
        if (projection != null) barArea.Children.Add(projection);
        barArea.Children.Add(fill);
        if (marker != null) barArea.Children.Add(marker);

        void Layout()
        {
            double width = barArea.ActualWidth;
            if (width <= 0) return;
            fill.Width = Math.Max(w.Pct * width, w.Pct > 0 ? 6 : 0);
            if (projection != null)
            {
                projection.Margin = new Thickness(w.Pct * width, 0, 0, 0);
                projection.Width = Math.Max((w.ProjectedPct!.Value - w.Pct) * width, 0);
            }
            if (marker != null && w.ResetsAt != null)
            {
                var remain = (w.ResetsAt.Value - DateTime.Now).TotalSeconds;
                var timePct = Math.Min(Math.Max(1 - remain / w.WindowSeconds, 0), 1);
                marker.Margin = new Thickness(Math.Min(Math.Max(timePct * width - 4.5, 0), width - 9), 0, 0, 0);
            }
        }
        barArea.SizeChanged += (_, _) => Layout();
        barArea.Loaded += (_, _) => Layout();
        stack.Children.Add(barArea);

        // 行 3：已用明细
        if (!string.IsNullOrEmpty(w.UsedText))
        {
            var used = Text(w.UsedText!, 11, TextFaint);
            used.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(used);
        }

        return new Border
        {
            Background = WindowBg,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 9),
            Margin = new Thickness(0, 8, 0, 0),
            Child = stack,
        };
    }

    /// <summary>完整源卡片（配额型 / 余额型 / 错误占位）</summary>
    public static Border SourceCard(MonitorSource src)
    {
        var stack = new StackPanel();
        stack.Children.Add(CardHeader(src));

        var snap = src.Snapshot;
        if (snap == null)
        {
            var err = Text(src.LastError ?? "等待首次刷新…", 11.5, src.LastError != null ? Red : TextFaint);
            err.TextWrapping = TextWrapping.Wrap;
            err.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(err);
        }
        else if (snap.IsBalance)
        {
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new StackPanel();
            left.Children.Add(Text("今日用量", 11.5, TextSecondary));
            if (snap.TodayUsageDetail != null) left.Children.Add(Text(snap.TodayUsageDetail, 10.5, TextFaint));
            var usage = Text(snap.TodayUsageText ?? "—", 16, TextPrimary, true);
            usage.Margin = new Thickness(0, 3, 0, 0);
            left.Children.Add(usage);
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var lbl = Text("余额", 11.5, TextSecondary);
            lbl.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(lbl);
            var balance = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var sym = Text(snap.CurrencySymbol, 13, TextSecondary, true);
            sym.Margin = new Thickness(0, 8, 2, 0);
            sym.VerticalAlignment = VerticalAlignment.Bottom;
            balance.Children.Add(sym);
            balance.Children.Add(Text(snap.TotalText, 22, TextPrimary, true));
            balance.Margin = new Thickness(0, 2, 0, 0);
            right.Children.Add(balance);
            Grid.SetColumn(right, 1);
            row.Children.Add(right);

            var balanceBox = new Border
            {
                Background = WindowBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 9),
                Child = row,
                Margin = new Thickness(0, 8, 0, 0),
            };
            stack.Children.Add(balanceBox);

            if (snap.Breakdown.Count > 0)
            {
                var bd = Text(string.Join("    ", snap.Breakdown.Select(b => $"{b.Label} {snap.CurrencySymbol}{b.Value}")), 11, TextFaint);
                bd.Margin = new Thickness(2, 7, 0, 0);
                stack.Children.Add(bd);
            }
        }
        else
        {
            foreach (var w in snap.Windows) stack.Children.Add(WindowRow(w));

            if (snap.Metrics.Count > 0)
            {
                var metricGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                for (int i = 0; i < snap.Metrics.Count; i++)
                    metricGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int i = 0; i < snap.Metrics.Count; i++)
                {
                    var m = snap.Metrics[i];
                    var ms = new StackPanel();
                    ms.Children.Add(Text(m.Title, 10.5, TextFaint));
                    var v = Text(m.Value, 12.5, TextPrimary, true);
                    v.Margin = new Thickness(0, 2, 0, 0);
                    ms.Children.Add(v);
                    if (m.Detail != null) ms.Children.Add(Text(m.Detail, 10.5, TextFaint));
                    var box = new Border
                    {
                        Background = WindowBg,
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 7, 10, 8),
                        Margin = new Thickness(i == 0 ? 0 : 4, 0, i == snap.Metrics.Count - 1 ? 0 : 4, 0),
                        Child = ms,
                    };
                    Grid.SetColumn(box, i);
                    metricGrid.Children.Add(box);
                }
                stack.Children.Add(metricGrid);
            }
        }

        if (snap?.Note != null)
        {
            var note = Text("⚠ " + snap.Note, 11, Orange);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 7, 0, 0);
            stack.Children.Add(note);
        }
        if (snap != null && src.LastError != null)
        {
            var err = Text(src.LastError, 11, Red);
            err.TextWrapping = TextWrapping.Wrap;
            err.Margin = new Thickness(0, 7, 0, 0);
            stack.Children.Add(err);
        }

        return new Border
        {
            Background = CardBg,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 13),
            Margin = new Thickness(0, 0, 0, 10),
            Child = stack,
        };
    }

    /// <summary>底部/头部扁平按钮</summary>
    public static Button FlatButton(string label, Action onClick, double fontSize = 12.5)
    {
        var btn = new Button
        {
            Content = Text(label, fontSize, TextSecondary),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            Cursor = System.Windows.Input.Cursors.Hand,
            FontFamily = Font,
        };
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        btn.Template = template;
        btn.MouseEnter += (_, _) => btn.Background = Frozen(Color.FromRgb(0xEC, 0xEE, 0xF1));
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }
}