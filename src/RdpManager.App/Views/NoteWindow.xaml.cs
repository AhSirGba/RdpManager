using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using RdpManager.App.Services;

namespace RdpManager.App.Views;

/// <summary>
/// 单个连接的备注编辑窗口（非模态、不随失焦关闭）。
/// 只能通过「保存」「取消」或 Esc 退出；点击窗口外部或主窗口不会自动关闭。
/// </summary>
public partial class NoteWindow : Window
{
    private const string DefaultHint = "点击窗口外部不会关闭；保存后随备份一起导出与导入。";
    private readonly Func<string, string?> _save;
    private readonly string _originalText;
    private bool _allowClose;

    /// <param name="connectionName">备注所属连接的显示名称。</param>
    /// <param name="initialNote">已保存的备注文本。</param>
    /// <param name="save">保存回调：返回 null 表示成功，否则返回错误信息（窗口保持打开）。</param>
    public NoteWindow(string connectionName, string initialNote, Func<string, string?> save)
    {
        ArgumentNullException.ThrowIfNull(save);
        InitializeComponent();
        _save = save;
        ConnectionNameText.Text = connectionName;
        NoteBox.Text = Normalize(initialNote);
        _originalText = NoteBox.Text;
        HintText.Text = Loc.T(DefaultHint);
        UpdateState();
    }

    /// <summary>把多行文本统一为 \n 并去掉首尾空白，与 CSV 导入导出保持一致。</summary>
    public static string Normalize(string? note) =>
        (note ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>关闭并丢弃未保存的修改（用于取消、Esc、锁定或主窗口关闭）。</summary>
    public void CancelAndClose()
    {
        _allowClose = true;
        Close();
    }

    /// <summary>把焦点交回备注输入框（重复点击同一节点备注按钮时使用）。</summary>
    public void FocusNote()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        NoteBox.Focus();
        NoteBox.CaretIndex = NoteBox.Text.Length;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => FocusNote();

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // 鼠标已提前松开时忽略
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelAndClose();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        // Alt+F4 / 系统关闭统一按“取消”处理，避免跳过保存或取消流程。
        e.Cancel = true;
        Dispatcher.BeginInvoke(new Action(CancelAndClose), DispatcherPriority.Input);
    }

    private void NoteBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (Placeholder is null || CountText is null)
        {
            return;
        }

        UpdateState();
    }

    private void UpdateState()
    {
        var text = NoteBox.Text ?? "";
        Placeholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = Loc.Format("{0} 字", text.Length);
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (NoteBox.Text.Length > 0)
        {
            NoteBox.Clear();
            HintText.Text = Loc.T("已清空输入；点击「保存」后生效，点击「取消」可放弃。");
        }

        NoteBox.Focus();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelAndClose();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var text = Normalize(NoteBox.Text);
        string? error;
        try
        {
            error = _save(text);
        }
        catch (Exception ex)
        {
            error = Loc.T("保存备注失败：") + ex.Message;
        }

        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            NoteBox.Focus();
            return;
        }

        _allowClose = true;
        Close();
    }
}
