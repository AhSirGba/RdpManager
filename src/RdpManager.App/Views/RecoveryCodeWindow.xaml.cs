using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using RdpManager.App.Services;

namespace RdpManager.App.Views;

/// <summary>设置页重新生成恢复码后的确认窗口：必须勾选“已保存”才能关闭，避免用户漏存新恢复码。</summary>
public partial class RecoveryCodeWindow : Window
{
    private bool _confirmed;

    public RecoveryCodeWindow(string recoveryCode)
    {
        InitializeComponent();
        RecoveryCodeText.Text = recoveryCode;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        RecoveryCodeText.Focus();
        RecoveryCodeText.SelectAll();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_confirmed)
        {
            e.Cancel = true;
        }
    }

    private void SavedCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ConfirmBtn is not null)
        {
            ConfirmBtn.IsEnabled = SavedCheck.IsChecked == true;
        }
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

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (SavedCheck.IsChecked != true)
        {
            return;
        }

        _confirmed = true;
        DialogResult = true;
    }
}
