using System.IO;
using System.Windows;
using RdpManager.App.Rdp;
using RdpManager.App.Services;
using RdpManager.App.Views;
using RdpManager.Core.Security;
using RdpManager.Core.Storage;

namespace RdpManager.App;

public partial class App : Application
{
    private const string MutexName = @"Local\RdpManager.SingleInstance";
    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private MainWindow? _mainWindow;

    private static string ErrorLogPath => Path.Combine(AppPaths.DataDir, "startup-error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            WriteErrorLog(Loc.T("界面线程未处理异常"), args.Exception);
            args.Handled = true;
            try
            {
                MessageBox.Show("发生未处理的错误：\n" + args.Exception.Message + "\n\n详细信息已写入：\n" + ErrorLogPath, "远程桌面中心", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // 忽略提示框失败
            }
        };

        try
        {
            if (e.Args.Contains("--smoke-ax", StringComparer.OrdinalIgnoreCase))
            {
                Shutdown(AxSmokeTest.Run());
                return;
            }

            if (e.Args.Contains("--smoke-ui", StringComparer.OrdinalIgnoreCase))
            {
                UiSmokeTest.Start(this);
                return;
            }

            // 单实例：避免两个进程同时写同一个 Vault
            _instanceMutex = new Mutex(true, MutexName, out _ownsMutex);
            if (!_ownsMutex)
            {
                MessageBox.Show(Loc.T("「远程桌面中心」已经在运行中。"), Loc.T("远程桌面中心"), MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            var prefs = UiPreferences.Load();
            Loc.SetLanguage(prefs.Language);
            ThemeManager.Apply(prefs.Theme);

            var auth = new AuthService(new VaultService(AppPaths.VaultPath));
            ShowUnlock(auth, prefs, !auth.IsInitialized);
        }
        catch (Exception ex)
        {
            ShowStartupError(ex);
        }
    }

    private void ShowUnlock(AuthService auth, UiPreferences prefs, bool isFirstRun)
    {
        var unlock = new UnlockWindow(auth, isFirstRun);
        unlock.Unlocked += (_, session) =>
        {
            try
            {
                var main = new MainWindow(auth, session, prefs);
                _mainWindow = main;
                MainWindow = main;
                main.Show();
                main.Activate();
                unlock.Close();
            }
            catch (Exception ex)
            {
                ShowStartupError(ex);
            }
        };
        unlock.Closed += (_, _) =>
        {
            if (_mainWindow is null)
            {
                Shutdown(0);
            }
        };
        unlock.Show();
    }

    private static void WriteErrorLog(string title, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllText(ErrorLogPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + title + ": " + ex + Environment.NewLine + Environment.NewLine);
        }
        catch
        {
            // 日志写入失败时忽略
        }
    }

    /// <summary>启动失败时不再静默退出：写日志并弹窗告知具体原因。</summary>
    private void ShowStartupError(Exception ex)
    {
        WriteErrorLog(Loc.T("启动失败"), ex);
        try
        {
            MessageBox.Show("启动失败：\n" + ex.Message + "\n\n详细信息已写入：\n" + ErrorLogPath, "远程桌面中心", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // 忽略提示框失败
        }

        Shutdown(1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _mainWindow?.DisposeTrayIcon();
        }
        catch
        {
            // 忽略托盘清理失败
        }

        if (_ownsMutex)
        {
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch
            {
                // 忽略释放失败
            }
        }

        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
