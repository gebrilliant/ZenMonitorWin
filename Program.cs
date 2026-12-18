using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ZenMonitorWin;

public sealed class App : System.Windows.Application
{
    public AppConfig Config { get; private set; } = AppConfig.Load();
    public Dictionary<string, MonitorSource> Sources { get; } = new();
    public bool IsPaused { get; private set; }
    public DateTime? LastSuccessTime => Sources.Values.Where(s => s.LastUpdated != null)
                                              .Select(s => s.LastUpdated).DefaultIfEmpty(null).Max();

    private WinForms.NotifyIcon? _tray;
    private Drawing.Icon? _trayIcon;
    private IntPtr _trayIconHandle = IntPtr.Zero;
    private PopupPanel? _panel;
    private SettingsWindow? _settings;
    private DispatcherTimer? _scheduler;
    private readonly Dictionary<string, DateTime> _nextDue = new();
    private Mutex? _mutex;

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public App()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        MonitorSource[] all =
        {
            new ZenmuxSource(), new KimiSource(), new ZhipuSource(), new DeepSeekSource(),
            new OpenCodeSource(), new StepFunSource(), new TavilySource(),
        };
        foreach (var s in all)
        {
            Sources[s.Id] = s;
            s.StateChanged += () => Dispatcher.BeginInvoke(OnSourceChanged);
        }
        SyncCustomSources();
    }

    /// <summary>按配置注册/更新/移除自定义 API 源</summary>
    public void SyncCustomSources()
    {
        foreach (var id in Sources.Keys.Where(k => k.StartsWith("custom_")).ToList())
        {
            if (!Config.CustomApis.ContainsKey(id))
            {
                Sources[id].Invalidate();
                Sources.Remove(id);
                RawCache.Clear(id);
            }
        }
        foreach (var (id, def) in Config.CustomApis)
        {
            var src = new CustomSource(id, def);
            src.StateChanged += () => Dispatcher.BeginInvoke(OnSourceChanged);
            Sources[id] = src;
            src.RestoreCache();
            if (!Config.SourceOrder.Contains(id)) Config.SourceOrder.Add(id);
        }
        Config.SourceOrder.RemoveAll(id => id.StartsWith("custom_") && !Config.CustomApis.ContainsKey(id));
    }

    public IEnumerable<MonitorSource> OrderedSources() =>
        Config.SourceOrder.Where(Sources.ContainsKey).Select(id => Sources[id]);

    /// <summary>源是否参与展示与刷新：已填凭证且未被隐藏</summary>
    public bool IsVisible(MonitorSource s) => s.HasKey(Config) && !Config.Get(s.Id).Hidden;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, @"Local\ZenMonitorWin_SingleInstance", out var isNew);
        if (!isNew) { Shutdown(); return; }

        // 启动即恢复缓存，首次打开面板就有数据
        foreach (var s in Sources.Values) s.RestoreCache();

        InitTray();
        _panel = new PopupPanel(this);

        _scheduler = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _scheduler.Tick += (_, _) => ScheduleTick();
        _scheduler.Start();

        bool offline = e.Args.Contains("--offline");
        if (!offline) _ = RefreshAllAsync(force: true);

        if (e.Args.Contains("--show"))
            Dispatcher.BeginInvoke(() => _panel!.ShowNearTray(), DispatcherPriority.Loaded);

        var selfTestIdx = Array.IndexOf(e.Args, "--selftest");
        if (selfTestIdx >= 0)
        {
            var outPath = selfTestIdx + 1 < e.Args.Length ? e.Args[selfTestIdx + 1] : "selftest.png";
            Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    if (!offline)
                    {
                        await RefreshAllAsync(force: true);
                        // 等待启动时的首轮请求全部结束（FetchAsync 对并发请求静默跳过）
                        for (int i = 0; i < 100 && Sources.Values.Any(s => s.IsRefreshing); i++)
                            await Task.Delay(200);
                    }
                    if (e.Args.Contains("--tall")) _panel!.ExpandForRender();
                    RenderPanelToFile(outPath);
                }
                catch (Exception ex)
                {
                    System.IO.File.WriteAllText(
                        System.IO.Path.Combine(AppConfig.DataDir, "selftest_error.log"), ex.ToString());
                }
                finally { ExitApp(); }
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>离屏渲染面板为 PNG（自检/锁屏环境验证用）</summary>
    private void RenderPanelToFile(string path)
    {
        if (_panel == null) return;
        _panel.RebuildCards();
        var content = (FrameworkElement)_panel.Content;
        content.Measure(new Size(_panel.Width, double.PositiveInfinity));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
        var w = (int)Math.Ceiling(content.ActualWidth);
        var h = (int)Math.Ceiling(content.ActualHeight);
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w * 2, h * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        encoder.Save(fs);
    }

    // ─────────────────────────── 托盘 ───────────────────────────

    private void InitTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Text = "ZenMonitor · AI 用量监控",
        };
        UpdateTrayIcon();
        _tray.Visible = true;

        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left) TogglePanel();
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("打开面板", null, (_, _) => TogglePanel());
        menu.Items.Add("立即刷新", null, (_, _) => _ = RefreshAllAsync(force: true));
        menu.Items.Add("设置", null, (_, _) => ShowSettings());
        var autoStartItem = new WinForms.ToolStripMenuItem("开机自启")
        {
            Checked = SettingsWindow.IsAutoStartEnabled(),
            CheckOnClick = true,
        };
        autoStartItem.CheckedChanged += (_, _) => SettingsWindow.SetAutoStart(autoStartItem.Checked);
        menu.Items.Add(autoStartItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        _tray.ContextMenuStrip = menu;
    }

    /// <summary>托盘图标自绘：三根量柱，颜色随最紧张源的水位变化（蓝→橙→红）</summary>
    private void UpdateTrayIcon()
    {
        double worst = 0; bool anyError = false;
        foreach (var s in Sources.Values)
        {
            if (!IsVisible(s)) continue;
            if (s.Snapshot != null && !s.Snapshot.IsBalance)
                worst = Math.Max(worst, s.Snapshot.Windows.Count > 0 ? s.Snapshot.Windows.Max(w => w.Pct) : 0);
            if (s.LastError != null) anyError = true;
        }
        var color = worst >= 0.95 ? Drawing.Color.FromArgb(229, 72, 77)
                  : worst >= 0.8 ? Drawing.Color.FromArgb(232, 139, 0)
                  : Drawing.Color.FromArgb(77, 107, 254);

        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new Drawing.SolidBrush(color);
            g.FillRectangle(brush, 3, 18, 7, 11);
            g.FillRectangle(brush, 12, 11, 7, 18);
            g.FillRectangle(brush, 21, 4, 7, 25);
            if (anyError)
            {
                using var red = new Drawing.SolidBrush(Drawing.Color.FromArgb(229, 72, 77));
                g.FillEllipse(red, 0, 0, 9, 9);
            }
        }
        var handle = bmp.GetHicon();
        var icon = Drawing.Icon.FromHandle(handle);
        if (_tray != null) _tray.Icon = icon;
        if (_trayIconHandle != IntPtr.Zero) DestroyIcon(_trayIconHandle);
        _trayIcon?.Dispose();
        _trayIcon = icon;
        _trayIconHandle = handle;

        // Tooltip：各源摘要（NotifyIcon 限 63 字符）
        var parts = new List<string>();
        foreach (var s in OrderedSources())
        {
            if (!IsVisible(s) || s.Snapshot == null) continue;
            var snap = s.Snapshot;
            if (snap.IsBalance) parts.Add($"{s.DisplayName} {snap.CurrencySymbol}{snap.TotalText}");
            else if (snap.Windows.Count > 0)
                parts.Add($"{s.DisplayName} {snap.Windows.Max(w => w.Pct) * 100:0}%");
        }
        var text = parts.Count > 0 ? string.Join(" · ", parts) : "ZenMonitor · 未配置监控源";
        if (text.Length > 63) text = text[..63];
        if (_tray != null) _tray.Text = text;
    }

    private void OnSourceChanged()
    {
        UpdateTrayIcon();
        if (_panel is { IsVisible: true }) _panel.RebuildCards();
    }

    // ─────────────────────────── 面板 / 设置 ───────────────────────────

    public void TogglePanel()
    {
        if (_panel == null) return;
        if (_panel.IsVisible) _panel.HidePanel();
        else
        {
            _panel.ShowNearTray();
            _ = RefreshAllAsync(force: true); // 打开面板即拉取（Tavily 内置节流）
        }
    }

    public void ShowSettings()
    {
        if (_settings is { IsVisible: true }) { _settings.Activate(); return; }
        _settings = new SettingsWindow(this);
        _settings.Show();
        _settings.Activate();
    }

    public void ReloadConfig()
    {
        Config = AppConfig.Load();
        SyncCustomSources();
        OnSourceChanged();
    }

    public void ApplyConfigChanges()
    {
        SyncCustomSources();
        _nextDue.Clear();
        foreach (var s in Sources.Values)
            if (!IsVisible(s)) s.Invalidate();
        OnSourceChanged();
        _ = RefreshAllAsync(force: true);
    }

    // ─────────────────────────── 刷新调度 ───────────────────────────

    public void TogglePause()
    {
        IsPaused = !IsPaused;
        OnSourceChanged();
    }

    private void ScheduleTick()
    {
        if (IsPaused) return;
        var now = DateTime.Now;
        foreach (var s in OrderedSources())
        {
            if (!IsVisible(s)) continue;
            if (!_nextDue.TryGetValue(s.Id, out var due)) due = DateTime.MinValue;
            if (now < due) continue;
            var period = TimeSpan.FromSeconds(Config.RefreshSeconds * Math.Max(1, Config.Get(s.Id).Multiplier));
            _nextDue[s.Id] = now + period;
            _ = s.FetchAsync(Config);
        }
    }

    public async Task RefreshAllAsync(bool force)
    {
        var tasks = OrderedSources().Where(IsVisible).Select(s => s.FetchAsync(Config));
        await Task.WhenAll(tasks);
        if (force)
        {
            var now = DateTime.Now;
            foreach (var s in Sources.Values)
                _nextDue[s.Id] = now + TimeSpan.FromSeconds(Config.RefreshSeconds * Math.Max(1, Config.Get(s.Id).Multiplier));
        }
    }

    public void ExitApp()
    {
        _scheduler?.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        if (_trayIconHandle != IntPtr.Zero) { DestroyIcon(_trayIconHandle); _trayIconHandle = IntPtr.Zero; }
        _panel?.Close();
        _settings?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new App();
        app.Run();
    }
}