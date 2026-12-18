using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZenMonitorWin;

/// <summary>自定义 API 编辑对话框：名称 / URL / 认证 / 字段路径映射 / 测试请求</summary>
public sealed class CustomApiDialog : Window
{
    private readonly App _app;
    private readonly string? _editId;

    private readonly TextBox _name = Field("");
    private readonly TextBox _url = Field("");
    private readonly ComboBox _method = Combo(("GET", "GET"), ("POST", "POST"));
    private readonly TextBox _requestBody = Field("");
    private readonly ComboBox _auth = Combo(("bearer", "Bearer（Authorization: Bearer Key）"), ("raw", "裸 Key（Authorization: Key）"), ("header", "自定义 Header"), ("none", "无认证"));
    private readonly TextBox _headerName = Field("");
    private readonly TextBox _key = Field("");
    private readonly ComboBox _mode = Combo(("quota", "配额型（百分比进度条）"), ("balance", "余额型（金额卡片）"));
    private readonly TextBox _percentPath = Field("");
    private readonly ComboBox _scale = Combo(("100", "0~100"), ("1", "0~1"));
    private readonly TextBox _usedPath = Field("");
    private readonly TextBox _limitPath = Field("");
    private readonly TextBox _remainingPath = Field("");
    private readonly TextBox _resetPath = Field("");
    private readonly TextBox _unlimitedPath = Field("");
    private readonly TextBox _windowLabel = Field("用量");
    private readonly TextBox _windowHours = Field("24");
    private readonly TextBox _balancePath = Field("");
    private readonly TextBox _currency = Field("¥");
    private readonly ComboBox _mult = Combo(("1", "×1"), ("2", "×2"), ("4", "×4"), ("10", "×10"));
    private readonly TextBlock _testResult;
    private readonly StackPanel _quotaPanel;
    private readonly StackPanel _balancePanel;
    private readonly StackPanel _headerRow;
    private readonly StackPanel _keyRow;

    private static TextBox Field(string text) => new()
    {
        Text = text,
        FontFamily = Ui.Font,
        FontSize = 12,
        Padding = new Thickness(8, 5, 8, 5),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xD8, 0xDD)),
        BorderThickness = new Thickness(1),
        MinWidth = 260,
    };

    private static ComboBox Combo(params (string Tag, string Name)[] items)
    {
        var box = new ComboBox { FontFamily = Ui.Font, FontSize = 12, MinWidth = 140, VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var (tag, name) in items) box.Items.Add(new ComboBoxItem { Content = name, Tag = tag });
        box.SelectedIndex = 0;
        return box;
    }

    private static StackPanel Row(string label, FrameworkElement control, string? hint = null)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
        var lbl = Ui.Text(label, 12, Ui.TextPrimary, true);
        row.Children.Add(lbl);
        if (hint != null)
        {
            var h = Ui.Text(hint, 10.5, Ui.TextFaint);
            h.TextWrapping = TextWrapping.Wrap;
            h.Margin = new Thickness(0, 1, 0, 0);
            row.Children.Add(h);
        }
        control.Margin = new Thickness(0, 4, 0, 0);
        row.Children.Add(control);
        return row;
    }

    public CustomApiDialog(App app, string? editId)
    {
        _app = app;
        _editId = editId;
        Title = editId == null ? "添加自定义 API" : "编辑自定义 API";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = Ui.Font;
        Background = Ui.PanelBg;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStyle = WindowStyle.ToolWindow;

        var root = new StackPanel { Margin = new Thickness(16) };

        root.Children.Add(Row("名称", _name));
        root.Children.Add(Row("接口 URL（返回 JSON）", _url, "示例：https://api.example.com/v1/usage"));
        var methodRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
        methodRow.Children.Add(Ui.Text("请求方法", 12, Ui.TextSecondary));
        _method.MinWidth = 80; _method.Width = 80;
        _method.Margin = new Thickness(8, 0, 0, 0);
        methodRow.Children.Add(_method);
        methodRow.Children.Add(Ui.Text("    POST 请求体（JSON，GET 忽略）", 12, Ui.TextSecondary));
        _requestBody.MinWidth = 200; _requestBody.Width = 230;
        _requestBody.Margin = new Thickness(8, 0, 0, 0);
        methodRow.Children.Add(_requestBody);
        root.Children.Add(methodRow);
        root.Children.Add(Row("认证方式", _auth));
        _headerRow = Row("Header 名称", _headerName, "示例：X-API-Key；Cookie 会话鉴权填 Cookie");
        root.Children.Add(_headerRow);
        _keyRow = Row("密钥 / Cookie（仅存本机，DPAPI 加密）", _key);
        root.Children.Add(_keyRow);
        root.Children.Add(Row("展示类型", _mode));

        _quotaPanel = new StackPanel();
        _quotaPanel.Children.Add(Row("百分比字段路径（与下方已用/上限二选一）", _percentPath, "点号取字段、[n] 取数组下标，示例：data.limits[0].percentage；接口只返回已用/上限时留空"));
        var scaleRow = new StackPanel { Orientation = Orientation.Horizontal };
        scaleRow.Children.Add(Ui.Text("字段值范围", 12, Ui.TextSecondary));
        _scale.Margin = new Thickness(8, 0, 0, 0);
        scaleRow.Children.Add(_scale);
        scaleRow.Children.Add(Ui.Text("    窗口标签", 12, Ui.TextSecondary));
        _windowLabel.MinWidth = 70; _windowLabel.Width = 70;
        _windowLabel.Margin = new Thickness(8, 0, 0, 0);
        scaleRow.Children.Add(_windowLabel);
        scaleRow.Children.Add(Ui.Text("    窗口时长(小时)", 12, Ui.TextSecondary));
        _windowHours.MinWidth = 50; _windowHours.Width = 50;
        _windowHours.Margin = new Thickness(8, 0, 0, 0);
        scaleRow.Children.Add(_windowHours);
        var scaleRowWrap = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
        scaleRowWrap.Children.Add(scaleRow);
        var hoursHint = Ui.Text("窗口时长用于进度条下方的时间进度三角；填 0 不显示", 10.5, Ui.TextFaint);
        hoursHint.Margin = new Thickness(0, 3, 0, 0);
        scaleRowWrap.Children.Add(hoursHint);
        _quotaPanel.Children.Add(scaleRowWrap);
        _quotaPanel.Children.Add(Row("已用字段路径（无百分比路径时必填，自动算百分比）", _usedPath, "示例：data.usage_summary.used"));
        _quotaPanel.Children.Add(Row("上限字段路径（无百分比路径时必填）", _limitPath, "示例：data.usage_summary.total"));
        _quotaPanel.Children.Add(Row("剩余量字段路径（可选，已用=上限−剩余）", _remainingPath, "示例：data.list[websiteProdName=TeleChat3-438B-A24B].balanceValue"));
        _quotaPanel.Children.Add(Row("重置时间字段路径（可选）", _resetPath, "支持 ISO8601 / epoch 秒 / epoch 毫秒，示例：data.resets_at"));
        _quotaPanel.Children.Add(Row("不限量标志字段路径（可选）", _unlimitedPath, "值为 true 时显示「不限量」，示例：data.usage_summary.unlimited"));
        root.Children.Add(_quotaPanel);

        _balancePanel = new StackPanel();
        _balancePanel.Children.Add(Row("余额字段路径 *", _balancePath, "示例：balance_infos[0].total_balance"));
        var curRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
        curRow.Children.Add(Ui.Text("货币符号", 12, Ui.TextSecondary));
        _currency.MinWidth = 50; _currency.Width = 50;
        _currency.Margin = new Thickness(8, 0, 0, 0);
        curRow.Children.Add(_currency);
        _balancePanel.Children.Add(curRow);
        root.Children.Add(_balancePanel);

        var multRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
        multRow.Children.Add(Ui.Text("刷新倍率", 12, Ui.TextSecondary));
        _mult.Margin = new Thickness(8, 0, 0, 0);
        multRow.Children.Add(_mult);
        root.Children.Add(multRow);

        // 测试请求
        var testRow = new StackPanel { Orientation = Orientation.Horizontal };
        testRow.Children.Add(Ui.FlatButton("🔍 测试请求", async () => await TestAsync(), 12));
        _testResult = Ui.Text("", 11.5, Ui.TextSecondary);
        _testResult.TextWrapping = TextWrapping.Wrap;
        _testResult.Margin = new Thickness(10, 0, 0, 0);
        _testResult.MaxWidth = 380;
        testRow.Children.Add(_testResult);
        root.Children.Add(testRow);

        // 底部按钮
        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        btnRow.Children.Add(Ui.FlatButton("取消", Close));
        var ok = new Button
        {
            Content = Ui.Text("确定", 12.5, new SolidColorBrush(Colors.White), true),
            Background = Ui.Blue,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            FontFamily = Ui.Font,
        };
        ok.Click += (_, _) => SaveAndClose();
        btnRow.Children.Add(ok);
        root.Children.Add(btnRow);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Min(760, SystemParameters.WorkArea.Height - 100),
            Content = root,
        };

        _auth.SelectionChanged += (_, _) => UpdateVisibility();
        _mode.SelectionChanged += (_, _) => UpdateVisibility();

        if (editId != null && app.Config.CustomApis.TryGetValue(editId, out var def))
        {
            _name.Text = def.Name; _url.Text = def.Url;
            Select(_method, def.Method); _requestBody.Text = def.RequestBody;
            Select(_auth, def.AuthMode); _headerName.Text = def.HeaderName;
            _key.Text = app.Config.Get(editId).ApiKey;
            Select(_mode, def.Mode);
            _percentPath.Text = def.PercentPath; Select(_scale, def.PercentScale);
            _usedPath.Text = def.UsedPath; _limitPath.Text = def.LimitPath; _remainingPath.Text = def.RemainingPath; _resetPath.Text = def.ResetPath;
            _unlimitedPath.Text = def.UnlimitedPath;
            _windowLabel.Text = def.WindowLabel; _windowHours.Text = def.WindowHours.ToString("0.##");
            _balancePath.Text = def.BalancePath; _currency.Text = def.Currency;
            Select(_mult, app.Config.Get(editId).Multiplier.ToString());
        }
        UpdateVisibility();
    }

    private static void Select(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
            if ((string)item.Tag == tag) { box.SelectedItem = item; return; }
    }

    private static string TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void UpdateVisibility()
    {
        var auth = TagOf(_auth);
        _headerRow.Visibility = auth == "header" ? Visibility.Visible : Visibility.Collapsed;
        _keyRow.Visibility = auth == "none" ? Visibility.Collapsed : Visibility.Visible;
        var quota = TagOf(_mode) == "quota";
        _quotaPanel.Visibility = quota ? Visibility.Visible : Visibility.Collapsed;
        _balancePanel.Visibility = quota ? Visibility.Collapsed : Visibility.Visible;
    }

    private CustomApiDef Collect() => new()
    {
        Name = _name.Text.Trim(),
        Url = _url.Text.Trim(),
        Method = TagOf(_method),
        RequestBody = _requestBody.Text.Trim(),
        AuthMode = TagOf(_auth),
        HeaderName = _headerName.Text.Trim(),
        Mode = TagOf(_mode),
        PercentPath = _percentPath.Text.Trim(),
        PercentScale = TagOf(_scale),
        UsedPath = _usedPath.Text.Trim(),
        LimitPath = _limitPath.Text.Trim(),
        RemainingPath = _remainingPath.Text.Trim(),
        ResetPath = _resetPath.Text.Trim(),
        UnlimitedPath = _unlimitedPath.Text.Trim(),
        WindowLabel = _windowLabel.Text.Trim(),
        WindowHours = double.TryParse(_windowHours.Text.Trim(), out var h) ? h : 24,
        BalancePath = _balancePath.Text.Trim(),
        Currency = _currency.Text.Trim(),
    };

    private string? Validate(CustomApiDef def)
    {
        if (def.Name.Length == 0) return "请填写名称";
        if (!Uri.TryCreate(def.Url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return "请填写有效的 http(s) URL";
        if (def.Mode == "quota" && def.PercentPath.Length == 0 && def.LimitPath.Length == 0)
            return "请填写百分比路径，或填写上限路径（搭配已用或剩余量路径）";
        if (def.Mode == "quota" && def.PercentPath.Length == 0 && def.UsedPath.Length == 0 && def.RemainingPath.Length == 0)
            return "无百分比路径时，请填写已用或剩余量字段路径";
        if (def.Mode == "balance" && def.BalancePath.Length == 0) return "请填写余额字段路径";
        if (def.AuthMode == "header" && def.HeaderName.Length == 0) return "请填写 Header 名称";
        return null;
    }

    private async Task TestAsync()
    {
        var def = Collect();
        var err = Validate(def);
        if (err != null) { ShowTest(err, false); return; }
        ShowTest("请求中…", true);
        try
        {
            ShowTest(await CustomSource.TestAsync(def, _key.Text.Trim()), true);
        }
        catch (BusinessException be) { ShowTest(be.Message, false); }
        catch (TaskCanceledException) { ShowTest("请求超时", false); }
        catch (Exception ex) { ShowTest("失败：" + ex.Message, false); }
    }

    private void ShowTest(string text, bool ok)
    {
        _testResult.Text = text;
        _testResult.Foreground = ok ? Ui.Green : Ui.Red;
    }

    private void SaveAndClose()
    {
        var def = Collect();
        var err = Validate(def);
        if (err != null) { ShowTest(err, false); return; }

        var id = _editId ?? "custom_" + Guid.NewGuid().ToString("N")[..8];
        _app.Config.CustomApis[id] = def;
        var sc = _app.Config.Get(id);
        sc.ApiKey = _key.Text.Trim();
        sc.Multiplier = int.TryParse(TagOf(_mult), out var m) ? m : 1;
        if (!_app.Config.SourceOrder.Contains(id)) _app.Config.SourceOrder.Add(id);
        DialogResult = true;
        Close();
    }
}