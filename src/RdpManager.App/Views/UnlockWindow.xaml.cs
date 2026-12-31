using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using RdpManager.App.Services;
using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.App.Views;

/// <summary>首次运行时的“设置登录密码 / 确认恢复码已保存”窗口，以及每次启动/锁定后的“解锁 / 恢复码重置密码”窗口。</summary>
public partial class UnlockWindow : Window
{
    private enum Mode
    {
        FirstRunPassword,
        FirstRunRecovery,
        Unlock,
        RecoveryReset,
    }

    private readonly AuthService _auth;
    private Mode _mode;
    private VaultSession? _pendingFirstRunSession;
    private string? _pendingFirstRunVaultPath;
    private DispatcherTimer? _cooldownTimer;
    private DateTime _cooldownUntilUtc;

    /// <summary>解锁成功（或首次创建 Vault 且用户确认已保存恢复码）后触发，参数为已解锁的会话。</summary>
    public event EventHandler<VaultSession>? Unlocked;

    public UnlockWindow(AuthService auth, bool isFirstRun)
    {
        InitializeComponent();
        _auth = auth;
        ShowMode(isFirstRun ? Mode.FirstRunPassword : Mode.Unlock);
    }

    private void ShowMode(Mode mode)
    {
        _mode = mode;
        HideError();
        FirstRunPanel.Visibility = mode == Mode.FirstRunPassword ? Visibility.Visible : Visibility.Collapsed;
        UnlockPanel.Visibility = mode == Mode.Unlock ? Visibility.Visible : Visibility.Collapsed;
        RecoveryResetPanel.Visibility = mode == Mode.RecoveryReset ? Visibility.Visible : Visibility.Collapsed;
        RecoveryShowPanel.Visibility = mode == Mode.FirstRunRecovery ? Visibility.Visible : Visibility.Collapsed;
        SubmitBtn.Visibility = mode == Mode.FirstRunRecovery ? Visibility.Collapsed : Visibility.Visible;
        ForgotNoticePanel.Visibility = mode == Mode.FirstRunRecovery ? Visibility.Collapsed : Visibility.Visible;

        switch (mode)
        {
            case Mode.FirstRunPassword:
                TitleText.Text = Loc.T("远程桌面中心");
                SubtitleText.Text = Loc.T("首次使用：请设置一个登录密码，用于加密保存所有连接与密码。");
                SubmitBtn.Content = Loc.T("创建并进入");
                ForgotNoticeTitle.Text = Loc.T("忘记密码说明");
                ForgotNoticeText.Text = Loc.T("请牢记登录密码，并在下一步妥善保存恢复码。忘记登录密码且没有恢复码时，数据将无法恢复；本软件没有后门，开发者或客服也无法帮您找回或绕过。");
                break;
            case Mode.FirstRunRecovery:
                TitleText.Text = Loc.T("保存恢复码");
                SubtitleText.Text = Loc.T("登录密码已设置。请立即保存恢复码，它只显示这一次。");
                RecoverySavedCheck.IsChecked = false;
                RecoveryConfirmBtn.IsEnabled = false;
                CopyHint.Text = "";
                break;
            case Mode.Unlock:
                TitleText.Text = Loc.T("远程桌面中心");
                SubtitleText.Text = Loc.T("输入登录密码以解锁");
                SubmitBtn.Content = Loc.T("解锁");
                ForgotNoticeTitle.Text = Loc.T("忘记密码说明");
                ForgotNoticeText.Text = Loc.T("忘记登录密码且没有保存恢复码，数据将无法恢复；本软件没有后门，无法通过机器码、客服或万能码绕过。如已保存恢复码，请点击上方「使用恢复码重置密码」。");
                break;
            case Mode.RecoveryReset:
                TitleText.Text = Loc.T("重置登录密码");
                SubtitleText.Text = Loc.T("输入恢复码和新的登录密码。");
                SubmitBtn.Content = Loc.T("重置密码并解锁");
                ForgotNoticeTitle.Text = Loc.T("没有恢复码怎么办？");
                ForgotNoticeText.Text = _auth.SupportsRecovery
                    ? Loc.T("恢复码仅在忘记登录密码时使用；没有恢复码将无法恢复数据，本软件没有后门。重置后旧登录密码立即失效，原恢复码在主动「重新生成恢复码」前仍然有效。")
                    : Loc.T("当前数据是旧格式（Format 1），尚未启用恢复码。请先用登录密码解锁，在「设置 → 重新生成恢复码」中生成并保存恢复码。");
                break;
        }
    }

    private void FocusCurrentInput()
    {
        switch (_mode)
        {
            case Mode.FirstRunPassword:
                Pw1.Focus();
                break;
            case Mode.FirstRunRecovery:
                RecoveryCodeText.Focus();
                RecoveryCodeText.SelectAll();
                break;
            case Mode.Unlock:
                Pw.Focus();
                break;
            case Mode.RecoveryReset:
                RecoveryInput.Focus();
                break;
        }
    }

    private void Pw1_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (StrengthText is null)
        {
            return;
        }

        var result = PasswordPolicy.Evaluate(Pw1.Password);
        var (textKey, segmentKey) = result.Level switch
        {
            PasswordStrengthLevel.Weak => ("Brush.Danger", "Brush.Danger"),
            PasswordStrengthLevel.Fair => ("Brush.Warning", "Brush.Warning"),
            PasswordStrengthLevel.Good or PasswordStrengthLevel.Strong => ("Brush.Success", "Brush.Success"),
            _ => ("Brush.TextMuted", "Brush.Border"),
        };
        var lit = result.Level == PasswordStrengthLevel.Empty ? 0 : Math.Max(1, result.Score);
        var segments = new[] { Seg1, Seg2, Seg3, Seg4 };
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i].Background = (System.Windows.Media.Brush)FindResource(i < lit ? segmentKey : "Brush.Border");
        }

        StrengthText.Text = result.Level == PasswordStrengthLevel.Empty ? "" : Loc.T("密码强度：") + Loc.T(result.Label);
        StrengthText.Foreground = (System.Windows.Media.Brush)FindResource(textKey);
        StrengthHint.Text = Loc.T(result.Hint);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => FocusCurrentInput();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Password_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Submit();
        }
    }

    private void Submit_Click(object sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        if (!SubmitBtn.IsEnabled)
        {
            return;
        }

        HideError();
        switch (_mode)
        {
            case Mode.FirstRunPassword:
                SubmitFirstRun();
                break;
            case Mode.Unlock:
                SubmitUnlock();
                break;
            case Mode.RecoveryReset:
                SubmitRecoveryReset();
                break;
        }
    }

    private void SubmitFirstRun()
    {
        var p1 = Pw1.Password;
        var p2 = Pw2.Password;
        var validation = VaultService.ValidatePassword(p1);
        if (validation is not null)
        {
            ShowError(validation);
            Pw1.Focus();
            return;
        }

        if (!string.Equals(p1, p2, StringComparison.Ordinal))
        {
            ShowError(Loc.T("两次输入的密码不一致，请重新输入。"));
            Pw2.SelectAll();
            Pw2.Focus();
            return;
        }

        SubmitBtn.IsEnabled = false;
        try
        {
            var result = _auth.Initialize(p1, new VaultData(), useDpapi: true);
            if (result.Succeeded && result.Session is not null)
            {
                var code = result.RecoveryCode ?? result.Session.RecoveryCode;
                if (string.IsNullOrWhiteSpace(code))
                {
                    // 极端异常：Vault 已创建但未拿到恢复码，删除刚创建的文件避免用户丢失恢复码
                    var broken = result.Session;
                    broken.Dispose();
                    TryDeleteVaultFile(_auth.Vault.VaultPath);
                    ShowError(Loc.T("创建失败：未能生成恢复码，请重试。"));
                    return;
                }

                _pendingFirstRunSession = result.Session;
                _pendingFirstRunVaultPath = _auth.Vault.VaultPath;
                RecoveryCodeText.Text = code;
                Pw1.Password = "";
                Pw2.Password = "";
                ShowMode(Mode.FirstRunRecovery);
                FocusCurrentInput();
                return;
            }

            ShowError(string.IsNullOrEmpty(result.Message) ? Loc.T("创建失败，请重试。") : result.Message);
        }
        catch (Exception ex)
        {
            ShowError(Loc.T("创建失败：") + ex.Message);
        }
        finally
        {
            SubmitBtn.IsEnabled = true;
        }
    }

    private void RecoverySavedCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (RecoveryConfirmBtn is not null)
        {
            RecoveryConfirmBtn.IsEnabled = RecoverySavedCheck.IsChecked == true;
        }
    }

    private void RecoveryConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingFirstRunSession is null || RecoverySavedCheck.IsChecked != true)
        {
            return;
        }

        var session = _pendingFirstRunSession;
        _pendingFirstRunSession = null;
        _pendingFirstRunVaultPath = null;
        Unlocked?.Invoke(this, session);
    }

    private void CopyRecovery_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(RecoveryCodeText.Text);
            CopyHint.Text = Loc.T("已复制到剪贴板，请粘贴到安全位置保存。");
        }
        catch (Exception ex)
        {
            CopyHint.Text = Loc.T("复制失败，请手动抄写保存：") + ex.Message;
        }
    }

    private void SwitchToRecovery_Click(object sender, RoutedEventArgs e)
    {
        RecoveryInput.Text = "";
        ResetPw1.Password = "";
        ResetPw2.Password = "";
        ShowMode(Mode.RecoveryReset);
        if (!_auth.SupportsRecovery)
        {
            ShowError(Loc.T("当前数据尚未启用恢复码（Format 1）。请先用登录密码解锁，在「设置 → 重新生成恢复码」中启用。"));
        }

        RecoveryInput.Focus();
    }

    private void BackToLogin_Click(object sender, RoutedEventArgs e)
    {
        RecoveryInput.Text = "";
        ResetPw1.Password = "";
        ResetPw2.Password = "";
        ShowMode(Mode.Unlock);
        Pw.Focus();
    }

    private void SubmitUnlock()
    {
        if (DateTime.UtcNow < _cooldownUntilUtc)
        {
            return;
        }

        SubmitBtn.IsEnabled = false;
        try
        {
            var result = _auth.Unlock(Pw.Password);
            switch (result.Status)
            {
                case UnlockStatus.Success when result.Session is not null:
                    Unlocked?.Invoke(this, result.Session);
                    return;
                case UnlockStatus.Throttled:
                    StartCooldown(result.RetryAfter);
                    ShowError(result.Message);
                    Pw.SelectAll();
                    return;
                case UnlockStatus.Corrupted:
                    ShowError(result.Message);
                    return;
                default:
                    ShowError(string.IsNullOrEmpty(result.Message) ? Loc.T("登录密码不正确。") : result.Message);
                    Pw.SelectAll();
                    Pw.Focus();
                    return;
            }
        }
        catch (Exception ex)
        {
            ShowError(Loc.T("解锁失败：") + ex.Message);
        }
        finally
        {
            if (DateTime.UtcNow >= _cooldownUntilUtc)
            {
                SubmitBtn.IsEnabled = true;
            }
        }
    }

    private void SubmitRecoveryReset()
    {
        if (DateTime.UtcNow < _cooldownUntilUtc)
        {
            return;
        }

        var code = RecoveryInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            ShowError(Loc.T("请输入恢复码。"));
            RecoveryInput.Focus();
            return;
        }

        if (!RecoveryCode.TryNormalize(code, out _))
        {
            ShowError(Loc.T("恢复码格式不正确，应为 20 位字母数字（可带连字符）。"));
            RecoveryInput.SelectAll();
            RecoveryInput.Focus();
            return;
        }

        var p1 = ResetPw1.Password;
        var p2 = ResetPw2.Password;
        var validation = VaultService.ValidatePassword(p1);
        if (validation is not null)
        {
            ShowError(validation);
            ResetPw1.Focus();
            return;
        }

        if (!string.Equals(p1, p2, StringComparison.Ordinal))
        {
            ShowError(Loc.T("两次输入的新密码不一致，请重新输入。"));
            ResetPw2.SelectAll();
            ResetPw2.Focus();
            return;
        }

        SubmitBtn.IsEnabled = false;
        try
        {
            var result = _auth.ResetPasswordWithRecovery(code, p1);
            switch (result.Status)
            {
                case UnlockStatus.Success when result.Session is not null:
                    RecoveryInput.Text = "";
                    ResetPw1.Password = "";
                    ResetPw2.Password = "";
                    Unlocked?.Invoke(this, result.Session);
                    return;
                case UnlockStatus.Throttled:
                    StartCooldown(result.RetryAfter);
                    ShowError(result.Message);
                    RecoveryInput.SelectAll();
                    return;
                case UnlockStatus.InvalidRecoveryCode:
                    ShowError(string.IsNullOrEmpty(result.Message) ? Loc.T("恢复码不正确。") : result.Message);
                    RecoveryInput.SelectAll();
                    RecoveryInput.Focus();
                    return;
                case UnlockStatus.Corrupted:
                case UnlockStatus.RecoveryNotAvailable:
                case UnlockStatus.InvalidInput:
                default:
                    ShowError(string.IsNullOrEmpty(result.Message) ? Loc.T("重置失败，请重试。") : result.Message);
                    return;
            }
        }
        catch (Exception ex)
        {
            ShowError(Loc.T("重置失败：") + ex.Message);
        }
        finally
        {
            if (DateTime.UtcNow >= _cooldownUntilUtc)
            {
                SubmitBtn.IsEnabled = true;
            }
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorText.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void StartCooldown(TimeSpan remaining)
    {
        var wait = remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(60);
        _cooldownUntilUtc = DateTime.UtcNow + wait;
        SubmitBtn.IsEnabled = false;
        _cooldownTimer?.Stop();
        _cooldownTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _cooldownTimer.Tick += (_, _) =>
        {
            var left = _cooldownUntilUtc - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                _cooldownTimer?.Stop();
                if (_mode != Mode.FirstRunRecovery)
                {
                    SubmitBtn.IsEnabled = true;
                }

                HideError();
                FocusCurrentInput();
                return;
            }

            var seconds = (int)Math.Ceiling(left.TotalSeconds);
            ErrorText.Text = Loc.Format("尝试次数过多，请在 {0} 秒后重试。", seconds);
            ErrorText.Visibility = Visibility.Visible;
        };
        _cooldownTimer.Start();
    }

    private void CleanupUnconfirmedFirstRun()
    {
        var pending = _pendingFirstRunSession;
        _pendingFirstRunSession = null;
        var path = _pendingFirstRunVaultPath;
        _pendingFirstRunVaultPath = null;
        if (pending is null)
        {
            return;
        }

        pending.Dispose();
        if (!string.IsNullOrWhiteSpace(path))
        {
            TryDeleteVaultFile(path);
        }
    }

    private static void TryDeleteVaultFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            var temp = path + ".tmp";
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _cooldownTimer?.Stop();
        CleanupUnconfirmedFirstRun();
        base.OnClosed(e);
    }
}
