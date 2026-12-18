using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ZenMonitorWin;

/// <summary>托盘旁的下拉面板：无边框圆角、失焦自动隐藏、不占任务栏</summary>
public sealed class PopupPanel : Window
{
    private readonly App _app;
    private readonly StackPanel _cards = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _updatedText;
    private readonly Button _pauseBtn;
    private readonly System.Windows.Threading.DispatcherTimer _ageTimer;

    public PopupPanel(App app)
    {
        _app = app;
        Title = "ZenMonitor";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = 400;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = Ui.Font;

        var root = new StackPanel();

        // 头部：标题 · N秒前 …… 暂停 / 刷新
        var header = new Grid { Margin = new Thickness(4, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titlePanel = new StackPanel { Orientation = Orientation.Horizontal };
        titlePanel.Children.Add(Ui.Text("ZenMonitor", 14.5, Ui.TextPrimary, true));
        _updatedText = Ui.Text("", 11.5, Ui.TextFaint);
        _updatedText.Margin = new Thickness(8, 2, 0, 0);
        titlePanel.Children.Add(_updatedText);
        Grid.SetColumn(titlePanel, 0);
        header.Children.Add(titlePanel);
        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal };
        _pauseBtn = Ui.FlatButton("⏸", () => { _app.TogglePause(); UpdatePauseGlyph(); }, 13);
        btnPanel.Children.Add(_pauseBtn);
        btnPanel.Children.Add(Ui.FlatButton("⟳", () => _ = _app.RefreshAllAsync(force: true), 14));
        Grid.SetColumn(btnPanel, 1);
        header.Children.Add(btnPanel);
        root.Children.Add(header);

        // 卡片区（可滚动）
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _cards,
            MaxHeight = 560,
        };
        _scroll = scroll;
        root.Children.Add(scroll);

        // 底部：设置 | 刷新 | 退出
        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        for (int i = 0; i < 3; i++)
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var settingsBtn = Ui.FlatButton("⚙ 设置", () => { Hide(); _app.ShowSettings(); });
        var refreshBtn = Ui.FlatButton("⟳ 刷新", () => _ = _app.RefreshAllAsync(force: true));
        var exitBtn = Ui.FlatButton("✕ 退出", () => _app.ExitApp());
        Grid.SetColumn(settingsBtn, 0); footer.Children.Add(settingsBtn);
        Grid.SetColumn(refreshBtn, 1); footer.Children.Add(refreshBtn);
        Grid.SetColumn(exitBtn, 2); footer.Children.Add(exitBtn);
        root.Children.Add(footer);

        Content = new Border
        {
            Background = Ui.PanelBg,
            CornerRadius = new CornerRadius(14),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE3, 0xE5, 0xE9)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 10),
            Margin = new Thickness(12), // 给阴影留空间
            Child = root,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.18, Color = Colors.Black },
        };

        Deactivated += (_, _) => Hide();

        _ageTimer = new System.Windows.Threading.DispatcherTimer
        { Interval = TimeSpan.FromSeconds(1) };
        _ageTimer.Tick += (_, _) => UpdateAge();
    }

    private void UpdatePauseGlyph() =>
        ((TextBlock)_pauseBtn.Content).Text = _app.IsPaused ? "▶" : "⏸";

    private void UpdateAge()
    {
        var last = _app.LastSuccessTime;
        _updatedText.Text = _app.IsPaused ? "已暂停自动刷新"
            : last == null ? "" : $"{(int)(DateTime.Now - last.Value).TotalSeconds}秒前";
    }

    /// <summary>渲染预览时展开全部卡片（不受滚动高度限制）</summary>
    public void ExpandForRender() => _scroll.MaxHeight = 3000;

    public void RebuildCards()
    {
        _cards.Children.Clear();
        var sources = _app.OrderedSources().Where(s => s.HasKey(_app.Config)).ToList();
        if (sources.Count == 0)
        {
            var hint = Ui.Text("尚未配置任何监控源\n点击下方「设置」填入 API Key 即可启用", 12.5, Ui.TextFaint);
            hint.TextAlignment = TextAlignment.Center;
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 24, 0, 24);
            _cards.Children.Add(hint);
        }
        else
        {
            foreach (var s in sources) _cards.Children.Add(Ui.SourceCard(s));
        }
        UpdateAge();
        UpdatePauseGlyph();
    }

    /// <summary>在托盘附近显示（自动贴屏幕工作区边缘，支持任务栏在底部/顶部）</summary>
    public void ShowNearTray()
    {
        RebuildCards();

        var cursor = WinForms.Cursor.Position;
        var screen = WinForms.Screen.FromPoint(cursor);
        float dpi;
        using (var g = Drawing.Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX / 96f;

        double waLeft = screen.WorkingArea.Left / dpi, waRight = screen.WorkingArea.Right / dpi;
        double waTop = screen.WorkingArea.Top / dpi, waBottom = screen.WorkingArea.Bottom / dpi;

        // 先隐去透明度显示以测量实际高度，避免闪烁
        Opacity = 0;
        Show();
        UpdateLayout();
        var height = ActualHeight;
        var width = ActualWidth;

        var left = Math.Min(Math.Max(cursor.X / dpi - width / 2, waLeft + 4), waRight - width - 4);
        bool taskbarBottom = screen.WorkingArea.Bottom < screen.Bounds.Bottom;
        var top = taskbarBottom ? waBottom - height - 2 : waTop + 2;

        Left = left;
        Top = top;
        Opacity = 1;
        Activate();
        _ageTimer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _ageTimer.Stop();
        base.OnClosed(e);
    }

    public void HidePanel()
    {
        _ageTimer.Stop();
        Hide();
    }
}