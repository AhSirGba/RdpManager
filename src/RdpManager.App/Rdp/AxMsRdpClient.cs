using System.Runtime.InteropServices;
using System.Windows.Forms;
using MSTSCLib;

namespace RdpManager.App.Rdp;

/// <summary>连接 Remote Desktop ActiveX 控件所需的会话参数（由 Core 的 ConnectionProfile 映射而来）。</summary>
public sealed class RdpSessionSpec
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 3389;
    public string UserName { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>true = 发送自动登录凭据（NLA 场景下由 CredSSP 处理）。</summary>
    public bool AutoLogon { get; set; } = true;
    public int DesktopWidth { get; set; } = 1280;
    public int DesktopHeight { get; set; } = 800;
    public bool RedirectClipboard { get; set; } = true;
    public bool RedirectDrives { get; set; }
    public bool RedirectPrinters { get; set; }
    public bool RedirectSmartCards { get; set; }
    public bool RedirectAudio { get; set; } = true;
    public bool EnableAutoReconnect { get; set; } = true;
    public bool ConnectToAdministerServer { get; set; }

    /// <summary>颜色深度：16 或 32（默认 32）。</summary>
    public int ColorDepth { get; set; } = 32;

    /// <summary>关闭位图缓存（降低内存占用）。</summary>
    public bool DisableBitmapCache { get; set; }

    /// <summary>关闭远程视觉特效（壁纸/窗口拖动/菜单动画/主题）。</summary>
    public bool DisableVisualEffects { get; set; }
}

/// <summary>
/// 托管系统自带 Remote Desktop ActiveX 控件（mstscax.dll，MsRdpClient10NotSafeForScripting）的 WinForms 宿主。
/// 会话由微软原生 RDP 引擎渲染，与 mstsc.exe 同源，因此性能与兼容性最佳。
/// </summary>
public sealed class AxMsRdpClient : AxHost
{
    private ConnectionPointCookie? _cookie;
    private RdpEventSink? _sink;
    private bool _configured;

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    public AxMsRdpClient() : base(ResolveClsid())
    {
        // AxHost 需要样式位才能正确承载 ActiveX；同时开启双缓冲减少切换闪烁
        SetStyle(ControlStyles.Opaque, false);
        DoubleBuffered = true;
    }

    /// <summary>
    /// 确保 RDP 控件真正持有键盘焦点。窗口最小化/还原或切回应用后，如果焦点还停留在 WPF 元素上，
    /// RDP ActiveX 会把第一次鼠标点击当作“获取焦点”吞掉，导致远程桌面需要点两次才有反应。
    /// </summary>
    public bool EnsureInputFocus()
    {
        if (IsDisposed || !IsHandleCreated || !Visible || !Enabled)
        {
            return false;
        }

        try
        {
            if (GetFocus() != Handle)
            {
                SetFocus(Handle);
            }

            if (GetFocus() != Handle)
            {
                Select();
                Focus();
            }

            return GetFocus() == Handle;
        }
        catch
        {
            return false;
        }
    }

    // 新版在前：12→version 13、11→version 12、10→version 11、9→version 10、8→version 9
    private static readonly (string ProgId, string Clsid)[] Candidates =
    {
        ("MsRdpClient12NotSafeForScripting", "3f859aa3-c2d4-4faa-b0e4-fd0c9c4e5e3a"),
        ("MsRdpClient11NotSafeForScripting", "1df7c823-b2d4-4b54-975a-f2ac5d7cf8b8"),
        ("MsRdpClient10NotSafeForScripting", "a0c63c30-f08d-4ab4-907c-34905d770c7d"),
        ("MsRdpClient9NotSafeForScripting", "8b918b82-7985-4c24-89df-c33ad2bbfbcd"),
        ("MsRdpClient8NotSafeForScripting", "a3bc03a0-041d-42e3-ad22-882b7865c9c5"),
    };

    private static readonly object ClsidGate = new();
    private static string? _resolvedClsid;

    /// <summary>
    /// 解析可用的 RDP ActiveX 控件 CLSID（优先新版本，回退旧版本）。
    /// 注意：部分 Windows 11 机器只注册了 CLSID 而未注册 MsRdpClient* ProgID；
    /// 且 MSRC 的 version 13 类（3f859aa3…）在某些机器上虽已注册但类工厂返回 CLASS_E_CLASSNOTAVAILABLE。
    /// 因此逐个候选做“注册表存在 + 实例化探测”，返回第一个真正能创建控件的 CLSID。
    /// </summary>
    public static string ResolveClsid()
    {
        if (_resolvedClsid is not null)
        {
            return _resolvedClsid;
        }

        lock (ClsidGate)
        {
            if (_resolvedClsid is not null)
            {
                return _resolvedClsid;
            }

            var trace = new System.Text.StringBuilder();
            foreach (var (progId, fallbackClsid) in Candidates)
            {
                var clsid = fallbackClsid;
                try
                {
                    var t = Type.GetTypeFromProgID(progId);
                    if (t is not null)
                    {
                        clsid = t.GUID.ToString("D");
                    }
                }
                catch
                {
                    // 忽略，使用内置 CLSID
                }

                if (!IsRegistered(clsid))
                {
                    trace.Append(progId).Append(":not-registered;");
                    continue;
                }

                if (CanInstantiate(clsid))
                {
                    _resolvedClsid = clsid;
                    return clsid;
                }

                trace.Append(progId).Append(":factory-unavailable;");
            }

            throw new InvalidOperationException("系统未提供可用的 Remote Desktop ActiveX 控件（mstscax.dll）。诊断：" + trace);
        }
    }

    private static bool IsRegistered(string clsid)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\{" + clsid + @"}\InprocServer32");
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool CanInstantiate(string clsid)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid(clsid));
            if (type is null)
            {
                return false;
            }

            var o = Activator.CreateInstance(type);
            if (o is not null)
            {
                Marshal.FinalReleaseComObject(o);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>底层 COM 控件（连接后可通过它读取状态/调用高级方法）。</summary>
    public IMsRdpClient10 Client => (IMsRdpClient10)GetOcx();

    /// <summary>控件是否已实际创建（OCX 实例存在）。</summary>
    public bool HasOcx => GetOcx() is not null;

    internal Exception? SinkError { get; private set; }

    // ── 事件（全部从 ActiveX sink 转发而来，均在 UI 线程触发） ──
    public event EventHandler? Connecting;
    public event EventHandler? Connected;
    public event EventHandler? LoginComplete;
    /// <summary>断开；参数为 discReason（0=本地主动断开）。</summary>
    public event EventHandler<int>? Disconnected;
    /// <summary>错误码；连接失败、无法解析主机等。</summary>
    public event EventHandler<int>? FatalError;
    /// <summary>登录错误（如用户名或密码错误）。</summary>
    public event EventHandler<int>? LogonError;
    public event EventHandler? AuthenticationWarningDisplayed;
    public event EventHandler? AutoReconnecting;
    public event EventHandler? AutoReconnected;
    public event EventHandler? EnterFullScreenMode;
    public event EventHandler? LeaveFullScreenMode;
    public event EventHandler<(int Width, int Height)>? RemoteDesktopSizeChanged;
    public event EventHandler<int>? Warning;

    protected override void CreateSink()
    {
        try
        {
            _sink = new RdpEventSink(this);
            _cookie = new ConnectionPointCookie(GetOcx(), _sink, typeof(IMsTscAxEvents));
            SinkError = null;
        }
        catch (Exception ex)
        {
            SinkError = ex;
        }
    }

    protected override void DetachSink()
    {
        try
        {
            _cookie?.Disconnect();
        }
        catch
        {
            // 控件已释放时忽略
        }

        _cookie = null;
        _sink = null;
    }

    /// <summary>应用连接参数（Server/凭据/端口/重定向/安全选项）。必须在 Connect 之前调用。</summary>
    public void Configure(RdpSessionSpec spec)
    {
        var ocx = (IMsRdpClient10)GetOcx();

        ocx.Server = spec.Host;
        ocx.UserName = spec.UserName;
        ocx.Domain = spec.Domain;
        ocx.ColorDepth = spec.ColorDepth == 16 ? 16 : 32;
        ocx.DesktopWidth = spec.DesktopWidth;
        ocx.DesktopHeight = spec.DesktopHeight;
        ocx.FullScreen = false;

        var adv = (IMsRdpClientAdvancedSettings8)ocx.AdvancedSettings;
        adv.RDPPort = spec.Port;
        adv.SmartSizing = true;
        adv.DisplayConnectionBar = false;           // 使用我们自己的顶部栏
        adv.PinConnectionBar = false;
        adv.ConnectionBarShowPinButton = false;
        adv.ConnectionBarShowMinimizeButton = false;
        adv.ConnectionBarShowRestoreButton = false;
        adv.EnableCredSspSupport = true;            // NLA / CredSSP
        adv.NegotiateSecurityLayer = true;
        adv.AuthenticationLevel = 2;                // 认证失败时提示（默认）
        adv.EnableAutoReconnect = spec.EnableAutoReconnect;
        adv.MaxReconnectAttempts = 20;
        adv.ContainerHandledFullScreen = 0;
        adv.GrabFocusOnConnect = true;
        adv.RedirectClipboard = spec.RedirectClipboard;
        adv.RedirectDrives = spec.RedirectDrives;
        adv.RedirectPrinters = spec.RedirectPrinters;
        adv.RedirectSmartCards = spec.RedirectSmartCards;
        adv.AudioRedirectionMode = spec.RedirectAudio ? 0u : 2u; // 0=本地播放远程音频 2=不播放
        adv.AudioCaptureRedirectionMode = false;
        adv.ConnectToAdministerServer = spec.ConnectToAdministerServer;
        // 性能/内存选项：PerformanceFlags 的位表示“禁用”：1=壁纸 2=窗口拖动 4=菜单动画 8=主题
        adv.PerformanceFlags = spec.DisableVisualEffects ? 0x0000000F : 0x00000000;
        if (spec.DisableBitmapCache)
        {
            adv.BitmapPeristence = 0;               // 关闭位图缓存以降低内存占用
        }
        adv.allowBackgroundInput = 1;

        var ns = (IMsRdpClientNonScriptable5)GetOcx();
        ns.PromptForCredentials = false;
        ns.AllowPromptingForCredentials = false;
        ns.WarnAboutSendingCredentials = false;
        ns.WarnAboutClipboardRedirection = false;
        ns.ShowRedirectionWarningDialog = false;
        ns.EnableCredSspSupport = true;
        if (!string.IsNullOrEmpty(spec.Password) && spec.AutoLogon)
        {
            ns.ClearTextPassword = spec.Password;
        }

        _configured = true;
    }

    public void ConnectRdp()
    {
        if (!_configured)
        {
            throw new InvalidOperationException("必须先调用 Configure()。");
        }

        ((IMsRdpClient10)GetOcx()).Connect();
    }

    public void DisconnectRdp()
    {
        try
        {
            var c = (IMsRdpClient10?)GetOcx();
            if (c?.Connected != 0)
            {
                c?.Disconnect();
            }
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>把本地键序列发送给远程会话（例如 Ctrl+Alt+Del 需要 SendSAS，另见 NativeMethods）。</summary>
    public void SendRemoteAction(RemoteSessionActionType action)
    {
        try
        {
            ((IMsRdpClient10)GetOcx()).SendRemoteAction(action);
        }
        catch
        {
            // 某些控件版本不支持
        }
    }

    internal void RaiseConnecting() => Connecting?.Invoke(this, EventArgs.Empty);
    internal void RaiseConnected() => Connected?.Invoke(this, EventArgs.Empty);
    internal void RaiseLoginComplete() => LoginComplete?.Invoke(this, EventArgs.Empty);
    internal void RaiseDisconnected(int reason) => Disconnected?.Invoke(this, reason);
    internal void RaiseFatalError(int code) => FatalError?.Invoke(this, code);
    internal void RaiseLogonError(int code) => LogonError?.Invoke(this, code);
    internal void RaiseAuthWarning() => AuthenticationWarningDisplayed?.Invoke(this, EventArgs.Empty);
    internal void RaiseAutoReconnecting() => AutoReconnecting?.Invoke(this, EventArgs.Empty);
    internal void RaiseAutoReconnected() => AutoReconnected?.Invoke(this, EventArgs.Empty);
    internal void RaiseEnterFullScreen() => EnterFullScreenMode?.Invoke(this, EventArgs.Empty);
    internal void RaiseLeaveFullScreen() => LeaveFullScreenMode?.Invoke(this, EventArgs.Empty);
    internal void RaiseSizeChanged(int w, int h) => RemoteDesktopSizeChanged?.Invoke(this, (w, h));
    internal void RaiseWarning(int code) => Warning?.Invoke(this, code);
}

/// <summary>IMsTscAxEvents 的接收器：实现 COM 事件 dispinterface，并转发给 AxMsRdpClient 的 .NET 事件。</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class RdpEventSink : IMsTscAxEvents
{
    private readonly AxMsRdpClient _owner;

    public RdpEventSink(AxMsRdpClient owner) => _owner = owner;

    public void OnConnecting() => _owner.RaiseConnecting();
    public void OnConnected() => _owner.RaiseConnected();
    public void OnLoginComplete() => _owner.RaiseLoginComplete();
    public void OnDisconnected(int discReason) => _owner.RaiseDisconnected(discReason);
    public void OnEnterFullScreenMode() => _owner.RaiseEnterFullScreen();
    public void OnLeaveFullScreenMode() => _owner.RaiseLeaveFullScreen();
    public void OnChannelReceivedData(string chanName, string data) { }
    public void OnRequestGoFullScreen() => _owner.RaiseEnterFullScreen();
    public void OnRequestLeaveFullScreen() => _owner.RaiseLeaveFullScreen();
    public void OnFatalError(int errorCode) => _owner.RaiseFatalError(errorCode);
    public void OnWarning(int warningCode) => _owner.RaiseWarning(warningCode);
    public void OnRemoteDesktopSizeChange(int width, int height) => _owner.RaiseSizeChanged(width, height);
    public void OnIdleTimeoutNotification() { }
    public void OnRequestContainerMinimize() { }

    public void OnConfirmClose(out bool pfAllowClose)
    {
        // 默认允许关闭（否则父窗口关闭时会被卡住）
        pfAllowClose = true;
    }

    public void OnReceivedTSPublicKey(string publicKey, out bool pfContinueLogon)
    {
        pfContinueLogon = true;
    }

    public void OnAutoReconnecting(int disconnectReason, int attemptCount, out AutoReconnectContinueState pArcContinueStatus)
    {
        _owner.RaiseAutoReconnecting();
        pArcContinueStatus = AutoReconnectContinueState.autoReconnectContinueAutomatic;
    }

    public void OnAuthenticationWarningDisplayed() => _owner.RaiseAuthWarning();
    public void OnAuthenticationWarningDismissed() { }
    public void OnRemoteProgramResult(string bstrRemoteProgram, RemoteProgramResult lError, bool vbIsExecutable) { }
    public void OnRemoteProgramDisplayed(bool vbDisplayed, uint uDisplayInformation) { }
    public void OnRemoteWindowDisplayed(bool vbDisplayed, ref _RemotableHandle hwnd, RemoteWindowDisplayedAttribute windowAttribute) { }
    public void OnLogonError(int lError) => _owner.RaiseLogonError(lError);
    public void OnFocusReleased(int iDirection) { }
    public void OnUserNameAcquired(string bstrUserName) { }
    public void OnMouseInputModeChanged(bool fMouseModeRelative) { }
    public void OnServiceMessageReceived(string serviceMessage) { }
    public void OnConnectionBarPullDown() { }
    public void OnNetworkStatusChanged(uint qualityLevel, int bandwidth, int rtt) { }
    public void OnDevicesButtonPressed() { }
    public void OnAutoReconnected() => _owner.RaiseAutoReconnected();
    public void OnAutoReconnecting2(int disconnectReason, bool networkAvailable, int attemptCount, int maxAttemptCount) => _owner.RaiseAutoReconnecting();
}
