using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ZenMonitorWin;

/// <summary>设置窗口：逐源填 Key / 平台 / 刷新倍率 / 排序，全局间隔与开机自启</summary>
public sealed class SettingsWindow : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ZenMonitorWin";

    private readonly App _app;
    private readonly StackPanel _cards = new();
    private readonly Dictionary<string, TextBox> _keyBoxes = new();
    private readonly Dictionary<string, ComboBox> _regionBoxes = new();
    private readonly Dictionary<string, ComboBox> _multBoxes = new();
    private readonly Dictionary<string, CheckBox> _showBoxes = new();
    private readonly ComboBox _intervalBox;
    private readonly CheckBox _autoStartBox;
    private List<string> _order;

    public SettingsWindow(App app)
    {
        _app = app;
        _order = app.Config.SourceOrder.Where(id => app.Sources.ContainsKey(id) && !id.StartsWith("custom_")).ToList();
        Title = "ZenMonitor 设置";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanMinimize;
        FontFamily = Ui.Font;
        Background = Ui.PanelBg;
        ShowInTaskbar = true;
        Topmost = true;

        var root = new StackPanel { Margin = new Thickness(16) };

        // 全局设置
        var globalRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        globalRow.Children.Add(Ui.Text("全局刷新间隔", 12.5, Ui.TextPrimary, true));
        _intervalBox = new ComboBox { Width = 90, Margin = new Thickness(10, 0, 0, 0), FontFamily = Ui.Font, VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var (sec, name) in new[] { (30, "30 秒"), (60, "1 分钟"), (120, "2 分钟"), (300, "5 分钟") })
            _intervalBox.Items.Add(new ComboBoxItem { Content = name, Tag = sec });
        _intervalBox.SelectedIndex = app.Config.RefreshSeconds switch { 30 => 0, 120 => 2, 300 => 3, _ => 1 };
        globalRow.Children.Add(_intervalBox);
        _autoStartBox = new CheckBox
        {
            Content = Ui.Text("开机自启", 12.5, Ui.TextPrimary),
            IsChecked = IsAutoStartEnabled(),
            Margin = new Thickness(24, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Ui.Font,
        };
        globalRow.Children.Add(_autoStartBox);
        root.Children.Add(globalRow);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Min(620, SystemParameters.WorkArea.Height - 160),
            Content = _cards,
        };
        root.Children.Add(scroll);
        RebuildCards();

        // 底部按钮
        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var cancel = Ui.FlatButton("取消", () => { _app.ReloadConfig(); Close(); });
        btnRow.Children.Add(cancel);
        var save = new Button
        {
            Content = Ui.Text("保存并刷新", 12.5, new SolidColorBrush(Colors.White), true),
            Background = Ui.Blue,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            FontFamily = Ui.Font,
        };
        save.Click += (_, _) => SaveAndClose();
        btnRow.Children.Add(save);
        root.Children.Add(btnRow);

        Content = root;
    }

    private void RebuildCards()
    {
        _cards.Children.Clear();
        _keyBoxes.Clear(); _regionBoxes.Clear(); _multBoxes.Clear(); _showBoxes.Clear();

        for (int i = 0; i < _order.Count; i++)
        {
            var id = _order[i];
            var src = _app.Sources[id];
            var sc = _app.Config.Get(id);

            var stack = new StackPanel();

            // 头：徽章 + 名称 + 上移/下移
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var badge = Ui.Badge(id, 20);
            badge.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(badge, 0); head.Children.Add(badge);
            var name = Ui.Text(src.DisplayName, 13, Ui.TextPrimary, true);
            Grid.SetColumn(name, 1); head.Children.Add(name);
            var movePanel = new StackPanel { Orientation = Orientation.Horizontal };
            var showBox = new CheckBox
            {
                Content = Ui.Text("显示", 11.5, Ui.TextSecondary),
                IsChecked = !sc.Hidden,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                FontFamily = Ui.Font,
            };
            _showBoxes[id] = showBox;
            movePanel.Children.Add(showBox);
            int idx = i;
            var up = Ui.FlatButton("↑", () => { if (idx > 0) { (_order[idx], _order[idx - 1]) = (_order[idx - 1], _order[idx]); StashEdits(); RebuildCards(); } }, 12);
            var down = Ui.FlatButton("↓", () => { if (idx < _order.Count - 1) { (_order[idx], _order[idx + 1]) = (_order[idx + 1], _order[idx]); StashEdits(); RebuildCards(); } }, 12);
            movePanel.Children.Add(up); movePanel.Children.Add(down);
            Grid.SetColumn(movePanel, 2); head.Children.Add(movePanel);
            stack.Children.Add(head);

            var hint = Ui.Text(src.KeyHint, 10.5, Ui.TextFaint);
            hint.Margin = new Thickness(0, 4, 0, 0);
            hint.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(hint);

            // Key 输入
            var keyBox = new TextBox
            {
                Text = sc.ApiKey,
                FontFamily = Ui.Font,
                FontSize = 12,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 7, 0, 0),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xD8, 0xDD)),
                BorderThickness = new Thickness(1),
            };
            _keyBoxes[id] = keyBox;
            stack.Children.Add(keyBox);

            // 平台 + 倍率
            var optRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            if (src.Regions is { } regions)
            {
                optRow.Children.Add(Ui.Text("平台", 11.5, Ui.TextSecondary));
                var regionBox = new ComboBox { Width = 170, Margin = new Thickness(6, 0, 0, 0), FontFamily = Ui.Font, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center };
                foreach (var (key, name2) in regions)
                    regionBox.Items.Add(new ComboBoxItem { Content = name2, Tag = key });
                regionBox.SelectedIndex = Math.Max(0, Array.FindIndex(regions, r => r.Key == sc.Region));
                _regionBoxes[id] = regionBox;
                optRow.Children.Add(regionBox);
            }
            var multLabel = Ui.Text("刷新倍率", 11.5, Ui.TextSecondary);
            multLabel.Margin = new Thickness(16, 0, 0, 0);
            optRow.Children.Add(multLabel);
            var multBox = new ComboBox { Width = 70, Margin = new Thickness(6, 0, 0, 0), FontFamily = Ui.Font, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center };
            foreach (var m in new[] { 1, 2, 4, 10 })
                multBox.Items.Add(new ComboBoxItem { Content = "×" + m, Tag = m });
            multBox.SelectedIndex = sc.Multiplier switch { 2 => 1, 4 => 2, 10 => 3, _ => 0 };
            _multBoxes[id] = multBox;
            optRow.Children.Add(multBox);
            stack.Children.Add(optRow);

            var card = new Border
            {
                Background = Ui.CardBg,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 12),
                Margin = new Thickness(0, 0, 0, 8),
                Child = stack,
                Opacity = showBox.IsChecked == true ? 1 : 0.55,
            };
            showBox.Checked += (_, _) => card.Opacity = 1;
            showBox.Unchecked += (_, _) => card.Opacity = 0.55;
            _cards.Children.Add(card);
        }

        BuildCustomSection();
    }

    /// <summary>自定义 API 区：列表 + 添加/编辑/删除</summary>
    private void BuildCustomSection()
    {
        var head = new Grid { Margin = new Thickness(2, 6, 0, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Ui.Text("自定义 API", 13, Ui.TextPrimary, true);
        Grid.SetColumn(title, 0); head.Children.Add(title);
        var addBtn = Ui.FlatButton("＋ 添加", () =>
        {
            var dlg = new CustomApiDialog(_app, null) { Owner = this };
            if (dlg.ShowDialog() == true) RebuildCards();
        }, 12);
        Grid.SetColumn(addBtn, 1); head.Children.Add(addBtn);
        _cards.Children.Add(head);

        var customIds = _app.Config.SourceOrder.Where(id => _app.Config.CustomApis.ContainsKey(id)).ToList();
        if (customIds.Count == 0)
        {
            var hint = Ui.Text("接入任意 HTTP JSON 接口：自定义字段路径映射为配额进度条或余额卡片", 11, Ui.TextFaint);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(2, 0, 0, 8);
            _cards.Children.Add(hint);
            return;
        }

        foreach (var id in customIds)
        {
            var def = _app.Config.CustomApis[id];
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = Ui.Badge(id, Brand.CustomBadge(def.Name), Brand.CustomColor(id), 20);
            badge.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(badge, 0); row.Children.Add(badge);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Ui.Text(def.Name, 12.5, Ui.TextPrimary, true));
            var url = Ui.Text(def.Url, 10.5, Ui.TextFaint);
            url.TextTrimming = TextTrimming.CharacterEllipsis;
            info.Children.Add(url);
            Grid.SetColumn(info, 1); row.Children.Add(info);

            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var capturedId = id;
            var showBox = new CheckBox
            {
                Content = Ui.Text("显示", 11.5, Ui.TextSecondary),
                IsChecked = !_app.Config.Get(id).Hidden,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                FontFamily = Ui.Font,
            };
            _showBoxes[id] = showBox;
            btns.Children.Add(showBox);
            btns.Children.Add(Ui.FlatButton("编辑", () =>
            {
                var dlg = new CustomApiDialog(_app, capturedId) { Owner = this };
                if (dlg.ShowDialog() == true) RebuildCards();
            }, 11.5));
            btns.Children.Add(Ui.FlatButton("删除", () =>
            {
                _app.Config.CustomApis.Remove(capturedId);
                _app.Config.Sources.Remove(capturedId);
                _app.Config.SourceOrder.Remove(capturedId);
                RebuildCards();
            }, 11.5));
            Grid.SetColumn(btns, 2); row.Children.Add(btns);

            var customCard = new Border
            {
                Background = Ui.CardBg,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Child = row,
                Opacity = showBox.IsChecked == true ? 1 : 0.55,
            };
            showBox.Checked += (_, _) => customCard.Opacity = 1;
            showBox.Unchecked += (_, _) => customCard.Opacity = 0.55;
            _cards.Children.Add(customCard);
        }
    }

    /// <summary>排序重建前暂存当前编辑内容，避免丢输入</summary>
    private void StashEdits()
    {
        foreach (var (id, box) in _keyBoxes) _app.Config.Get(id).ApiKey = box.Text.Trim();
        foreach (var (id, box) in _regionBoxes)
            if (box.SelectedItem is ComboBoxItem item) _app.Config.Get(id).Region = (string)item.Tag;
        foreach (var (id, box) in _multBoxes)
            if (box.SelectedItem is ComboBoxItem item) _app.Config.Get(id).Multiplier = (int)item.Tag;
        foreach (var (id, box) in _showBoxes) _app.Config.Get(id).Hidden = box.IsChecked != true;
    }

    private void SaveAndClose()
    {
        StashEdits();
        // 标准源顺序 + 自定义源（保持既有相对顺序，新增追加在后）
        var customIds = _app.Config.SourceOrder.Where(id => _app.Config.CustomApis.ContainsKey(id)).ToList();
        _app.Config.SourceOrder = _order.Concat(customIds).ToList();
        if (_intervalBox.SelectedItem is ComboBoxItem it) _app.Config.RefreshSeconds = (int)it.Tag;
        _app.Config.Save();
        SetAutoStart(_autoStartBox.IsChecked == true);
        _app.ApplyConfigChanges();
        Close();
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValueName) is string;
        }
        catch { return false; }
    }

    public static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (exe != null) key.SetValue(RunValueName, $"\"{exe}\"");
            }
            else if (key.GetValue(RunValueName) != null)
            {
                key.DeleteValue(RunValueName);
            }
        }
        catch { }
    }
}