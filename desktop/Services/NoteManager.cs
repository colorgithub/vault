using System.IO;
using System.Windows;
using System.Windows.Threading;

using MemoVaultNote.Models;

using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

// WinForms 的隐式 using 会带进同名的 Application，这里明确用 WPF 的
using Application = System.Windows.Application;

namespace MemoVaultNote.Services;

/// <summary>
/// 便签窗口的管理者：拉数据、开/关窗口、分发更新。
///
/// 一条备忘录对应一个独立窗口，窗口位置按备忘录 id 记住 —— 这样「周三晚作业」
/// 永远出现在你上次放它的地方，哪怕中间被别的备忘录挤出列表又回来。
/// </summary>
public sealed class NoteManager
{
    /// <summary>没有任何备忘录时，用这个 key 显示一张占位便签。</summary>
    private const string EmptyKey = "__empty__";

    private readonly AppConfig _config;
    private readonly ApiClient _api = new();
    private readonly RealtimeClient _realtime = new();
    private readonly DispatcherTimer _timer = new();
    private readonly Dictionary<string, NoteWindow> _windows = new();
    private readonly HashSet<string> _hidden = new();
    private readonly CancellationTokenSource _lifetime = new();

    private List<Memo> _memos = new();
    private bool _loading;
    private string? _error;
    private Forms.NotifyIcon? _tray;

    public NoteManager()
    {
        _config = AppConfig.Load();

        _timer.Tick += async (_, _) => await RefreshAsync();

        _realtime.Changed += () =>
            Application.Current.Dispatcher.Invoke(() => _ = RefreshAsync());
        _realtime.ConnectionChanged += connected =>
            Application.Current.Dispatcher.Invoke(() => UpdateLive(connected));
    }

    public AppConfig Config => _config;

    public bool RealtimeConnected => _realtime.IsConnected;

    public async void Start()
    {
        InitTray();
        RestartTimer();
        _realtime.Start(_config.BaseUrl, _config.ApiKey);
        await RefreshAsync();
    }

    /* -------------------------------- 托盘 -------------------------------- */

    /// <summary>
    /// 程序不在任务栏露面，靠托盘图标兜底：便签全被隐藏后，还能从这里找回来。
    /// </summary>
    private void InitTray()
    {
        if (_tray is not null) return;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示全部便签", null, (_, _) => ShowAllAndActivate());
        menu.Items.Add("设置…", null, (_, _) => OpenSettings(null));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Quit());

        _tray = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "MemoVault 便签",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowAllAndActivate();
    }

    private static Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(path)) return new Drawing.Icon(path);
        }
        catch
        {
            /* 退回系统图标 */
        }

        return Drawing.SystemIcons.Application;
    }

    public void ShowAllAndActivate()
    {
        ShowAll();

        foreach (var window in _windows.Values)
        {
            try
            {
                window.Activate();
            }
            catch
            {
                /* 窗口正在关闭 */
            }
        }
    }

    /* -------------------------------- 数据 -------------------------------- */

    public async Task RefreshAsync()
    {
        if (_loading) return;

        _loading = true;
        try
        {
            var data = await _api.FetchMemosAsync(_config.BaseUrl, _config.ApiKey, _lifetime.Token);
            _memos = data.Memos;
            _error = null;
        }
        catch (OperationCanceledException)
        {
            // 正在退出
        }
        catch (ApiException ex) when (ex.StatusCode == 401)
        {
            _error = "API 密钥无效或已被撤销，右键 → 设置 换一把。";
        }
        catch (ApiException ex)
        {
            _error = ex.Message;
        }
        catch (Exception ex)
        {
            _error = "连不上服务器：" + ex.Message;
        }
        finally
        {
            _loading = false;
            SyncWindows();
            foreach (var window in _windows.Values) window.ShowError(_error);
        }
    }

    /* -------------------------------- 窗口 -------------------------------- */

    private void SyncWindows()
    {
        var visible = _memos
            .Where(memo => !_hidden.Contains(memo.Id))
            .Take(Math.Clamp(_config.VisibleCount, 1, 10))
            .ToList();

        var targets = new List<(string Key, Memo? Memo)>();
        if (visible.Count == 0)
        {
            targets.Add((EmptyKey, null));
        }
        else
        {
            foreach (var memo in visible) targets.Add((memo.Id, memo));
        }

        // 不再需要的窗口先关掉（备忘录被删 / 掉出前 N 条 / 被隐藏）
        foreach (var key in _windows.Keys.ToList())
        {
            if (targets.Any(t => t.Key == key)) continue;
            _windows[key].CloseQuietly();
            _windows.Remove(key);
        }

        for (var i = 0; i < targets.Count; i++)
        {
            var (key, memo) = targets[i];

            if (_windows.TryGetValue(key, out var existing))
            {
                existing.SetMemo(memo);
                continue;
            }

            var window = new NoteWindow(this, key, memo, isPrimary: i == 0);
            PlaceWindow(window, key, i);
            _windows[key] = window;
            window.Show();
            window.UpdateLive(RealtimeConnected);
            window.ShowError(_error);
        }
    }

    private void PlaceWindow(NoteWindow window, string key, int slot)
    {
        var work = SystemParameters.WorkArea;

        if (_config.Positions.TryGetValue(key, out var saved))
        {
            window.Left = Math.Clamp(saved.Left, work.Left - 80, work.Right - 80);
            window.Top = Math.Clamp(saved.Top, work.Top, work.Bottom - 80);
            return;
        }

        // 第一次出现：从右上角往下排，用户拖过之后就以拖动位置为准
        var baseLeft = _config.Left ?? (work.Right - 404);
        var baseTop = _config.Top ?? (work.Top + 40);

        window.Left = Math.Clamp(baseLeft, work.Left, work.Right - 120);
        window.Top = Math.Clamp(baseTop + slot * 236, work.Top, work.Bottom - 120);
    }

    public void RememberPosition(string key, double left, double top)
    {
        if (double.IsNaN(left) || double.IsNaN(top)) return;
        _config.Positions[key] = new NotePosition { Left = left, Top = top };
    }

    /// <summary>这张便签上次被拖出来的尺寸；null 表示还没手动调过（按内容自适应高度）。</summary>
    public NoteSize? SizeOf(string key) =>
        _config.Sizes.TryGetValue(key, out var size) ? size : null;

    public void RememberSize(string key, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        _config.Sizes[key] = new NoteSize { Width = width, Height = height };
    }

    public void SaveConfig() => _config.Save();

    /// <summary>这张便签自选的颜色；null 表示跟随备忘录标签。</summary>
    public string? ColorOverride(string key) =>
        _config.Colors.TryGetValue(key, out var color) ? color : null;

    /// <summary>记住单张便签的颜色（立刻落盘）。传 null 恢复跟随标签。</summary>
    public void SetColor(string key, string? colorKey)
    {
        if (string.IsNullOrEmpty(colorKey))
        {
            _config.Colors.Remove(key);
        }
        else
        {
            _config.Colors[key] = colorKey;
        }

        _config.Save();
    }

    public void HideNote(NoteWindow window)
    {
        // 允许全部隐藏：托盘图标还在，双击或右键「显示全部便签」就能找回来
        _hidden.Add(window.Key);
        SyncWindows();
    }

    public void ShowAll()
    {
        _hidden.Clear();
        SyncWindows();
    }

    public void UpdateLive(bool connected)
    {
        foreach (var window in _windows.Values) window.UpdateLive(connected);
    }

    /* -------------------------------- 配置 -------------------------------- */

    public void OpenSettings(Window? owner)
    {
        var dialog = new SettingsWindow(_config.Clone());
        if (owner is not null)
        {
            dialog.Owner = owner;
        }
        else
        {
            // 从托盘打开时没有父窗口，居中显示
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        var updated = dialog.Result;
        _config.BaseUrl = updated.BaseUrl;
        _config.ApiKey = updated.ApiKey;
        _config.RefreshMinutes = updated.RefreshMinutes;
        _config.VisibleCount = updated.VisibleCount;
        _config.Topmost = updated.Topmost;
        _config.AutoStart = updated.AutoStart;
        _config.CardOpacity = updated.CardOpacity;
        _config.Normalize();
        _config.Save();

        AutoStart.Apply(_config.AutoStart);
        ApplyTopmost();
        RestartTimer();

        _realtime.Start(_config.BaseUrl, _config.ApiKey);

        SyncWindows();
        _ = RefreshAsync();
    }

    public void ApplyTopmost()
    {
        foreach (var window in _windows.Values) window.ApplyConfig();
    }

    private void RestartTimer()
    {
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMinutes(_config.RefreshMinutes);
        _timer.Start();
    }

    /* -------------------------------- 退出 -------------------------------- */

    public void Quit()
    {
        try
        {
            _lifetime.Cancel();
            _realtime.Dispose();
            _config.Save();

            foreach (var window in _windows.Values.ToList())
            {
                // 正在关的那张已经在 Closed 里了，再 Close 一次会抛
                try
                {
                    if (window.IsLoaded) window.CloseQuietly();
                }
                catch
                {
                    /* 已关闭 */
                }
            }

            _windows.Clear();

            if (_tray is not null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }

            _api.Dispose();
        }
        finally
        {
            Application.Current.Shutdown();
        }
    }
}
