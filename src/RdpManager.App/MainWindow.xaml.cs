using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using RdpManager.App.Rdp;
using RdpManager.App.Services;
using RdpManager.App.ViewModels;
using RdpManager.App.Views;
using RdpManager.Core.Models;
using RdpManager.Core.Rdp;
using RdpManager.Core.Security;
using RdpManager.Core.Services;
using RdpManager.Core.Transfer;

namespace RdpManager.App;

public partial class MainWindow : Window
{
    private readonly AuthService _auth;
    private readonly UiPreferences _prefs;
    private VaultSession _session;
    private ConnectionStore _store;

    private readonly ObservableCollection<ConnectionEntry> _connections = new();
    private readonly ObservableCollection<SessionTabVm> _sessions = new();
    private readonly Dictionary<string, AxMsRdpClient> _clients = new();

    private readonly System.Windows.Forms.Panel _rdpPanel = new()
    {
        Dock = System.Windows.Forms.DockStyle.Fill,
        BackColor = System.Drawing.Color.Black,
    };

    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _autoLockTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    private ConnectionProfile? _editingOriginal;
    private string _editorColor = Palette.ConnectionColors[0];
    private Action<string>? _promptCallback;
    private Func<string, string, string?>? _passphraseCallback;
    private SessionTabVm? _contextTab;
    private ConnectionEntry? _contextConnection;
    private NoteWindow? _noteWindow;
    private string? _noteProfileId;
    private string? _overlayKind;
    private bool _locked;
    private bool _immersive;
    private WindowState _restoreState = WindowState.Normal;
    private double _lastSidebarWidth = 272;

    private WinForms.NotifyIcon? _trayIcon;
    private WinForms.ContextMenuStrip? _trayMenu;
    private Drawing.Icon? _trayIconImage;
    private bool _ownsTrayIconImage;
    private bool _trayTipShown;
    private bool _exiting;

    public ObservableCollection<SessionTabVm> Sessions => _sessions;

    public ObservableCollection<ConnectionEntry> Connections => _connections;

    public MainWindow(AuthService auth, VaultSession session, UiPreferences prefs)
    {
        _auth = auth;
        _prefs = prefs;
        _session = session;
        _store = new ConnectionStore(session);
        InitializeComponent();
        DataContext = this;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateLanguageButtons();
        UpdateAutoLockButtons();
        UpdateMaxButton();
        UpdateDataInfo();
        foreach (var s in _sessions)
        {
            s.RefreshLocalization();
        }
        RefreshConnections();
        UpdateSessionToolbar();
        RefreshTrayTexts();
        if (_overlayKind == "about")
        {
            ShowAbout();
        }
        SetStatus(Loc.T("就绪"));
    }

    private void RefreshTrayTexts()
    {
        if (_trayMenu is not null && _trayMenu.Items.Count >= 3)
        {
            _trayMenu.Items[0].Text = Loc.T("显示主窗口");
            _trayMenu.Items[2].Text = Loc.T("退出");
        }
        if (_trayIcon is not null)
        {
            _trayIcon.Text = Loc.T("远程桌面中心");
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        RdpHost.Child = _rdpPanel;
        _lastSidebarWidth = Math.Clamp(_prefs.SidebarWidth, 200, 480);
        SidebarColumn.Width = new GridLength(_lastSidebarWidth);
        EdResolution.ItemsSource = ResolutionPresets.All;
        RefreshConnections();
        UpdateSessionArea();
        UpdateThemeButtons();
        UpdateLanguageButtons();
        UpdateAutoLockButtons();
        UpdateDataInfo();
        UpdateMaxButton();
        InitializeTrayIcon();
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            SetStatus(Loc.T("就绪"));
        };
        _autoLockTimer.Tick += AutoLockTimer_Tick;
        _autoLockTimer.Start();
        SetStatus(Loc.T("已解锁 · 点击左侧连接即可自动登录"));
    }

    // ───────────── 会话管理 ─────────────

    private void OpenConnection(ConnectionProfile profile)
    {
        if (_locked)
        {
            return;
        }

        if (!profile.Enabled)
        {
            SetErrorStatus(Loc.Format("「{0}」已停用，请先打开左侧开关再连接。", profile.EffectiveName));
            return;
        }

        var existing = _sessions.FirstOrDefault(s => s.ProfileId == profile.Id);
        if (existing is not null)
        {
            ActivateSession(existing);
            return;
        }

        var tab = new SessionTabVm(profile.Id, profile.EffectiveName, profile.Host + ":" + profile.Port,
            Palette.Brush(Palette.Normalize(profile.Color)));
        tab.PropertyChanged += Tab_PropertyChanged;
        _sessions.Add(tab);
        UpdateConnectionStates();
        SetOverlay(null, updateArea: false);
        UpdateSessionArea();
        SetStatus(Loc.Format("正在连接 {0} …", tab.Title));
        AttachClient(tab, profile);
    }

    /// <summary>会话状态或激活状态变化时，同步左侧连接列表的「已开机 / 当前」标记。</summary>
    private void Tab_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionTabVm.State) or nameof(SessionTabVm.IsActive))
        {
            UpdateConnectionStates();
        }
    }

    /// <summary>把会话的打开/激活/连接状态同步到左侧连接列表（与顶部标签栏保持一致）。</summary>
    private void UpdateConnectionStates()
    {
        var active = _sessions.FirstOrDefault(s => s.IsActive);
        foreach (var entry in _connections)
        {
            var tab = _sessions.FirstOrDefault(s => s.ProfileId == entry.Id);
            entry.IsOpen = tab is not null;
            entry.IsActive = tab is not null && ReferenceEquals(tab, active);
            entry.StateBrush = tab?.StateBrush ?? Palette.Brush("#8A94A6");
            entry.StateText = tab?.StateText ?? "";
        }
    }

    /// <summary>为一个标签创建全新的 ActiveX 实例（加入面板、接线事件、配置并连接）。</summary>
    private void AttachClient(SessionTabVm tab, ConnectionProfile profile)
    {
        EnsurePanelReady(() =>
        {
            if (!_sessions.Contains(tab))
            {
                return;
            }

            try
            {
                var client = new AxMsRdpClient { Dock = System.Windows.Forms.DockStyle.Fill };
                _rdpPanel.Controls.Add(client);
                client.CreateControl();
                _clients[tab.ProfileId] = client;
                WireEvents(tab, client);
                ApplyProfileToClient(client, profile);
                client.ConnectRdp();
                ActivateSession(tab);
            }
            catch (Exception ex)
            {
                tab.State = SessionState.Error;
                tab.Message = Loc.T("无法启动会话：") + ex.Message;
                SetErrorStatus(tab.Title + "：" + tab.Message);
            }
        });
    }

    /// <summary>断开并从面板移除、释放某个连接对应的 ActiveX 实例（若存在）。</summary>
    private void ReleaseClient(string profileId)
    {
        if (!_clients.Remove(profileId, out var client))
        {
            return;
        }

        try
        {
            client.DisconnectRdp();
        }
        catch
        {
            // 忽略
        }

        try
        {
            _rdpPanel.Controls.Remove(client);
            client.Dispose();
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>确保 WinForms 容器已创建句柄（WindowsFormsHost 在首次可见并由布局创建子窗口后才就绪）。</summary>
    private void EnsurePanelReady(Action then)
    {
        if (RdpHost.Visibility != Visibility.Visible)
        {
            RdpHost.Visibility = Visibility.Visible;
        }

        var attempts = 0;
        void Try()
        {
            if (_rdpPanel.IsHandleCreated)
            {
                then();
                return;
            }

            if (++attempts > 60)
            {
                SetErrorStatus(Loc.T("无法创建远程桌面显示区域，请重启应用后重试。"));
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Try));
        }

        Try();
    }

    private void ApplyProfileToClient(AxMsRdpClient client, ConnectionProfile p)
    {
        var spec = new RdpSessionSpec
        {
            Host = p.Host,
            Port = p.Port <= 0 ? 3389 : p.Port,
            UserName = p.UserName,
            Domain = p.Domain,
            Password = p.Password,
            AutoLogon = p.AutoLogon,
            DesktopWidth = p.DesktopWidth,
            DesktopHeight = p.DesktopHeight,
            RedirectClipboard = p.RedirectClipboard,
            RedirectAudio = p.RedirectAudio && !p.PerfDisableRedirection,
            RedirectDrives = p.RedirectDrives && !p.PerfDisableRedirection,
            RedirectPrinters = p.RedirectPrinters && !p.PerfDisableRedirection,
            RedirectSmartCards = p.RedirectSmartCards && !p.PerfDisableRedirection,
            EnableAutoReconnect = p.EnableAutoReconnect,
            ConnectToAdministerServer = p.ConnectToAdministerServer,
            ColorDepth = p.PerfColorDepth16 ? 16 : 32,
            DisableBitmapCache = p.PerfDisableBitmapCache,
            DisableVisualEffects = p.PerfDisableVisualEffects,
        };
        client.Configure(spec);
    }

    private void WireEvents(SessionTabVm tab, AxMsRdpClient client)
    {
        client.Connecting += (_, _) =>
        {
            tab.State = SessionState.Connecting;
            tab.Message = null;
        };
        client.Connected += (_, _) =>
        {
            tab.State = SessionState.Connected;
            tab.Message = null;
            if (tab.IsActive)
            {
                SetStatus(Loc.T("已连接：") + tab.Title);
            }
        };
        client.LoginComplete += (_, _) =>
        {
            tab.State = SessionState.Connected;
            tab.Message = null;
        };
        client.Disconnected += (_, reason) =>
        {
            if (!_clients.ContainsKey(tab.ProfileId))
            {
                return; // 正在主动关闭
            }

            tab.State = SessionState.Disconnected;
            tab.Message = DescribeDisconnect(reason);
            if (tab.IsActive)
            {
                SetErrorStatus(tab.Title + "：" + Loc.T(tab.Message ?? "") + Loc.T("（右键标签可重新连接）"));
            }
        };
        client.FatalError += (_, code) =>
        {
            tab.State = SessionState.Error;
            tab.Message = Loc.Format("连接失败（错误码 {0}）。请检查主机地址、端口与网络。", code);
            if (tab.IsActive)
            {
                SetErrorStatus(tab.Title + "：" + tab.Message);
            }
        };
        client.LogonError += (_, code) =>
        {
            tab.Message = Loc.Format("登录失败（错误码 {0}），请检查用户名、域与密码。", code);
            if (tab.IsActive)
            {
                SetErrorStatus(tab.Title + "：" + tab.Message);
            }
        };
        client.AutoReconnecting += (_, _) => tab.State = SessionState.Reconnecting;
        client.AutoReconnected += (_, _) =>
        {
            tab.State = SessionState.Connected;
            tab.Message = null;
        };
        client.EnterFullScreenMode += (_, _) =>
        {
            if (!_immersive)
            {
                SetImmersive(true);
            }
        };
        client.LeaveFullScreenMode += (_, _) =>
        {
            if (_immersive)
            {
                SetImmersive(false);
            }
        };
    }

    private static string DescribeDisconnect(int reason) => reason switch
    {
        0 => Loc.T("已断开连接"),
        1 => Loc.T("远程会话已注销"),
        2 => Loc.T("服务器断开了连接"),
        3 => Loc.T("网络连接中断"),
        5 => Loc.T("会话被其他连接接管"),
        516 => Loc.T("无法连接到远程主机，请检查地址、端口和网络"),
        1030 => Loc.T("凭据无效或登录被拒绝"),
        _ => Loc.Format("连接已断开（原因代码 {0}）", reason),
    };

    private void ActivateSession(SessionTabVm tab)
    {
        foreach (var s in _sessions)
        {
            s.IsActive = ReferenceEquals(s, tab);
        }

        UpdateConnectionStates();
        UpdateSessionToolbar();

        if (_clients.TryGetValue(tab.ProfileId, out var client))
        {
            try
            {
                if (client.IsHandleCreated)
                {
                    client.BringToFront();
                    client.EnsureInputFocus();
                }
            }
            catch
            {
                // 忽略焦点异常
            }
        }
    }

    /// <summary>
    /// 重新连接：释放旧的 ActiveX 实例并按最新配置重建一个新实例（与“关掉左侧开关再打开”的路径一致）。
    /// 直接在旧实例上 Disconnect 后立刻 Connect 会失败甚至白屏，因此这里始终重建控件；
    /// 标签位置、激活状态保持不变。
    /// </summary>
    private void ReconnectTab(SessionTabVm tab)
    {
        var profile = _store.Find(tab.ProfileId);
        if (profile is null || !_sessions.Contains(tab))
        {
            return;
        }

        if (!profile.Enabled)
        {
            SetErrorStatus(Loc.Format("「{0}」已停用，请先打开左侧开关再连接。", profile.EffectiveName));
            return;
        }

        RefreshTabFromProfile(tab, profile);
        ReleaseClient(tab.ProfileId);
        tab.State = SessionState.Connecting;
        tab.Message = null;
        SetOverlay(null, updateArea: false);
        UpdateSessionArea();
        AttachClient(tab, profile);
        SetStatus(Loc.Format("正在重新连接 {0} …", tab.Title));
    }

    private void DisconnectTab(SessionTabVm tab)
    {
        if (_clients.TryGetValue(tab.ProfileId, out var client))
        {
            try
            {
                client.DisconnectRdp();
            }
            catch
            {
                // 忽略
            }
        }

        tab.State = SessionState.Disconnected;
        tab.Message = Loc.T("已手动断开，可右键重新连接");
    }

    private void CloseSession(SessionTabVm tab)
    {
        var idx = _sessions.IndexOf(tab);
        ReleaseClient(tab.ProfileId);
        tab.PropertyChanged -= Tab_PropertyChanged;
        _sessions.Remove(tab);
        UpdateConnectionStates();
        if (_sessions.Count > 0)
        {
            var next = _sessions[Math.Min(Math.Max(idx, 0), _sessions.Count - 1)];
            ActivateSession(next);
        }

        UpdateSessionArea();
        if (_sessions.Count == 0)
        {
            SetStatus(Loc.T("所有会话已关闭"));
        }
    }

    private void CloseAllSessions()
    {
        foreach (var tab in _sessions.ToList())
        {
            CloseSession(tab);
        }
    }

    private void SetOverlay(string? kind, bool updateArea = true)
    {
        _overlayKind = kind;
        EditorOverlay.Visibility = kind == "editor" ? Visibility.Visible : Visibility.Collapsed;
        SettingsOverlay.Visibility = kind == "settings" ? Visibility.Visible : Visibility.Collapsed;
        PromptOverlay.Visibility = kind == "prompt" ? Visibility.Visible : Visibility.Collapsed;
        PassphraseOverlay.Visibility = kind == "passphrase" ? Visibility.Visible : Visibility.Collapsed;
        AboutOverlay.Visibility = kind == "about" ? Visibility.Visible : Visibility.Collapsed;
        if (!updateArea)
        {
            return;
        }

        UpdateSessionArea();
        if (kind is null)
        {
            var active = _sessions.FirstOrDefault(s => s.IsActive);
            if (active is not null && _clients.TryGetValue(active.ProfileId, out var c) && c.IsHandleCreated)
            {
                try
                {
                    c.BringToFront();
                    c.EnsureInputFocus();
                }
                catch
                {
                    // 忽略
                }
            }
        }
    }

    private void UpdateSessionArea()
    {
        var hasSessions = _sessions.Count > 0;
        var overlayOpen = _overlayKind is not null;
        RdpHost.Visibility = hasSessions && !overlayOpen ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = !hasSessions && !overlayOpen ? Visibility.Visible : Visibility.Collapsed;
        SessionToolbar.Visibility = hasSessions && !overlayOpen ? Visibility.Visible : Visibility.Collapsed;
        if (hasSessions)
        {
            UpdateSessionToolbar();
        }
    }

    /// <summary>同步会话工具条：当前标签的名称/颜色/地址，以及分辨率下拉框的当前选中项。</summary>
    private void UpdateSessionToolbar()
    {
        var tab = _sessions.FirstOrDefault(s => s.IsActive);
        if (tab is null)
        {
            return;
        }

        ActiveDot.Background = tab.ColorBrush;
        ActiveSessionText.Text = tab.Title;
        var profile = _store.Find(tab.ProfileId);
        ActiveSessionEndpoint.Text = profile is null ? "" : profile.Host + ":" + profile.Port;
        if (profile is null)
        {
            return;
        }

        var current = ResolutionPresets.ForSize(profile.DesktopWidth, profile.DesktopHeight);
        var options = ResolutionPresets.OptionsIncluding(profile.DesktopWidth, profile.DesktopHeight);
        SessionResolution.ItemsSource = options;
        SessionResolution.SelectedItem = options.FirstOrDefault(o => o.Width == current.Width && o.Height == current.Height) ?? current;
    }

    /// <summary>把下拉框选中的分辨率应用到当前会话：先尝试热切换，不支持则保存配置并重连。</summary>
    private void ApplySessionResolution_Click(object sender, RoutedEventArgs e)
    {
        var tab = _sessions.FirstOrDefault(s => s.IsActive);
        if (tab is null || SessionResolution.SelectedItem is not ResolutionOption option)
        {
            return;
        }

        var profile = _store.Find(tab.ProfileId);
        if (profile is null)
        {
            return;
        }

        if (profile.DesktopWidth == option.Width && profile.DesktopHeight == option.Height)
        {
            SetStatus(Loc.T("当前连接已使用该分辨率：") + option.Label);
            return;
        }

        try
        {
            var updated = profile.Clone();
            updated.DesktopWidth = option.Width;
            updated.DesktopHeight = option.Height;
            _store.Update(updated);
        }
        catch (Exception ex)
        {
            SetErrorStatus(Loc.T("保存分辨率失败：") + ex.Message);
            return;
        }

        // 分辨率变更后始终重建会话控件来应用新尺寸（热切换在部分服务端上会导致白屏，已弃用）
        ReconnectTab(tab);
        SetStatus(Loc.T("分辨率已保存为 ") + option.Label + Loc.T("，正在重新连接以应用…"));
        UpdateSessionToolbar();
    }

    private void CycleTab(int delta)
    {
        if (_sessions.Count == 0)
        {
            return;
        }

        var current = _sessions.ToList().FindIndex(s => s.IsActive);
        var next = ((current < 0 ? 0 : current) + delta + _sessions.Count) % _sessions.Count;
        ActivateSession(_sessions[next]);
    }

    private static void RefreshTabFromProfile(SessionTabVm tab, ConnectionProfile profile)
    {
        tab.Title = profile.EffectiveName;
        tab.ColorBrush = Palette.Brush(Palette.Normalize(profile.Color));
    }

    private void UpdateOpenTabsFromStore()
    {
        foreach (var tab in _sessions)
        {
            var profile = _store.Find(tab.ProfileId);
            if (profile is not null)
            {
                RefreshTabFromProfile(tab, profile);
            }
            else
            {
                var fallback = tab.Title + Loc.T("（已删除）");
                tab.Title = fallback;
            }
        }

        UpdateSessionToolbar();
    }

    // ───────────── 状态栏提示 ─────────────

    private void SetStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary");
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void SetErrorStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Brush.Danger");
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    // ───────────── 窗口外框 / 标题栏 ─────────────

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // 忽略拖动异常
            }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    /// <summary>右上角“×”：隐藏到系统托盘并保持会话连接，只有托盘右键“退出”才真正退出。</summary>
    private void Close_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        UpdateMaxButton();
        if (WindowState != WindowState.Minimized)
        {
            ScheduleActiveRdpFocus();
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // 从任务栏/托盘还原后把焦点交还给当前 RDP 会话，避免第一次点击被本地聚焦吞掉
        ScheduleActiveRdpFocus();
    }

    /// <summary>在当前激活/还原流程结束后，把键盘焦点交给当前会话的 RDP 控件。</summary>
    private void ScheduleActiveRdpFocus()
    {
        if (_locked || _overlayKind is not null)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusActiveRdpClient));
    }

    private void FocusActiveRdpClient()
    {
        if (_locked || _overlayKind is not null || WindowState == WindowState.Minimized || !IsActive)
        {
            return;
        }

        var active = _sessions.FirstOrDefault(s => s.IsActive);
        if (active is null || !_clients.TryGetValue(active.ProfileId, out var client))
        {
            return;
        }

        try
        {
            if (RdpHost.Visibility != Visibility.Visible || !client.IsHandleCreated)
            {
                return;
            }

            client.BringToFront();
            client.EnsureInputFocus();
        }
        catch
        {
            // 忽略焦点异常
        }
    }

    // ───────────── 系统托盘（最小化到托盘 / 右键退出） ─────────────

    private void InitializeTrayIcon()
    {
        if (_trayIcon is not null)
        {
            return;
        }

        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
            if (stream is not null)
            {
                using (stream)
                {
                    _trayIconImage = new Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
                    _ownsTrayIconImage = true;
                }
            }
            else
            {
                _trayIconImage = Drawing.SystemIcons.Application;
            }

            _trayMenu = new WinForms.ContextMenuStrip();
            var showItem = new WinForms.ToolStripMenuItem(Loc.T("显示主窗口"))
            {
                Font = new Drawing.Font(_trayMenu.Font, Drawing.FontStyle.Bold),
            };
            showItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
            var exitItem = new WinForms.ToolStripMenuItem(Loc.T("退出"));
            exitItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication));
            _trayMenu.Items.Add(showItem);
            _trayMenu.Items.Add(new WinForms.ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = _trayIconImage,
                Text = Loc.T("远程桌面中心"),
                ContextMenuStrip = _trayMenu,
                Visible = true,
            };
            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                }
            };
        }
        catch
        {
            DisposeTrayIcon();
        }
    }

    /// <summary>隐藏窗口到托盘，保留会话、自动锁定计时器与解锁状态。</summary>
    private void HideToTray()
    {
        if (_exiting || _locked)
        {
            return;
        }

        _noteWindow?.Hide();
        Hide();
        if (!_trayTipShown && _trayIcon is not null)
        {
            _trayTipShown = true;
            try
            {
                _trayIcon.ShowBalloonTip(2500, Loc.T("远程桌面中心"), Loc.T("已最小化到托盘，右键托盘图标选择“退出”可完全退出程序。"), WinForms.ToolTipIcon.Info);
            }
            catch
            {
                // 忽略系统通知失败
            }
        }
    }

    private void RestoreFromTray()
    {
        if (_exiting || _locked)
        {
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (_noteWindow is not null && !_noteWindow.IsVisible)
        {
            _noteWindow.Show();
        }

        Activate();
        Focus();
        ScheduleActiveRdpFocus();
    }

    /// <summary>真正退出：关闭窗口（触发会话释放与数据清理）并结束应用进程。</summary>
    private void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        DisposeTrayIcon();
        try
        {
            Close();
        }
        catch
        {
            // 忽略关闭异常，继续结束进程
        }

        Application.Current?.Shutdown();
    }

    internal void DisposeTrayIcon()
    {
        try
        {
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
        }
        catch
        {
            // 忽略
        }

        try
        {
            _trayMenu?.Dispose();
        }
        catch
        {
            // 忽略
        }

        _trayMenu = null;
        if (_ownsTrayIconImage)
        {
            try
            {
                _trayIconImage?.Dispose();
            }
            catch
            {
                // 忽略
            }
        }

        _trayIconImage = null;
        _ownsTrayIconImage = false;
    }

    private void UpdateMaxButton()
    {
        if (MaxBtn is null)
        {
            return;
        }

        MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaxBtn.ToolTip = Loc.T(WindowState == WindowState.Maximized ? "还原" : "最大化");
    }

    private void Lock_Click(object sender, RoutedEventArgs e) => LockNow();

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        var hide = Sidebar.Visibility == Visibility.Visible;
        if (hide && SidebarColumn.ActualWidth > 0)
        {
            _lastSidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 200, 520);
        }

        Sidebar.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        SidebarSplitter.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.MinWidth = hide ? 0 : 200;
        SidebarColumn.Width = hide ? new GridLength(0) : new GridLength(_lastSidebarWidth);
    }

    // ───────────── 锁定 / 自动锁定 ─────────────

    private void LockNow()
    {
        if (_locked)
        {
            return;
        }

        _locked = true;
        _autoLockTimer.Stop();
        CloseNoteWindow();
        SetOverlay(null);
        CloseAllSessions();
        _session.Dispose();
        Hide();

        var unlock = new UnlockWindow(_auth, isFirstRun: false);
        unlock.Unlocked += (_, newSession) =>
        {
            _session = newSession;
            _store = new ConnectionStore(newSession);
            _locked = false;
            RefreshConnections();
            _autoLockTimer.Start();
            Show();
            WindowState = _restoreState == WindowState.Minimized ? WindowState.Normal : _restoreState;
            Activate();
            SetStatus(Loc.T("已解锁"));
            unlock.Close();
        };
        unlock.Closed += (_, _) =>
        {
            if (_locked && !_exiting)
            {
                Application.Current.Shutdown();
            }
        };
        unlock.Show();
    }

    private void AutoLockTimer_Tick(object? sender, EventArgs e)
    {
        if (_locked)
        {
            return;
        }

        var minutes = _store.Settings.AutoLockMinutes;
        if (minutes <= 0)
        {
            return;
        }

        if (IdleTime.GetIdleTime() >= TimeSpan.FromMinutes(minutes))
        {
            LockNow();
            SetStatus(Loc.T("已因空闲自动锁定"));
        }
    }

    private void SetImmersive(bool on)
    {
        if (_immersive == on)
        {
            return;
        }

        _immersive = on;
        if (on)
        {
            _restoreState = WindowState;
            TitleRow.Height = new GridLength(0);
            TabRow.Height = new GridLength(0);
            StatusRow.Height = new GridLength(0);
            if (SidebarColumn.ActualWidth > 0)
            {
                _lastSidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 200, 520);
            }

            Sidebar.Visibility = Visibility.Collapsed;
            SidebarSplitter.Visibility = Visibility.Collapsed;
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            WindowState = WindowState.Maximized;
        }
        else
        {
            TitleRow.Height = new GridLength(36);
            TabRow.Height = new GridLength(44);
            StatusRow.Height = new GridLength(26);
            Sidebar.Visibility = Visibility.Visible;
            SidebarSplitter.Visibility = Visibility.Visible;
            SidebarColumn.MinWidth = 200;
            SidebarColumn.Width = new GridLength(_lastSidebarWidth);
            WindowState = _restoreState == WindowState.Minimized ? WindowState.Normal : _restoreState;
        }
    }

    // ───────────── 快捷键 ─────────────

    private static bool IsTyping()
    {
        var focused = Keyboard.FocusedElement;
        return focused is TextBox or PasswordBox;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        switch (e.Key)
        {
            case Key.Escape:
                if (_noteWindow is not null)
                {
                    CloseNoteWindow();
                    e.Handled = true;
                }
                else if (_overlayKind is not null)
                {
                    SetOverlay(null);
                    e.Handled = true;
                }
                else if (_immersive)
                {
                    SetImmersive(false);
                    e.Handled = true;
                }

                return;
            case Key.F11:
                SetImmersive(!_immersive);
                e.Handled = true;
                return;
            case Key.F2 when _overlayKind is null && !IsTyping():
                BeginRenameActiveTab();
                e.Handled = true;
                return;
            case Key.Tab when ctrl:
                CycleTab(shift ? -1 : 1);
                e.Handled = true;
                return;
            case Key.N when ctrl:
                OpenNewConnectionEditor();
                e.Handled = true;
                return;
            case Key.L when ctrl:
                LockNow();
                e.Handled = true;
                return;
            case Key.F when ctrl:
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                return;
            case Key.W when ctrl:
                var active = _sessions.FirstOrDefault(s => s.IsActive);
                if (active is not null)
                {
                    CloseSession(active);
                }

                e.Handled = true;
                return;
            case Key.OemComma when ctrl:
                OpenSettings();
                e.Handled = true;
                return;
            case Key.B when ctrl:
                ToggleSidebar_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
        }

        if (ctrl && e.Key is >= Key.D1 and <= Key.D9)
        {
            var index = e.Key - Key.D1;
            if (index < _sessions.Count)
            {
                ActivateSession(_sessions[index]);
            }

            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CloseNoteWindow();
        DisposeTrayIcon();
        if (Sidebar.Visibility == Visibility.Visible && SidebarColumn.ActualWidth >= 200)
        {
            _prefs.SidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 200, 520);
            _prefs.Save();
        }

        _autoLockTimer.Stop();
        _statusTimer.Stop();
        Loc.LanguageChanged -= OnLanguageChanged;
        CloseAllSessions();
        try
        {
            _session.Dispose();
        }
        catch
        {
            // 忽略
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (_locked || _overlayKind is not null)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            var rdpFiles = files.Where(f => f.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (rdpFiles.Length > 0)
            {
                ImportRdpFiles(rdpFiles);
            }
            else
            {
                SetErrorStatus(Loc.T("仅支持拖入 .rdp 文件"));
            }
        }
    }

    // ───────────── 左侧连接列表 ─────────────

    private void RefreshConnections()
    {
        var keyword = SearchBox.Text?.Trim() ?? "";
        _connections.Clear();
        var items = _store.Connections.Where(c =>
            keyword.Length == 0 ||
            (c.EffectiveName + " " + c.Host + " " + c.UserName + " " + c.Domain).Contains(keyword, StringComparison.OrdinalIgnoreCase));

        foreach (var c in items)
        {
            _connections.Add(ToEntry(c));
        }

        if (_connections.Count == 0)
        {
            ListEmptyText.Visibility = Visibility.Visible;
            ListEmptyText.Text = _store.Connections.Count == 0
                ? "还没有保存的连接。\n点击「新建」创建第一个，或导入 .rdp 文件。"
                : Loc.T("没有匹配「") + keyword + Loc.T("」的连接。");
        }
        else
        {
            ListEmptyText.Visibility = Visibility.Collapsed;
        }

        UpdateConnectionStates();
    }

    private static ConnectionEntry ToEntry(ConnectionProfile c)
    {
        var name = c.EffectiveName;
        var user = string.IsNullOrEmpty(c.Domain) ? c.UserName : c.Domain + (char)92 + c.UserName;
        var detail = (string.IsNullOrEmpty(user) ? Loc.T("未填写用户名") : user) + " · " + c.Host + (c.Port == 3389 ? "" : ":" + c.Port);
        return new ConnectionEntry
        {
            Id = c.Id,
            Name = name,
            Detail = detail,
            Endpoint = c.Host + ":" + c.Port,
            Initial = name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "?",
            ColorBrush = Palette.Brush(Palette.Normalize(c.Color)),
            HasPassword = !string.IsNullOrEmpty(c.Password),
            HasNotes = !string.IsNullOrWhiteSpace(c.Notes),
            Enabled = c.Enabled,
        };
    }

    /// <summary>左侧列表的启用/停用开关：停用会断开并释放该连接的会话（省内存），重新开启前无法连接。</summary>
    private void ConnectionToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ConnectionEntry entry })
        {
            return;
        }

        var profile = _store.Find(entry.Id);
        if (profile is null)
        {
            return;
        }

        var enable = !profile.Enabled;
        if (!_store.SetEnabled(profile.Id, enable))
        {
            return;
        }

        if (!enable)
        {
            var open = _sessions.FirstOrDefault(s => s.ProfileId == profile.Id);
            if (open is not null)
            {
                CloseSession(open);
                SetStatus(Loc.T("已停用「") + profile.EffectiveName + Loc.T("」：已断开会话并释放内存"));
            }
            else
            {
                SetStatus(Loc.T("已停用「") + profile.EffectiveName + Loc.T("」，重新开启前无法连接"));
            }
        }
        else
        {
            SetStatus(Loc.T("已启用「") + profile.EffectiveName + Loc.T("」，点击即可连接"));
        }

        RefreshConnections();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder is null)
        {
            return;
        }

        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_store is not null)
        {
            RefreshConnections();
        }
    }

    private const string ConnDragFormat = "RdpManager.ConnectionId";
    private Point _connDragStart;
    private ConnectionEntry? _connDragCandidate;
    private bool _connDragging;

    /// <summary>按下记录拖拽起点；开关等按钮上的按下不参与拖拽/单击连接（由按钮自己处理）。</summary>
    private void ConnectionCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement card || card.DataContext is not ConnectionEntry entry)
        {
            return;
        }

        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _connDragStart = e.GetPosition(card);
        _connDragCandidate = entry;
        _connDragging = false;
    }

    /// <summary>按住左键移动超过系统阈值 → 开始拖拽排序（松开前不触发连接）。</summary>
    private void ConnectionCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (_connDragCandidate is null || _connDragging || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement card)
        {
            return;
        }

        var pos = e.GetPosition(card);
        if (Math.Abs(pos.X - _connDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _connDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var entry = _connDragCandidate;
        _connDragCandidate = null;
        _connDragging = true;
        try
        {
            DragDrop.DoDragDrop(card, new DataObject(ConnDragFormat, entry.Id), DragDropEffects.Move);
        }
        finally
        {
            _connDragging = false;
            ClearDropIndicator();
        }
    }

    /// <summary>未发生拖拽时的松开 = 单击：打开/切换该连接。</summary>
    private void ConnectionCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var candidate = _connDragCandidate;
        _connDragCandidate = null;
        if (candidate is null || _connDragging)
        {
            return;
        }

        var profile = _store.Find(candidate.Id);
        if (profile is not null)
        {
            OpenConnection(profile);
        }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is ButtonBase)
            {
                return true;
            }

            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : null;
        }

        return false;
    }

    private void ConnectionsList_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ConnDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            UpdateDropIndicator(e.GetPosition(ListHost));
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void ConnectionsList_DragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(ListHost);
        if (pos.X < 0 || pos.Y < 0 || pos.X > ListHost.ActualWidth || pos.Y > ListHost.ActualHeight)
        {
            ClearDropIndicator();
        }
    }

    private void ConnectionsList_Drop(object sender, DragEventArgs e)
    {
        ClearDropIndicator();
        e.Handled = true;
        if (!e.Data.GetDataPresent(ConnDragFormat) || e.Data.GetData(ConnDragFormat) is not string id)
        {
            return;
        }

        var (targetEntry, after) = ResolveDropTarget(e.GetPosition(ListHost));
        var full = _store.Connections;
        var oldIndex = -1;
        for (var i = 0; i < full.Count; i++)
        {
            if (string.Equals(full[i].Id, id, StringComparison.Ordinal))
            {
                oldIndex = i;
                break;
            }
        }

        if (oldIndex < 0)
        {
            return;
        }

        int newIndex;
        if (targetEntry is null)
        {
            newIndex = full.Count - 1; // 拖到空白处 → 移到末尾
        }
        else
        {
            var targetIndex = -1;
            for (var i = 0; i < full.Count; i++)
            {
                if (string.Equals(full[i].Id, targetEntry.Id, StringComparison.Ordinal))
                {
                    targetIndex = i;
                    break;
                }
            }

            if (targetIndex < 0 || targetIndex == oldIndex)
            {
                return;
            }

            newIndex = targetIndex + (after ? 1 : 0);
            if (oldIndex < newIndex)
            {
                newIndex--;
            }
        }

        newIndex = Math.Clamp(newIndex, 0, full.Count - 1);
        if (newIndex == oldIndex)
        {
            return;
        }

        if (_store.Move(id, newIndex))
        {
            RefreshConnections();
            SetStatus(Loc.T("已调整连接顺序"));
        }
    }

    /// <summary>根据列表区域内的坐标找到目标条目以及应插入在其后（After=true）还是其前。</summary>
    private (ConnectionEntry? Entry, bool After) ResolveDropTarget(Point posInHost)
    {
        var container = FindContainerAt(posInHost);
        if (container is null || container.DataContext is not ConnectionEntry entry)
        {
            return (null, false);
        }

        var posInContainer = ListHost.TranslatePoint(posInHost, container);
        return (entry, posInContainer.Y > container.ActualHeight / 2);
    }

    /// <summary>通过命中测试 + ItemsControl 容器查找，找到鼠标坐标下的条目容器（不依赖模板内的命名元素）。</summary>
    private FrameworkElement? FindContainerAt(Point posInHost)
    {
        var current = ListHost.InputHitTest(posInHost) as DependencyObject;
        while (current is not null)
        {
            if (current is ContentPresenter presenter && ItemsControl.ContainerFromElement(ConnectionsList, presenter) is FrameworkElement container)
            {
                return container;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : null;
        }

        return null;
    }

    /// <summary>在目标条目的上/下边缘显示高亮插入线（独立覆盖层，不依赖卡片自身边框）。</summary>
    private void UpdateDropIndicator(Point posInHost)
    {
        var container = FindContainerAt(posInHost);
        if (container is null)
        {
            DropLine.Visibility = Visibility.Collapsed;
            return;
        }

        var topLeft = container.TranslatePoint(new Point(0, 0), DropIndicatorLayer);
        var height = container.ActualHeight;
        if (height <= 0)
        {
            DropLine.Visibility = Visibility.Collapsed;
            return;
        }

        var posInContainer = ListHost.TranslatePoint(posInHost, container);
        var after = posInContainer.Y > height / 2;
        var y = after ? topLeft.Y + height : topLeft.Y;
        var layerWidth = DropIndicatorLayer.ActualWidth;
        var layerHeight = DropIndicatorLayer.ActualHeight;
        if (layerWidth <= 0 || layerHeight <= 0)
        {
            return;
        }

        y = Math.Clamp(y, 2, layerHeight - 2);
        DropLine.Width = Math.Max(0, layerWidth - 12);
        Canvas.SetLeft(DropLine, 6);
        Canvas.SetTop(DropLine, y - DropLine.Height / 2);
        DropLine.Visibility = Visibility.Visible;
    }

    private void ClearDropIndicator()
    {
        if (DropLine is not null)
        {
            DropLine.Visibility = Visibility.Collapsed;
        }
    }

    private void ConnectionCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConnectionEntry entry)
        {
            _contextConnection = entry;
        }
    }

    // ───────────── 节点备注 ─────────────

    private void ConnectionNote_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ConnectionEntry entry })
        {
            OpenNoteWindow(entry.Id);
        }
    }

    private void ConnMenu_Note_Click(object sender, RoutedEventArgs e)
    {
        if (_contextConnection is not null)
        {
            OpenNoteWindow(_contextConnection.Id);
        }
    }

    /// <summary>
    /// 打开单个连接的备注窗口。窗口为非模态，点击主窗口等外部区域不会关闭；
    /// 同一时间只保留一个备注窗口，已有窗口时将其激活，避免多个未保存备注互相覆盖。
    /// </summary>
    private void OpenNoteWindow(string profileId)
    {
        if (_locked)
        {
            return;
        }

        var profile = _store.Find(profileId);
        if (profile is null)
        {
            return;
        }

        if (_noteWindow is not null)
        {
            if (ReferenceEquals(_noteWindow.Owner, this))
            {
                if (!_noteWindow.IsVisible)
                {
                    _noteWindow.Show();
                }

                _noteWindow.FocusNote();
            }

            SetStatus(_noteProfileId == profileId
                ? Loc.T("备注窗口已打开")
                : Loc.T("请先保存或取消当前备注窗口，再打开其他连接的备注"));
            return;
        }

        var window = new NoteWindow(profile.EffectiveName, profile.Notes, text =>
        {
            if (!_store.SetNotes(profileId, text))
            {
                return Loc.T("该连接已不存在，无法保存备注。");
            }

            RefreshConnections();
            var savedName = _store.Find(profileId)?.EffectiveName ?? profile.EffectiveName;
            SetStatus(Loc.T("已保存「") + savedName + Loc.T("」的备注"));
            return null;
        })
        {
            Owner = this,
        };

        _noteWindow = window;
        _noteProfileId = profileId;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_noteWindow, window))
            {
                _noteWindow = null;
                _noteProfileId = null;
            }
        };
        window.Show();
    }

    /// <summary>按“取消”语义关闭备注窗口（用于取消、Esc、锁定与退出）。</summary>
    private void CloseNoteWindow()
    {
        var window = _noteWindow;
        _noteWindow = null;
        _noteProfileId = null;
        if (window is null)
        {
            return;
        }

        try
        {
            window.CancelAndClose();
        }
        catch
        {
            // 窗口已关闭时忽略
        }
    }

    private void ConnMenu_Open_Click(object sender, RoutedEventArgs e)
    {
        var profile = _contextConnection is null ? null : _store.Find(_contextConnection.Id);
        if (profile is not null)
        {
            OpenConnection(profile);
        }
    }

    private void ConnMenu_Rename_Click(object sender, RoutedEventArgs e)
    {
        var entry = _contextConnection;
        var profile = entry is null ? null : _store.Find(entry.Id);
        if (profile is null)
        {
            return;
        }

        ShowPrompt(Loc.T("重命名连接"), Loc.T("留空将使用主机地址作为名称。"), profile.EffectiveName, newName =>
        {
            _store.Rename(profile.Id, newName);
            RefreshConnections();
            UpdateOpenTabsFromStore();
            SetStatus(Loc.T("已重命名：") + _store.Find(profile.Id)?.EffectiveName);
        });
    }

    private void ConnMenu_Edit_Click(object sender, RoutedEventArgs e)
    {
        var profile = _contextConnection is null ? null : _store.Find(_contextConnection.Id);
        if (profile is not null)
        {
            OpenEditor(profile);
        }
    }

    private void ConnMenu_Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var profile = _contextConnection is null ? null : _store.Find(_contextConnection.Id);
        if (profile is null)
        {
            return;
        }

        var copy = profile.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.DisplayName = profile.EffectiveName + Loc.T(" 副本");
        copy.CreatedAt = DateTime.UtcNow;
        copy.UpdatedAt = DateTime.UtcNow;
        _store.Add(copy);
        RefreshConnections();
        SetStatus(Loc.T("已复制连接：") + copy.EffectiveName);
    }

    private void ConnMenu_Export_Click(object sender, RoutedEventArgs e)
    {
        var profile = _contextConnection is null ? null : _store.Find(_contextConnection.Id);
        if (profile is null)
        {
            return;
        }

        var safeName = string.Join("_", profile.EffectiveName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("导出为 .rdp 文件"),
            Filter = Loc.T("远程桌面文件 (*.rdp)|*.rdp"),
            FileName = (safeName.Length == 0 ? profile.Host : safeName) + ".rdp",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, RdpFileCodec.Export(profile), Encoding.Unicode);
            SetStatus(Loc.T("已导出（出于安全考虑不含密码）：") + dialog.FileName);
        }
        catch (Exception ex)
        {
            SetErrorStatus(Loc.T("导出失败：") + ex.Message);
        }
    }

    private void ConnMenu_Delete_Click(object sender, RoutedEventArgs e) => DeleteConnection(_contextConnection?.Id);

    private void DeleteConnection(string? id)
    {
        var profile = id is null ? null : _store.Find(id);
        if (profile is null)
        {
            return;
        }

        var answer = MessageBox.Show(this, "确定要删除连接「" + profile.EffectiveName + "」吗？\n删除后无法恢复。", "删除连接",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        var open = _sessions.FirstOrDefault(s => s.ProfileId == profile.Id);
        if (open is not null)
        {
            CloseSession(open);
        }

        if (_noteProfileId == profile.Id)
        {
            CloseNoteWindow();
        }

        _store.Remove(profile.Id);
        SetOverlay(null);
        RefreshConnections();
        SetStatus(Loc.T("已删除连接：") + profile.EffectiveName);
    }

    /// <summary>一键批量开机：同时打开左侧列表中所有处于开启状态（开关打开）且尚未打开的连接。</summary>
    private void BatchOpenEnabled_Click(object sender, RoutedEventArgs e)
    {
        if (_locked)
        {
            return;
        }

        var targets = _store.Connections.Where(c => c.Enabled).ToList();
        if (targets.Count == 0)
        {
            SetErrorStatus(Loc.T("没有处于开启状态的连接，请先打开左侧开关。"));
            return;
        }

        var opened = 0;
        var alreadyOpen = 0;
        foreach (var profile in targets)
        {
            if (_sessions.Any(s => s.ProfileId == profile.Id))
            {
                alreadyOpen++;
                continue;
            }

            OpenConnection(profile);
            if (_sessions.Any(s => s.ProfileId == profile.Id))
            {
                opened++;
            }
        }

        if (opened > 0)
        {
            SetStatus("已批量打开 " + opened + " 个连接" + (alreadyOpen > 0 ? "（" + alreadyOpen + " 个已打开）" : "") + "，正在同时连接…");
        }
        else
        {
            SetStatus("所有已开启的连接都已打开（共 " + alreadyOpen + " 个）。");
        }
    }

    private void ImportRdp_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 .rdp 文件",
            Filter = "远程桌面文件 (*.rdp)|*.rdp|所有文件 (*.*)|*.*",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            ImportRdpFiles(dialog.FileNames);
        }
    }

    private void ImportRdpFiles(IEnumerable<string> files)
    {
        var valid = new List<ConnectionProfile>();
        var failed = 0;
        foreach (var file in files)
        {
            try
            {
                var content = File.ReadAllText(file);
                var profile = RdpFileCodec.Import(content, Path.GetFileNameWithoutExtension(file));
                if (profile.Validate() is not null)
                {
                    failed++;
                    continue;
                }

                valid.Add(profile);
            }
            catch
            {
                failed++;
            }
        }

        if (valid.Count == 0)
        {
            RefreshConnections();
            SetErrorStatus(Loc.T("导入失败：未找到有效的 .rdp 文件"));
            return;
        }

        // 主机信息（主机地址 + 端口）与现有连接或本次其他文件相同 → 提示用户确认后再跳过
        var split = RdpFileCodec.SplitHostDuplicates(valid, _store.Connections);
        var toImport = valid;
        var skipped = 0;
        if (split.Duplicates.Count > 0)
        {
            var lines = split.Duplicates.Take(8)
                .Select((p, i) => "  " + (i + 1) + ". " + p.EffectiveName + " — " + p.Host + ":" + p.Port)
                .ToList();
            if (split.Duplicates.Count > lines.Count)
            {
                lines.Add("  … 等共 " + split.Duplicates.Count + " 个");
            }

            var message = "检测到 " + split.Duplicates.Count + " 个待导入连接与现有连接（或本次导入的其他文件）主机信息（主机 + 端口）相同：\n\n"
                          + string.Join("\n", lines)
                          + "\n\n是否跳过这些重复项？\n「是」：跳过重复项，只导入其余连接\n「否」：仍然全部导入（可能产生重复连接）\n「取消」：不导入任何连接";
            var answer = MessageBox.Show(this, message, "导入 .rdp 文件 - 发现重复主机",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.Cancel)
            {
                SetStatus("已取消导入");
                return;
            }

            if (answer == MessageBoxResult.Yes)
            {
                toImport = split.NewProfiles;
                skipped = split.Duplicates.Count;
            }
        }

        var ok = 0;
        foreach (var profile in toImport)
        {
            try
            {
                profile.Id = Guid.NewGuid().ToString("N");
                profile.Color = Palette.ConnectionColors[_store.Connections.Count % Palette.ConnectionColors.Length];
                _store.Add(profile);
                ok++;
            }
            catch
            {
                failed++;
            }
        }

        RefreshConnections();
        var summary = new List<string>();
        if (ok > 0)
        {
            summary.Add("已导入 " + ok + " 个连接");
        }

        if (skipped > 0)
        {
            summary.Add("跳过 " + skipped + " 个主机信息相同的重复项");
        }

        if (failed > 0)
        {
            summary.Add(failed + " 个文件无效");
        }

        if (summary.Count == 0)
        {
            summary.Add("没有导入任何连接");
        }

        if (ok > 0 || skipped > 0)
        {
            SetStatus(string.Join("，", summary));
        }
        else
        {
            SetErrorStatus(string.Join("，", summary));
        }
    }

    // ───────────── 顶部标签栏 ─────────────

    private const string TabDragFormat = "RdpManager.SessionProfileId";
    private Point _tabDragStart;
    private SessionTabVm? _tabDragCandidate;
    private bool _tabDragging;

    /// <summary>按下记录拖拽起点（不立即切换，松手未拖动时才激活标签）；双击重命名。</summary>
    private void Tab_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement tabRoot || tabRoot.DataContext is not SessionTabVm tab)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            _tabDragCandidate = null;
            BeginRenameTab(tab);
            e.Handled = true;
            return;
        }

        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        tabRoot.CaptureMouse();
        _tabDragStart = e.GetPosition(tabRoot);
        _tabDragCandidate = tab;
        _tabDragging = false;
    }

    /// <summary>按住左键移动超过系统阈值 → 开始拖拽标签调整顺序（与左侧连接列表一致）。</summary>
    private void Tab_MouseMove(object sender, MouseEventArgs e)
    {
        if (_tabDragCandidate is null || _tabDragging || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement tabRoot)
        {
            return;
        }

        var pos = e.GetPosition(tabRoot);
        if (Math.Abs(pos.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var tab = _tabDragCandidate;
        _tabDragCandidate = null;
        _tabDragging = true;
        if (tabRoot.IsMouseCaptured)
        {
            tabRoot.ReleaseMouseCapture();
        }

        try
        {
            DragDrop.DoDragDrop(tabRoot, new DataObject(TabDragFormat, tab.ProfileId), DragDropEffects.Move);
        }
        finally
        {
            _tabDragging = false;
            ClearTabDropIndicator();
        }
    }

    /// <summary>未发生拖拽时的松开 = 单击：切换到该标签。</summary>
    private void Tab_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement element && element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture();
        }

        var candidate = _tabDragCandidate;
        _tabDragCandidate = null;
        if (candidate is null || _tabDragging || !_sessions.Contains(candidate))
        {
            return;
        }

        ActivateSession(candidate);
    }

    private void TabsHost_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            UpdateTabDropIndicator(e.GetPosition(TabsHost));
            e.Handled = true;
        }
        else
        {
            // 其他数据（如 .rdp 文件）继续冒泡给窗口的导入处理
            ClearTabDropIndicator();
        }
    }

    private void TabsHost_DragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(TabsHost);
        if (pos.X < 0 || pos.Y < 0 || pos.X > TabsHost.ActualWidth || pos.Y > TabsHost.ActualHeight)
        {
            ClearTabDropIndicator();
        }
    }

    private void TabsHost_Drop(object sender, DragEventArgs e)
    {
        ClearTabDropIndicator();
        if (!e.Data.GetDataPresent(TabDragFormat) || e.Data.GetData(TabDragFormat) is not string profileId)
        {
            return;
        }

        e.Handled = true;
        DropTab(profileId, e.GetPosition(TabsHost));
    }

    /// <summary>按宿主坐标把指定会话标签插入到新位置（拖放与界面冒烟共用）。</summary>
    private void DropTab(string profileId, Point posInHost)
    {
        var oldIndex = -1;
        for (var i = 0; i < _sessions.Count; i++)
        {
            if (string.Equals(_sessions[i].ProfileId, profileId, StringComparison.Ordinal))
            {
                oldIndex = i;
                break;
            }
        }

        if (oldIndex < 0)
        {
            return;
        }

        var insertIndex = ResolveTabInsertIndex(posInHost);
        var newIndex = insertIndex > oldIndex ? insertIndex - 1 : insertIndex;
        newIndex = Math.Clamp(newIndex, 0, _sessions.Count - 1);
        if (newIndex == oldIndex)
        {
            return;
        }

        _sessions.Move(oldIndex, newIndex);
        SetStatus(Loc.T("已调整标签顺序"));
    }

    /// <summary>按鼠标横坐标计算应插入到第几个标签之前（等于会话数表示末尾）。</summary>
    private int ResolveTabInsertIndex(Point posInHost)
    {
        for (var i = 0; i < _sessions.Count; i++)
        {
            if (TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container || container.ActualWidth <= 0)
            {
                continue;
            }

            var left = container.TranslatePoint(new Point(0, 0), TabsHost).X;
            if (posInHost.X < left + container.ActualWidth / 2)
            {
                return i;
            }
        }

        return _sessions.Count;
    }

    /// <summary>在目标标签的左/右边缘显示高亮插入线（独立覆盖层，不依赖标签自身边框）。</summary>
    private void UpdateTabDropIndicator(Point posInHost)
    {
        var layerWidth = TabDropIndicatorLayer.ActualWidth;
        var layerHeight = TabDropIndicatorLayer.ActualHeight;
        if (layerWidth <= 0 || layerHeight <= 0 || _sessions.Count == 0)
        {
            TabDropLine.Visibility = Visibility.Collapsed;
            return;
        }

        var insertIndex = ResolveTabInsertIndex(posInHost);
        double x;
        if (insertIndex < _sessions.Count &&
            TabsList.ItemContainerGenerator.ContainerFromIndex(insertIndex) is FrameworkElement next &&
            next.ActualWidth > 0)
        {
            x = next.TranslatePoint(new Point(0, 0), TabsHost).X;
        }
        else if (TabsList.ItemContainerGenerator.ContainerFromIndex(_sessions.Count - 1) is FrameworkElement last &&
                 last.ActualWidth > 0)
        {
            var topLeft = last.TranslatePoint(new Point(0, 0), TabsHost);
            x = topLeft.X + last.ActualWidth;
        }
        else
        {
            TabDropLine.Visibility = Visibility.Collapsed;
            return;
        }

        var minX = TabDropLine.Width / 2 + 2;
        var maxX = Math.Max(minX, layerWidth - TabDropLine.Width / 2 - 2);
        x = Math.Clamp(x, minX, maxX);
        Canvas.SetLeft(TabDropLine, x - TabDropLine.Width / 2);
        Canvas.SetTop(TabDropLine, Math.Max(2, (layerHeight - TabDropLine.Height) / 2));
        TabDropLine.Visibility = Visibility.Visible;
    }

    private void ClearTabDropIndicator()
    {
        if (TabDropLine is not null)
        {
            TabDropLine.Visibility = Visibility.Collapsed;
        }
    }

    private void Tab_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SessionTabVm tab)
        {
            _contextTab = tab;
            if (!tab.IsActive)
            {
                ActivateSession(tab);
            }
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SessionTabVm tab)
        {
            CloseSession(tab);
        }
    }

    private SessionTabVm? ResolveContextTab()
    {
        if (_contextTab is not null && _sessions.Contains(_contextTab))
        {
            return _contextTab;
        }

        return _sessions.FirstOrDefault(s => s.IsActive);
    }

    private void TabMenu_Rename_Click(object sender, RoutedEventArgs e)
    {
        var tab = ResolveContextTab();
        if (tab is not null)
        {
            BeginRenameTab(tab);
        }
    }

    private void TabMenu_Reconnect_Click(object sender, RoutedEventArgs e)
    {
        var tab = ResolveContextTab();
        if (tab is not null)
        {
            ReconnectTab(tab);
        }
    }

    private void TabMenu_Disconnect_Click(object sender, RoutedEventArgs e)
    {
        var tab = ResolveContextTab();
        if (tab is not null)
        {
            DisconnectTab(tab);
        }
    }

    private void TabMenu_Close_Click(object sender, RoutedEventArgs e)
    {
        var tab = ResolveContextTab();
        if (tab is not null)
        {
            CloseSession(tab);
        }
    }

    private void BeginRenameActiveTab()
    {
        var tab = _sessions.FirstOrDefault(s => s.IsActive);
        if (tab is not null)
        {
            BeginRenameTab(tab);
        }
    }

    private void BeginRenameTab(SessionTabVm tab)
    {
        var profile = _store.Find(tab.ProfileId);
        if (profile is null)
        {
            return;
        }

        ShowPrompt(Loc.T("重命名标签"), Loc.T("新名称会同时保存为该连接的显示名称；留空则使用主机地址。"), tab.Title, newName =>
        {
            _store.Rename(profile.Id, newName);
            tab.Title = _store.Find(profile.Id)?.EffectiveName ?? tab.Title;
            RefreshConnections();
            SetStatus(Loc.T("已重命名标签：") + tab.Title);
        });
    }

    // ───────────── 连接编辑器 ─────────────

    private void NewConnection_Click(object sender, RoutedEventArgs e) => OpenNewConnectionEditor();

    private void OpenNewConnectionEditor()
    {
        var settings = _store.Settings;
        var draft = new ConnectionProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Port = 3389,
            DesktopWidth = settings.DefaultDesktopWidth,
            DesktopHeight = settings.DefaultDesktopHeight,
            Color = Palette.ConnectionColors[_store.Connections.Count % Palette.ConnectionColors.Length],
        };
        _editingOriginal = null;
        FillEditor(draft, Loc.T("新建连接"), showDelete: false);
        SetOverlay("editor");
        EdName.Focus();
    }

    private void OpenEditor(ConnectionProfile profile)
    {
        _editingOriginal = profile;
        FillEditor(profile, Loc.T("编辑连接"), showDelete: true);
        SetOverlay("editor");
        EdName.Focus();
        EdName.SelectAll();
    }

    private void FillEditor(ConnectionProfile p, string title, bool showDelete)
    {
        EditorTitle.Text = title;
        EdName.Text = p.DisplayName;
        EdHost.Text = p.Host;
        EdPort.Text = p.Port.ToString();
        EdUser.Text = p.UserName;
        EdDomain.Text = p.Domain;
        EdPassword.Password = p.Password;
        var options = ResolutionPresets.OptionsIncluding(p.DesktopWidth, p.DesktopHeight);
        EdResolution.ItemsSource = options;
        EdResolution.SelectedItem = options.FirstOrDefault(o => o.Width == p.DesktopWidth && o.Height == p.DesktopHeight) ?? options[0];
        EdAutoLogon.IsChecked = p.AutoLogon;
        EdClipboard.IsChecked = p.RedirectClipboard;
        EdAudio.IsChecked = p.RedirectAudio;
        EdDrives.IsChecked = p.RedirectDrives;
        EdPrinters.IsChecked = p.RedirectPrinters;
        EdSmartCards.IsChecked = p.RedirectSmartCards;
        EdReconnect.IsChecked = p.EnableAutoReconnect;
        EdAdmin.IsChecked = p.ConnectToAdministerServer;
        EdPerfColor16.IsChecked = p.PerfColorDepth16;
        EdPerfNoCache.IsChecked = p.PerfDisableBitmapCache;
        EdPerfNoVisual.IsChecked = p.PerfDisableVisualEffects;
        EdPerfNoRedir.IsChecked = p.PerfDisableRedirection;
        EditorDeleteBtn.Visibility = showDelete ? Visibility.Visible : Visibility.Collapsed;
        EditorError.Visibility = Visibility.Collapsed;
        _editorColor = Palette.Normalize(p.Color);
        BuildColorSwatches();
    }

    private void BuildColorSwatches()
    {
        EdColors.Children.Clear();
        foreach (var hex in Palette.ConnectionColors)
        {
            var selected = string.Equals(hex, _editorColor, StringComparison.OrdinalIgnoreCase);
            var swatch = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(0),
                Background = Palette.Brush(hex),
                BorderBrush = selected ? (System.Windows.Media.Brush)FindResource("Brush.Text") : System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(selected ? 2 : 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = hex,
                Tag = hex,
                Style = (Style)FindResource("Btn.Base"),
            };
            swatch.Click += ColorSwatch_Click;
            EdColors.Children.Add(swatch);
        }
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hex })
        {
            _editorColor = hex;
            BuildColorSwatches();
        }
    }

    private void EditorCancel_Click(object sender, RoutedEventArgs e) => SetOverlay(null);

    private void EditorShowError(string message)
    {
        EditorError.Text = message;
        EditorError.Visibility = Visibility.Visible;
    }

    private void EditorSave_Click(object sender, RoutedEventArgs e) => SaveEditor(connectAfter: false);

    private void EditorSaveConnect_Click(object sender, RoutedEventArgs e) => SaveEditor(connectAfter: true);

    private void SaveEditor(bool connectAfter)
    {
        var profile = BuildProfileFromEditor();
        if (profile is null)
        {
            return;
        }

        try
        {
            if (_editingOriginal is null)
            {
                _store.Add(profile);
                _editingOriginal = profile;
            }
            else
            {
                _store.Update(profile);
            }
        }
        catch (Exception ex)
        {
            EditorShowError(ex.Message);
            return;
        }

        SetOverlay(null);
        RefreshConnections();
        UpdateOpenTabsFromStore();
        if (connectAfter)
        {
            OpenConnection(profile);
        }
        else
        {
            SetStatus(Loc.T("已保存：") + profile.EffectiveName);
        }
    }

    private ConnectionProfile? BuildProfileFromEditor()
    {
        if (!int.TryParse(EdPort.Text.Trim(), out var port))
        {
            EditorShowError(Loc.T("端口必须是 1–65535 之间的数字。"));
            EdPort.Focus();
            return null;
        }

        if (EdResolution.SelectedItem is not ResolutionOption resolution)
        {
            EditorShowError(Loc.T("请选择分辨率。"));
            return null;
        }

        var width = resolution.Width;
        var height = resolution.Height;
        if (width < 640 || width > 7680 || height < 480 || height > 4320)
        {
            EditorShowError(Loc.T("分辨率超出支持范围（宽 640–7680，高 480–4320）。"));
            return null;
        }

        var profile = _editingOriginal?.Clone() ?? new ConnectionProfile();
        profile.Id = _editingOriginal?.Id ?? profile.Id;
        profile.DisplayName = EdName.Text.Trim();
        profile.Host = EdHost.Text.Trim();
        profile.Port = port;
        profile.UserName = EdUser.Text.Trim();
        profile.Domain = EdDomain.Text.Trim();
        profile.Password = EdPassword.Password;
        profile.Color = _editorColor;
        profile.AutoLogon = EdAutoLogon.IsChecked == true;
        profile.RedirectClipboard = EdClipboard.IsChecked == true;
        profile.RedirectAudio = EdAudio.IsChecked == true;
        profile.RedirectDrives = EdDrives.IsChecked == true;
        profile.RedirectPrinters = EdPrinters.IsChecked == true;
        profile.RedirectSmartCards = EdSmartCards.IsChecked == true;
        profile.EnableAutoReconnect = EdReconnect.IsChecked == true;
        profile.ConnectToAdministerServer = EdAdmin.IsChecked == true;
        profile.DesktopWidth = width;
        profile.DesktopHeight = height;
        profile.PerfColorDepth16 = EdPerfColor16.IsChecked == true;
        profile.PerfDisableBitmapCache = EdPerfNoCache.IsChecked == true;
        profile.PerfDisableVisualEffects = EdPerfNoVisual.IsChecked == true;
        profile.PerfDisableRedirection = EdPerfNoRedir.IsChecked == true;

        var error = profile.Validate();
        if (error is not null)
        {
            EditorShowError(error);
            return null;
        }

        return profile;
    }

    private void EditorDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_editingOriginal is not null)
        {
            DeleteConnection(_editingOriginal.Id);
        }
    }

    private void EditorPerfLowMemory_Click(object sender, RoutedEventArgs e)
    {
        EdPerfColor16.IsChecked = true;
        EdPerfNoCache.IsChecked = true;
        EdPerfNoVisual.IsChecked = true;
        EdPerfNoRedir.IsChecked = true;
    }

    private void EditorPerfDefault_Click(object sender, RoutedEventArgs e)
    {
        EdPerfColor16.IsChecked = false;
        EdPerfNoCache.IsChecked = false;
        EdPerfNoVisual.IsChecked = false;
        EdPerfNoRedir.IsChecked = false;
    }

    // ───────────── 重命名 / 输入提示框 ─────────────

    private void ShowPrompt(string title, string hint, string initial, Action<string> onOk)
    {
        PromptTitle.Text = title;
        PromptHint.Text = hint;
        PromptInput.Text = initial;
        _promptCallback = onOk;
        SetOverlay("prompt");
        PromptInput.Focus();
        PromptInput.SelectAll();
    }

    private void PromptCancel_Click(object sender, RoutedEventArgs e)
    {
        _promptCallback = null;
        SetOverlay(null);
    }

    private void PromptOk_Click(object sender, RoutedEventArgs e) => ConfirmPrompt();

    private void PromptInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmPrompt();
        }
    }

    private void ConfirmPrompt()
    {
        var callback = _promptCallback;
        _promptCallback = null;
        var text = PromptInput.Text.Trim();
        SetOverlay(null);
        callback?.Invoke(text);
    }

    // ───────────── 备份密码输入框 ─────────────

    private void ShowPassphrase(string title, string hint, bool requireConfirm, Func<string, string, string?> onOk)
    {
        PassphraseTitle.Text = title;
        PassphraseHint.Text = hint;
        PassphraseInput.Password = "";
        PassphraseConfirm.Password = "";
        PassphraseConfirm.Visibility = requireConfirm ? Visibility.Visible : Visibility.Collapsed;
        PassphraseOkButton.Content = Loc.T(requireConfirm ? "加密并导出" : "解密并导入");
        PassphraseError.Text = "";
        PassphraseError.Visibility = Visibility.Collapsed;
        _passphraseCallback = onOk;
        SetOverlay("passphrase");
        PassphraseInput.Focus();
    }

    private void PassphraseCancel_Click(object sender, RoutedEventArgs e)
    {
        _passphraseCallback = null;
        PassphraseInput.Password = "";
        PassphraseConfirm.Password = "";
        PassphraseError.Text = "";
        PassphraseError.Visibility = Visibility.Collapsed;
        SetOverlay("settings");
    }

    private void PassphraseOk_Click(object sender, RoutedEventArgs e) => ConfirmPassphrase();

    private void PassphraseInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmPassphrase();
        }
    }

    private void ConfirmPassphrase()
    {
        var callback = _passphraseCallback;
        if (callback is null)
        {
            return;
        }

        var passphrase = PassphraseInput.Password;
        var confirm = PassphraseConfirm.Password;
        string? error;
        try
        {
            error = callback(passphrase, confirm);
        }
        catch (Exception ex)
        {
            error = Loc.T("操作失败：") + ex.Message;
        }

        if (!string.IsNullOrEmpty(error))
        {
            PassphraseError.Text = error;
            PassphraseError.Visibility = Visibility.Visible;
            PassphraseInput.Focus();
            PassphraseInput.SelectAll();
            return;
        }

        _passphraseCallback = null;
        PassphraseInput.Password = "";
        PassphraseConfirm.Password = "";
        PassphraseError.Text = "";
        PassphraseError.Visibility = Visibility.Collapsed;
        SetOverlay("settings");
    }

    // ───────────── 设置 ─────────────

    // ───────────── 设置下拉菜单 / 关于 / 导入导出 ─────────────

    private void SettingsMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = SettingsMenuBtn.ContextMenu;
        if (menu is null)
        {
            return;
        }

        menu.PlacementTarget = SettingsMenuBtn;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = -110;
        menu.IsOpen = true;
    }

    private void About_Click(object sender, RoutedEventArgs e) => ShowAbout();

    private void AboutClose_Click(object sender, RoutedEventArgs e) => SetOverlay(null);

    private void ShowAbout()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        AboutVersion.Text = Loc.T("版本 ") + version;
        AboutDataPath.Text = Loc.T("数据文件：") + _auth.Vault.VaultPath + Loc.T("（AES-256-GCM + DPAPI 加密）");
        SetOverlay("about");
    }

    private void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        if (_store.Connections.Count == 0)
        {
            SetErrorStatus(Loc.T("还没有可导出的连接"));
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = Loc.T("导出连接列表（不含密码）"),
            Filter = Loc.T("CSV 文件 (*.csv)|*.csv"),
            FileName = ConnectionTransfer.SuggestExportFileName(DateTime.Now),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var csv = ConnectionTransfer.Export(_store.Connections);
            File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetStatus(Loc.T("已导出 ") + _store.Connections.Count + Loc.T(" 个连接（不含密码）：") + dialog.FileName);
        }
        catch (Exception ex)
        {
            SetErrorStatus(Loc.T("导出失败：") + ex.Message);
        }
    }

    private void ExportEncryptedBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_store.Connections.Count == 0)
        {
            SetErrorStatus(Loc.T("还没有可导出的连接"));
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = Loc.T("导出加密备份（密码列加密）"),
            Filter = Loc.T("CSV 文件 (*.csv)|*.csv"),
            FileName = ConnectionTransfer.SuggestBackupFileName(DateTime.Now),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        ShowPassphrase(
            "设置备份密码",
            "请设置独立备份密码（至少 8 位）并再次确认。该密码不会保存，忘记后备份中的密码密文无法恢复；主机、用户名等其余列仍为明文，请妥善保管备份文件。",
            requireConfirm: true,
            (passphrase, confirm) =>
            {
                var validation = ConnectionTransfer.ValidateBackupPassphrase(passphrase);
                if (validation is not null)
                {
                    return validation;
                }

                if (!string.Equals(passphrase, confirm, StringComparison.Ordinal))
                {
                    return Loc.T("两次输入的备份密码不一致。");
                }

                try
                {
                    var csv = ConnectionTransfer.ExportEncryptedBackup(_store.Connections, passphrase);
                    File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                    SetStatus("已导出加密备份 " + _store.Connections.Count + " 个连接（密码列已加密）：" + dialog.FileName);
                    return null;
                }
                catch (Exception ex)
                {
                    return "导出失败：" + ex.Message;
                }
            });
    }

    private void DownloadTemplate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("生成导入模板"),
            Filter = Loc.T("CSV 文件 (*.csv)|*.csv"),
            FileName = "rdp-import-template.csv",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, ConnectionTransfer.BuildTemplate(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetStatus("导入模板已保存：" + dialog.FileName + "（用 Excel 或记事本按列填写后，再点「批量导入」）");
        }
        catch (Exception ex)
        {
            SetErrorStatus("生成模板失败：" + ex.Message);
        }
    }

    private void BatchImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("导入连接列表或加密备份"),
            Filter = Loc.T("CSV / 文本文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*"),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var text = File.ReadAllText(dialog.FileName);
            if (ConnectionTransfer.IsEncryptedBackup(text))
            {
                ShowPassphrase(
                    "导入加密备份",
                    "请输入导出该备份时设置的备份密码。密码只用于本次解密，不会保存。",
                    requireConfirm: false,
                    (passphrase, _) =>
                    {
                        if (string.IsNullOrEmpty(passphrase))
                        {
                            return Loc.T("请输入备份密码。");
                        }

                        var result = ConnectionTransfer.Parse(text, passphrase);
                        if (result.BackupPassphraseInvalid)
                        {
                            return Loc.T(result.Errors.FirstOrDefault() ?? "备份密码错误。");
                        }

                        if (result.NeedsBackupPassphrase)
                        {
                            return Loc.T("请输入备份密码。");
                        }

                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                ApplyBatchImportResult(result);
                            }
                            catch (Exception ex)
                            {
                                SetErrorStatus("批量导入失败：" + ex.Message);
                            }
                        }));
                        return null;
                    });
                return;
            }

            ApplyBatchImportResult(ConnectionTransfer.Parse(text));
        }
        catch (Exception ex)
        {
            SetErrorStatus("批量导入失败：" + ex.Message);
        }
    }

    private void ApplyBatchImportResult(ConnectionParseResult result)
    {
        if (result.Profiles.Count == 0)
        {
            var detail = result.Errors.Count > 0 ? string.Join("\n", result.Errors.Take(8)) : "没有可导入的数据行。";
            MessageBox.Show(this, "导入失败：\n" + detail, "批量导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetErrorStatus("批量导入失败：没有有效的连接");
            return;
        }

        // 与现有连接（或 CSV 内前面某行）完全相同的条目自动跳过，只导入不一样的条目
        var dedupe = ConnectionTransfer.SplitDuplicates(result.Profiles, _store.Connections);
        var skippedDuplicates = dedupe.Duplicates.Count;
        if (dedupe.NewProfiles.Count == 0)
        {
            var allSkipped = "CSV 中的 " + skippedDuplicates + " 条连接均与现有条目完全相同，已全部跳过，没有需要导入的新连接。";
            if (result.Errors.Count > 0)
            {
                allSkipped += "\n\n另有 " + result.Errors.Count + " 行有提示：\n" + string.Join("\n", result.Errors.Take(8));
            }

            MessageBox.Show(this, allSkipped, "批量导入", MessageBoxButton.OK, MessageBoxImage.Information);
            SetStatus("批量导入：没有新连接（跳过相同条目 " + skippedDuplicates + " 条）");
            return;
        }

        var imported = 0;
        foreach (var p in dedupe.NewProfiles)
        {
            if (string.IsNullOrWhiteSpace(p.Color))
            {
                p.Color = Palette.ConnectionColors[(_store.Connections.Count + imported) % Palette.ConnectionColors.Length];
            }

            try
            {
                _store.Add(p);
                imported++;
            }
            catch (Exception ex)
            {
                result.Errors.Add("「" + p.EffectiveName + "」保存失败：" + ex.Message);
            }
        }

        RefreshConnections();
        SetStatus("批量导入完成：新增 " + imported + " 条" + (skippedDuplicates > 0 ? "，跳过相同条目 " + skippedDuplicates + " 条" : "") + (result.Errors.Count > 0 ? "，" + result.Errors.Count + " 条有提示" : ""));
        if (result.Errors.Count > 0 || skippedDuplicates > 0)
        {
            var report = new List<string>
            {
                "新增 " + imported + " 条连接" + (skippedDuplicates > 0 ? "，跳过完全相同的条目 " + skippedDuplicates + " 条" : "") + "。",
            };
            if (result.Errors.Count > 0)
            {
                report.Add("");
                report.Add("以下行被跳过或有提示：");
                report.AddRange(result.Errors.Take(10));
                if (result.Errors.Count > 10)
                {
                    report.Add("… 另有 " + (result.Errors.Count - 10) + " 条提示未显示");
                }
            }

            MessageBox.Show(this, string.Join("\n", report), "批量导入", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OpenSettings()
    {
        SetPwResult.Text = "";
        SetRecoveryResult.Text = "";
        SetOldPw.Password = "";
        SetNewPw.Password = "";
        SetNewPw2.Password = "";
        UpdateThemeButtons();
        UpdateLanguageButtons();
        UpdateAutoLockButtons();
        ApplySettingsPanelSize(_prefs.SettingsWidth, _prefs.SettingsHeight);
        UpdateDataInfo();
        SetOverlay("settings");
    }

    /// <summary>设置弹窗尺寸限制在窗口可视区域内（最小 480×420，最大不超过主窗口）。</summary>
    private void ApplySettingsPanelSize(double width, double height)
    {
        var maxWidth = Math.Max(480, ActualWidth - 60);
        var maxHeight = Math.Max(420, ActualHeight - 100);
        SettingsPanel.Width = Math.Clamp(width <= 0 ? 600 : width, 480, maxWidth);
        SettingsPanel.Height = Math.Clamp(height <= 0 ? 640 : height, 420, maxHeight);
    }

    /// <summary>拖拽设置弹窗右下角手柄调整其大小，并记住尺寸。</summary>
    private void SettingsResize_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var width = (double.IsNaN(SettingsPanel.Width) ? SettingsPanel.ActualWidth : SettingsPanel.Width) + e.HorizontalChange;
        var height = (double.IsNaN(SettingsPanel.Height) ? SettingsPanel.ActualHeight : SettingsPanel.Height) + e.VerticalChange;
        ApplySettingsPanelSize(width, height);
        _prefs.SettingsWidth = SettingsPanel.Width;
        _prefs.SettingsHeight = SettingsPanel.Height;
        _prefs.Save();
    }

    private void SettingsClose_Click(object sender, RoutedEventArgs e) => SetOverlay(null);

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            _prefs.Theme = tag;
            _prefs.ThemeChosen = true;
            _prefs.Save();
            ThemeManager.Apply(tag);
            UpdateThemeButtons();
            SetStatus(Loc.T("主题已切换为：") + Loc.T(tag switch { "Light" => "浅色", "System" => "跟随系统", _ => "深色" }));
        }
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            _prefs.Language = Loc.Normalize(tag);
            _prefs.Save();
            Loc.SetLanguage(_prefs.Language);
            UpdateLanguageButtons();
            SetStatus(Loc.T("就绪"));
        }
    }

    private void UpdateLanguageButtons()
    {
        SetToggleButton(LangZhCnBtn, _prefs.Language == Loc.ZhCn);
        SetToggleButton(LangZhTwBtn, _prefs.Language == Loc.ZhTw);
        SetToggleButton(LangEnBtn, _prefs.Language == Loc.En);
    }

    private void AboutLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 忽略打开浏览器失败
        }
        e.Handled = true;
    }

    private void UpdateThemeButtons()
    {
        SetToggleButton(ThemeDarkBtn, _prefs.Theme == "Dark");
        SetToggleButton(ThemeLightBtn, _prefs.Theme == "Light");
        SetToggleButton(ThemeSystemBtn, _prefs.Theme == "System");
    }

    private void AutoLock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out var minutes))
        {
            _store.Settings.AutoLockMinutes = minutes;
            _store.Save();
            UpdateAutoLockButtons();
            SetStatus(minutes > 0 ? "空闲 " + minutes + " 分钟后自动锁定" : "已关闭空闲自动锁定");
        }
    }

    private void UpdateAutoLockButtons()
    {
        var minutes = _store.Settings.AutoLockMinutes;
        SetToggleButton(AutoLockOffBtn, minutes <= 0);
        SetToggleButton(AutoLock5Btn, minutes == 5);
        SetToggleButton(AutoLock15Btn, minutes == 15);
        SetToggleButton(AutoLock30Btn, minutes == 30);
        SetToggleButton(AutoLock60Btn, minutes == 60);
    }

    private void SetToggleButton(Button button, bool active)
    {
        button.Style = (Style)FindResource(active ? "Btn.Primary" : "Btn.Secondary");
    }

    private void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        var oldPw = SetOldPw.Password;
        var newPw = SetNewPw.Password;
        var newPw2 = SetNewPw2.Password;

        var validation = VaultService.ValidatePassword(newPw);
        if (validation is not null)
        {
            ShowPwResult(validation, false);
            return;
        }

        if (!string.Equals(newPw, newPw2, StringComparison.Ordinal))
        {
            ShowPwResult("两次输入的新密码不一致。", false);
            return;
        }

        try
        {
            using var check = _auth.Vault.Unlock(oldPw);
        }
        catch (InvalidPasswordException)
        {
            ShowPwResult("当前登录密码不正确。", false);
            return;
        }
        catch (Exception ex)
        {
            ShowPwResult("校验失败：" + ex.Message, false);
            return;
        }

        try
        {
            _session.ChangePassword(newPw);
            SetOldPw.Password = "";
            SetNewPw.Password = "";
            SetNewPw2.Password = "";
            ShowPwResult("登录密码已修改，下次解锁请使用新密码；恢复码保持不变。", true);
            UpdateDataInfo();
        }
        catch (Exception ex)
        {
            ShowPwResult("修改失败：" + ex.Message, false);
        }
    }

    private void RegenerateRecovery_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "重新生成后，旧恢复码将立即失效；新恢复码只显示一次，必须立即保存。\n\n登录密码和已保存的连接数据不会改变。是否继续？",
            "重新生成恢复码",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        string code;
        try
        {
            code = _session.RegenerateRecoveryCode();
        }
        catch (Exception ex)
        {
            ShowRecoveryResult("重新生成失败：" + ex.Message, false);
            return;
        }

        try
        {
            var dialog = new RecoveryCodeWindow(code) { Owner = this };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            ShowRecoveryResult("恢复码已重新生成，但确认窗口打开失败：" + ex.Message + "。请立即在下次启动前重新生成并保存。", false);
            return;
        }

        ShowRecoveryResult("恢复码已重新生成，旧恢复码已失效；登录密码保持不变。", true);
        UpdateDataInfo();
    }

    private void ShowRecoveryResult(string text, bool success)
    {
        SetRecoveryResult.Text = text;
        SetRecoveryResult.Foreground = (System.Windows.Media.Brush)FindResource(success ? "Brush.Success" : "Brush.Danger");
    }

    private void SetNewPw_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (SetNewPwStrength is null)
        {
            return;
        }

        var result = PasswordPolicy.Evaluate(SetNewPw.Password);
        if (result.Level == PasswordStrengthLevel.Empty)
        {
            SetNewPwStrength.Text = "至少 8 位；建议 12 位以上，混合大小写字母、数字和符号。";
            SetNewPwStrength.Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextMuted");
            return;
        }

        var key = result.Level switch
        {
            PasswordStrengthLevel.Weak => "Brush.Danger",
            PasswordStrengthLevel.Fair => "Brush.Warning",
            PasswordStrengthLevel.Good or PasswordStrengthLevel.Strong => "Brush.Success",
            _ => "Brush.TextSecondary",
        };
        SetNewPwStrength.Text = "密码强度：" + result.Label + " · " + result.Hint;
        SetNewPwStrength.Foreground = (System.Windows.Media.Brush)FindResource(key);
    }

    private void ShowPwResult(string text, bool success)
    {
        SetPwResult.Text = text;
        SetPwResult.Foreground = (System.Windows.Media.Brush)FindResource(success ? "Brush.Success" : "Brush.Danger");
    }

    private void UpdateDataInfo()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var format = _session.HasRecoveryCode
            ? "Format 2（含恢复码）"
            : "Format 1（旧格式，尚未启用恢复码）";
        var encryption = _session.HasRecoveryCode
            ? "加密方式：随机数据密钥以 AES-256-GCM 加密全部连接与密码；登录密码与恢复码分别经 PBKDF2-SHA256（600,000 次迭代）派生密钥封装数据密钥；外层再叠加 Windows DPAPI（当前用户）。"
            : "加密方式：登录密码经 PBKDF2-SHA256（600,000 次迭代）派生密钥，以 AES-256-GCM 加密全部连接与密码，外层再叠加 Windows DPAPI（当前用户）。点「重新生成恢复码」可迁移到 Format 2。";
        DataInfoText.Text =
            "版本：" + version + "\n" +
            "数据文件：" + _auth.Vault.VaultPath + "\n" +
            "Vault 格式：" + format + "\n" +
            encryption + "\n" +
            "忘记密码：没有恢复码将无法恢复数据，本软件没有后门，开发者或客服也无法帮您找回或绕过；请妥善保存恢复码。\n" +
            "连续 5 次输错登录密码或恢复码将冷却 60 秒；空闲自动锁定触发后会断开全部会话。";
    }
}
