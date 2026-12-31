using System.IO;
using System.Reflection;
using System.Windows;
using RdpManager.App.Services;
using RdpManager.App.ViewModels;
using RdpManager.Core.Models;
using RdpManager.Core.Security;

namespace RdpManager.App.Rdp;

/// <summary>
/// 界面冒烟（--smoke-ui）：在隔离的临时数据目录创建 Vault 与两条连接，驱动 MainWindow 打开两个会话、
/// 切换标签、关闭窗口，验证 WindowsFormsHost 承载 / Z 序切换 / 事件接线在工作线程消息泵下正常。
/// 结果写入 %TEMP%\rdpmanager-ui-smoke.log，并通过退出码返回结论。
/// </summary>
internal static class UiSmokeTest
{
    public static void Start(Application app)
    {
        // 冒烟期间关闭主窗口不应结束进程，便于继续写日志并显式返回退出码
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var logPath = Path.Combine(Path.GetTempPath(), "rdpmanager-ui-smoke.log");
        File.WriteAllText(logPath, "");
        _ = app.Dispatcher.InvokeAsync(async () => await RunAsync(app, logPath));
    }

    private static void Log(string path, string text) =>
        File.AppendAllText(path, "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + text + "\n");

    private static async Task RunAsync(Application app, string logPath)
    {
        var code = 2;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "rdpmanager-ui-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("RDPMANAGER_DATA_DIR", dir);

            var vault = new VaultService(Path.Combine(dir, "vault.json"), VaultService.MinIterations);
            using (var seed = vault.Create("smoke-password", new VaultData(), useDpapi: false))
            {
                seed.Data.Connections.Add(new ConnectionProfile { DisplayName = "冒烟-1", Host = "127.0.0.1", Port = 1, UserName = "user1", Password = "pw1" });
                seed.Data.Connections.Add(new ConnectionProfile { DisplayName = "冒烟-2", Host = "127.0.0.1", Port = 2, UserName = "user2", Password = "pw2" });
                seed.Save();
            }

            var auth = new AuthService(vault);
            var unlocked = auth.Unlock("smoke-password");
            if (!unlocked.Succeeded || unlocked.Session is null)
            {
                Log(logPath, "FAIL unlock: " + unlocked.Message);
                app.Shutdown(4);
                return;
            }

            var prefs = new UiPreferences { Theme = "Dark" };
            ThemeManager.Apply(prefs.Theme);
            var main = new MainWindow(auth, unlocked.Session, prefs);
            main.Show();
            Log(logPath, "main shown");
            Log(logPath, "mem after shown: " + System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024) + " MB");
            await Task.Delay(700);

            var open = typeof(MainWindow).GetMethod("OpenConnection", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var activate = typeof(MainWindow).GetMethod("ActivateSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var sessions = main.Sessions;
            var clients = (System.Collections.IDictionary)typeof(MainWindow)
                .GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var connections = unlocked.Session.Data.Connections;

            open.Invoke(main, new object[] { connections[0] });
            await Task.Delay(1500);
            Log(logPath, "after open#1: sessions=" + sessions.Count + " clients=" + clients.Count);

            open.Invoke(main, new object[] { connections[1] });
            await Task.Delay(1500);
            Log(logPath, "after open#2: sessions=" + sessions.Count + " clients=" + clients.Count);
            Log(logPath, "mem after 2 sessions: " + System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024) + " MB");
            Log(logPath, "states=" + Describe(sessions));

            activate.Invoke(main, new object[] { sessions[0] });
            await Task.Delay(400);
            Log(logPath, "after switch: " + Describe(sessions));
            var switchedOk = sessions.Count == 2 && sessions[0].IsActive && !sessions[1].IsActive;

            // ── 顶部标签拖拽排序：插入位置计算 + 插入线覆盖层 + 模拟 Drop 交换顺序并还原 ──
            main.UpdateLayout();
            var tabsHost = (FrameworkElement)typeof(MainWindow).GetField("TabsHost", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var tabsCtrl = (System.Windows.Controls.ItemsControl)typeof(MainWindow).GetField("TabsList", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var tabDropLine = (FrameworkElement)typeof(MainWindow).GetField("TabDropLine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var resolveTabInsert = typeof(MainWindow).GetMethod("ResolveTabInsertIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var updateTabIndicator = typeof(MainWindow).GetMethod("UpdateTabDropIndicator", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var clearTabIndicator = typeof(MainWindow).GetMethod("ClearTabDropIndicator", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var dropTab = typeof(MainWindow).GetMethod("DropTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var tabFirstId = sessions[0].ProfileId;
            var tabSecondId = sessions[1].ProfileId;
            var tabDragOk = false;
            var tabDropOk = false;
            var tabContainer0 = tabsCtrl.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
            var tabContainer1 = tabsCtrl.ItemContainerGenerator.ContainerFromIndex(1) as FrameworkElement;
            if (tabContainer0 is not null && tabContainer1 is not null && tabContainer0.ActualWidth > 0 && tabContainer1.ActualWidth > 0)
            {
                var endPt = tabContainer1.TranslatePoint(new Point(tabContainer1.ActualWidth - 2, tabContainer1.ActualHeight / 2), tabsHost);
                var endIndex = (int)resolveTabInsert.Invoke(main, new object[] { endPt })!;
                updateTabIndicator.Invoke(main, new object[] { endPt });
                var tabLineShown = tabDropLine.Visibility == Visibility.Visible;
                clearTabIndicator.Invoke(main, null);
                tabDragOk = endIndex == sessions.Count && tabLineShown && tabDropLine.Visibility == Visibility.Collapsed;

                // 把第一个标签拖到第二个之后 → 顺序互换，再拖回
                dropTab.Invoke(main, new object[] { tabFirstId, endPt });
                var swapped = sessions.Count == 2 && sessions[0].ProfileId == tabSecondId && sessions[1].ProfileId == tabFirstId;
                main.UpdateLayout();
                var movedContainer1 = tabsCtrl.ItemContainerGenerator.ContainerFromIndex(1) as FrameworkElement;
                if (swapped && movedContainer1 is not null && movedContainer1.ActualWidth > 0)
                {
                    var backPt = movedContainer1.TranslatePoint(new Point(movedContainer1.ActualWidth - 2, movedContainer1.ActualHeight / 2), tabsHost);
                    dropTab.Invoke(main, new object[] { tabSecondId, backPt });
                }

                tabDropOk = swapped && sessions.Count == 2 && sessions[0].ProfileId == tabFirstId && sessions[1].ProfileId == tabSecondId;
            }

            Log(logPath, "tab drag indicator=" + tabDragOk + " dropReorder=" + tabDropOk + " order=" + Describe(sessions));

            // ── 新增功能验证：左侧开关（停用即释放会话）与分辨率应用 ──
            var toggle = typeof(MainWindow).GetMethod("ConnectionToggle_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var entry2 = main.Connections.First(c => c.Name.Contains("冒烟-2"));
            toggle.Invoke(main, new object[] { new System.Windows.Controls.Button { DataContext = entry2 }, new RoutedEventArgs() });
            await Task.Delay(500);
            var disabledOk = main.Sessions.Count == 1 && clients.Count == 1 && !main.Connections.First(c => c.Name.Contains("冒烟-2")).Enabled;
            Log(logPath, "after disable#2: sessions=" + main.Sessions.Count + " clients=" + clients.Count + " disabledOk=" + disabledOk);

            // 停用后点击该连接应被拒绝
            open.Invoke(main, new object[] { connections[1] });
            await Task.Delay(300);
            var rejectOk = main.Sessions.Count == 1 && clients.Count == 1;
            Log(logPath, "disabled open rejected=" + rejectOk);

            // 重新开启开关
            var entry2b = main.Connections.First(c => c.Name.Contains("冒烟-2"));
            toggle.Invoke(main, new object[] { new System.Windows.Controls.Button { DataContext = entry2b }, new RoutedEventArgs() });
            await Task.Delay(300);
            var reenabledOk = main.Connections.First(c => c.Name.Contains("冒烟-2")).Enabled;
            Log(logPath, "reenabled=" + reenabledOk);

            // 分辨率应用：对活动会话（冒烟-1）应用 1024×768 预设
            var combo = (System.Windows.Controls.ComboBox)typeof(MainWindow)
                .GetField("SessionResolution", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var preset = ResolutionPresets.Find(1024, 768)!;
            combo.SelectedItem = combo.Items.Cast<object>().First(o => o is ResolutionOption r && r.Width == 1024 && r.Height == 768);
            var apply = typeof(MainWindow).GetMethod("ApplySessionResolution_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var oldClient = clients[connections[0].Id];
            apply.Invoke(main, new object[] { combo, new RoutedEventArgs() });
            await Task.Delay(900);
            var newClient = clients.Contains(connections[0].Id) ? clients[connections[0].Id] : null;
            var clientReplaced = oldClient is not null && newClient is not null && !ReferenceEquals(oldClient, newClient);
            var resolutionOk = connections[0].DesktopWidth == 1024 && connections[0].DesktopHeight == 768
                               && main.Sessions.Count == 1 && clients.Count == 1 && clientReplaced && main.Sessions[0].State != SessionState.Error;
            Log(logPath, "resolution applied: " + connections[0].DesktopWidth + "x" + connections[0].DesktopHeight + " clientReplaced=" + clientReplaced + " state=" + main.Sessions[0].State + " resolutionOk=" + resolutionOk);

            // 设置 / 关于覆盖层能正常显示（验证新增 XAML 与资源）
            var setOverlay = typeof(MainWindow).GetMethod("SetOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!;
            setOverlay.Invoke(main, new object?[] { "settings", true });
            await Task.Delay(250);
            setOverlay.Invoke(main, new object?[] { "about", true });
            await Task.Delay(250);
            var aboutOverlay = (FrameworkElement)typeof(MainWindow).GetField("AboutOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var overlayOk = aboutOverlay.Visibility == Visibility.Visible;
            setOverlay.Invoke(main, new object?[] { null, true });
            await Task.Delay(250);
            Log(logPath, "about overlay ok=" + overlayOk);

            // 解锁 / 首次运行窗口 + 恢复码确认门槛 + 登录页恢复码重置密码
            var unlockOk = false;
            var firstRunRecoveryGateOk = false;
            var recoveryResetUiOk = false;
            try
            {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var unlockVault = new VaultService(Path.Combine(dir, "vault-unlock.json"), VaultService.MinIterations);
                var unlockAuth = new AuthService(unlockVault);
                var unlockWin = new RdpManager.App.Views.UnlockWindow(unlockAuth, isFirstRun: true);
                VaultSession? firstSession = null;
                unlockWin.Unlocked += (_, s) => firstSession = s;
                unlockWin.Show();
                await Task.Delay(200);
                unlockOk = unlockWin.IsVisible;

                var pw1 = (System.Windows.Controls.PasswordBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("Pw1", flags)!.GetValue(unlockWin)!;
                var pw2 = (System.Windows.Controls.PasswordBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("Pw2", flags)!.GetValue(unlockWin)!;
                pw1.Password = "first-run-pass-123";
                pw2.Password = "first-run-pass-123";
                typeof(RdpManager.App.Views.UnlockWindow).GetMethod("Submit", flags)!.Invoke(unlockWin, null);
                await Task.Delay(150);

                var recoveryShow = (FrameworkElement)typeof(RdpManager.App.Views.UnlockWindow).GetField("RecoveryShowPanel", flags)!.GetValue(unlockWin)!;
                var recoveryCodeBox = (System.Windows.Controls.TextBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("RecoveryCodeText", flags)!.GetValue(unlockWin)!;
                var savedCheck = (System.Windows.Controls.CheckBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("RecoverySavedCheck", flags)!.GetValue(unlockWin)!;
                var confirmBtn = (System.Windows.Controls.Button)typeof(RdpManager.App.Views.UnlockWindow).GetField("RecoveryConfirmBtn", flags)!.GetValue(unlockWin)!;
                var issuedCode = recoveryCodeBox.Text;
                var gateBefore = firstSession is null
                                 && recoveryShow.Visibility == Visibility.Visible
                                 && !confirmBtn.IsEnabled
                                 && unlockVault.SupportsRecovery
                                 && RecoveryCode.TryNormalize(issuedCode, out _);
                savedCheck.IsChecked = true;
                await Task.Delay(50);
                var gateAfter = confirmBtn.IsEnabled;
                typeof(RdpManager.App.Views.UnlockWindow).GetMethod("RecoveryConfirm_Click", flags)!
                    .Invoke(unlockWin, new object?[] { confirmBtn, new RoutedEventArgs() });
                await Task.Delay(100);
                firstRunRecoveryGateOk = gateBefore && gateAfter && firstSession is not null;
                Log(logPath, "first-run recovery gate: before=" + gateBefore + " after=" + gateAfter + " session=" + (firstSession is not null));
                firstSession?.Dispose();
                unlockWin.Close();

                // 登录页：使用恢复码重置密码
                var resetAuth = new AuthService(unlockVault);
                var resetWin = new RdpManager.App.Views.UnlockWindow(resetAuth, isFirstRun: false);
                VaultSession? resetSession = null;
                resetWin.Unlocked += (_, s) => resetSession = s;
                resetWin.Show();
                await Task.Delay(150);
                typeof(RdpManager.App.Views.UnlockWindow).GetMethod("SwitchToRecovery_Click", flags)!
                    .Invoke(resetWin, new object?[] { null, new RoutedEventArgs() });
                var recoveryInput = (System.Windows.Controls.TextBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("RecoveryInput", flags)!.GetValue(resetWin)!;
                var resetPw1 = (System.Windows.Controls.PasswordBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("ResetPw1", flags)!.GetValue(resetWin)!;
                var resetPw2 = (System.Windows.Controls.PasswordBox)typeof(RdpManager.App.Views.UnlockWindow).GetField("ResetPw2", flags)!.GetValue(resetWin)!;
                recoveryInput.Text = issuedCode;
                resetPw1.Password = "reset-pass-456";
                resetPw2.Password = "reset-pass-456";
                typeof(RdpManager.App.Views.UnlockWindow).GetMethod("Submit", flags)!.Invoke(resetWin, null);
                await Task.Delay(150);

                var oldPwRejected = false;
                try
                {
                    using var _ = unlockVault.Unlock("first-run-pass-123");
                }
                catch (InvalidPasswordException)
                {
                    oldPwRejected = true;
                }

                var newPwOk = false;
                try
                {
                    using var _ = unlockVault.Unlock("reset-pass-456");
                    newPwOk = true;
                }
                catch
                {
                    // 保持 false
                }

                recoveryResetUiOk = resetSession is not null
                                    && resetSession.Format == VaultService.CurrentFormat
                                    && oldPwRejected
                                    && newPwOk;
                Log(logPath, "recovery reset ui: session=" + (resetSession is not null) + " oldRejected=" + oldPwRejected + " newOk=" + newPwOk);
                resetSession?.Dispose();
                resetWin.Close();
            }
            catch (Exception ex)
            {
                Log(logPath, "unlock window failed: " + ex);
            }

            Log(logPath, "unlock window ok=" + unlockOk + " firstRunGate=" + firstRunRecoveryGateOk + " recoveryResetUi=" + recoveryResetUiOk);

            // 设置弹窗可拖拽调整大小 + 性能/内存选项可保存
            var settingsPanel = (FrameworkElement)typeof(MainWindow).GetField("SettingsPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var w0 = settingsPanel.Width;
            var h0 = settingsPanel.Height;
            var resize = typeof(MainWindow).GetMethod("SettingsResize_DragDelta", BindingFlags.Instance | BindingFlags.NonPublic)!;
            resize.Invoke(main, new object?[] { null, new System.Windows.Controls.Primitives.DragDeltaEventArgs(60, 40) });
            var resizedOk = settingsPanel.Width > w0 && settingsPanel.Height > h0;

            // 每主机“性能与内存”选项：编辑器中「一键省内存」/「恢复默认画质」→ BuildProfileFromEditor 读出
            var fillEditor = typeof(MainWindow).GetMethod("FillEditor", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var buildProfile = typeof(MainWindow).GetMethod("BuildProfileFromEditor", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var perfProfile = new ConnectionProfile { Host = "10.9.9.9", UserName = "u", Port = 3389, DesktopWidth = 1024, DesktopHeight = 768 };
            fillEditor.Invoke(main, new object?[] { perfProfile, "性能测试", false });
            var editorLowMem = typeof(MainWindow).GetMethod("EditorPerfLowMemory_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            editorLowMem.Invoke(main, new object?[] { null, new RoutedEventArgs() });
            var builtLow = (ConnectionProfile?)buildProfile.Invoke(main, null);
            var lowOk = builtLow is not null && builtLow.PerfColorDepth16 && builtLow.PerfDisableBitmapCache && builtLow.PerfDisableVisualEffects && builtLow.PerfDisableRedirection;
            var editorDefault = typeof(MainWindow).GetMethod("EditorPerfDefault_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            editorDefault.Invoke(main, new object?[] { null, new RoutedEventArgs() });
            var builtDefault = (ConnectionProfile?)buildProfile.Invoke(main, null);
            var defaultOk = builtDefault is not null && !builtDefault.PerfColorDepth16 && !builtDefault.PerfDisableBitmapCache && !builtDefault.PerfDisableVisualEffects && !builtDefault.PerfDisableRedirection;
            var perfSavedOk = lowOk && defaultOk;

            // 左侧列表拖拽排序的数据层：Move 后 RefreshConnections 顺序变化，再恢复原顺序
            var storeRef = typeof(MainWindow).GetField("_store", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var moveMethod = storeRef.GetType().GetMethod("Move")!;
            var refresh = typeof(MainWindow).GetMethod("RefreshConnections", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var firstId = main.Connections[0].Id;
            var secondId = main.Connections[1].Id;
            moveMethod.Invoke(storeRef, new object[] { secondId, 0 });
            refresh.Invoke(main, null);
            var movedOk = main.Connections[0].Id == secondId && main.Connections[1].Id == firstId;
            moveMethod.Invoke(storeRef, new object[] { firstId, 0 });
            refresh.Invoke(main, null);
            var reorderOk = movedOk && main.Connections[0].Id == firstId && main.Connections[1].Id == secondId;
            // 拖拽插入线覆盖层：指向第二张卡片上半部 → DropLine 显示；清除后隐藏
            main.UpdateLayout();
            var listHost = (FrameworkElement)typeof(MainWindow).GetField("ListHost", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var listCtrl = (System.Windows.Controls.ItemsControl)typeof(MainWindow).GetField("ConnectionsList", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var dropLine = (FrameworkElement)typeof(MainWindow).GetField("DropLine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var container1 = listCtrl.ItemContainerGenerator.ContainerFromIndex(1) as FrameworkElement;
            var indicatorOk = false;
            if (container1 is not null && container1.ActualHeight > 0)
            {
                var pt = container1.TranslatePoint(new Point(container1.ActualWidth / 2, 4), listHost);
                var upd = typeof(MainWindow).GetMethod("UpdateDropIndicator", BindingFlags.Instance | BindingFlags.NonPublic)!;
                upd.Invoke(main, new object[] { pt });
                var shown = dropLine.Visibility == Visibility.Visible;
                var clear = typeof(MainWindow).GetMethod("ClearDropIndicator", BindingFlags.Instance | BindingFlags.NonPublic)!;
                clear.Invoke(main, null);
                indicatorOk = shown && dropLine.Visibility == Visibility.Collapsed;
            }

            Log(logPath, "editor perf lowMem=" + lowOk + " defaults=" + defaultOk + " reorder=" + reorderOk + " dropLine=" + indicatorOk);
            Log(logPath, "settings resized=" + resizedOk + " perfSaved=" + perfSavedOk);

            var ocxOk = true;
            foreach (var c in clients.Values)
            {
                if (c is AxMsRdpClient ax && (!ax.HasOcx || ax.SinkError is not null))
                {
                    ocxOk = false;
                    Log(logPath, "ax problem: hasOcx=" + ax.HasOcx + " sinkError=" + ax.SinkError);
                }
            }

            // 节点备注：非模态、点击主窗口不消失、保存 / 清空 / 取消 / Esc
            var notesOk = false;
            try
            {
                var innerFlags = BindingFlags.Instance | BindingFlags.NonPublic;
                var openNote = typeof(MainWindow).GetMethod("OpenNoteWindow", innerFlags)!;
                var noteField = typeof(MainWindow).GetField("_noteWindow", innerFlags)!;
                var noteType = typeof(RdpManager.App.Views.NoteWindow);
                var noteBoxField = noteType.GetField("NoteBox", innerFlags)!;
                var saveNote = noteType.GetMethod("Save_Click", innerFlags)!;
                var cancelNote = noteType.GetMethod("Cancel_Click", innerFlags)!;
                var clearNote = noteType.GetMethod("Clear_Click", innerFlags)!;

                openNote.Invoke(main, new object[] { firstId });
                await Task.Delay(250);
                var noteWin = noteField.GetValue(main) as RdpManager.App.Views.NoteWindow;
                var openedOk = noteWin is not null && noteWin.IsVisible && ReferenceEquals(noteWin.Owner, main);

                // 点击外部（激活主窗口）后备注窗口仍保持打开
                main.Activate();
                await Task.Delay(150);
                var nonDismissOk = noteWin is not null && noteWin.IsVisible;

                var box = (System.Windows.Controls.TextBox)noteBoxField.GetValue(noteWin!)!;
                box.Text = "今日事项：\r\n1. 备份\r\n2. 巡检";
                saveNote.Invoke(noteWin, new object?[] { null, new RoutedEventArgs() });
                await Task.Delay(200);
                var savedOk = connections[0].Notes == "今日事项：\n1. 备份\n2. 巡检"
                              && noteField.GetValue(main) is null
                              && main.Connections.First(c => c.Id == firstId).HasNotes;

                openNote.Invoke(main, new object[] { firstId });
                await Task.Delay(200);
                noteWin = (RdpManager.App.Views.NoteWindow)noteField.GetValue(main)!;
                box = (System.Windows.Controls.TextBox)noteBoxField.GetValue(noteWin)!;
                var reopenedOk = box.Text.Contains("今日事项");
                box.Text = "临时修改，应被取消";
                cancelNote.Invoke(noteWin, new object?[] { null, new RoutedEventArgs() });
                await Task.Delay(150);
                var cancelOk = connections[0].Notes == "今日事项：\n1. 备份\n2. 巡检" && noteField.GetValue(main) is null;

                // 清空只清输入框，必须点保存才生效；取消可保留原备注
                openNote.Invoke(main, new object[] { firstId });
                await Task.Delay(200);
                noteWin = (RdpManager.App.Views.NoteWindow)noteField.GetValue(main)!;
                box = (System.Windows.Controls.TextBox)noteBoxField.GetValue(noteWin)!;
                clearNote.Invoke(noteWin, new object?[] { null, new RoutedEventArgs() });
                var clearPendingOk = box.Text == "" && noteWin.IsVisible && connections[0].Notes == "今日事项：\n1. 备份\n2. 巡检";
                saveNote.Invoke(noteWin, new object?[] { null, new RoutedEventArgs() });
                await Task.Delay(200);
                var clearedSavedOk = connections[0].Notes == "" && noteField.GetValue(main) is null
                                     && !main.Connections.First(c => c.Id == firstId).HasNotes;

                // Esc 退出
                openNote.Invoke(main, new object[] { firstId });
                await Task.Delay(200);
                noteWin = (RdpManager.App.Views.NoteWindow)noteField.GetValue(main)!;
                box = (System.Windows.Controls.TextBox)noteBoxField.GetValue(noteWin)!;
                box.Text = "按 Esc 应放弃";
                var source = PresentationSource.FromVisual(noteWin);
                if (source is not null)
                {
                    var esc = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Escape)
                    {
                        RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
                    };
                    noteWin.RaiseEvent(esc);
                }

                await Task.Delay(150);
                var escOk = noteField.GetValue(main) is null && connections[0].Notes == "";
                notesOk = openedOk && nonDismissOk && savedOk && reopenedOk && cancelOk && clearPendingOk && clearedSavedOk && escOk;
                Log(logPath, "note opened=" + openedOk + " nonDismiss=" + nonDismissOk + " saved=" + savedOk + " reopened=" + reopenedOk + " cancel=" + cancelOk + " clearPending=" + clearPendingOk + " clearedSaved=" + clearedSavedOk + " esc=" + escOk);
            }
            catch (Exception ex)
            {
                Log(logPath, "note test failed: " + ex);
            }

            // 托盘行为：X 隐藏到托盘且保留会话；托盘“显示主窗口”恢复；真正关闭时释放会话并清理托盘
            var closeClick = typeof(MainWindow).GetMethod("Close_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var restoreFromTray = typeof(MainWindow).GetMethod("RestoreFromTray", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var trayField = typeof(MainWindow).GetField("_trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var trayIcon = trayField.GetValue(main) as System.Windows.Forms.NotifyIcon;
            closeClick.Invoke(main, new object?[] { main, new RoutedEventArgs() });
            await Task.Delay(150);
            var hiddenToTrayOk = trayIcon is not null && trayIcon.Visible && !main.IsVisible && main.Sessions.Count == 1;
            restoreFromTray.Invoke(main, null);
            await Task.Delay(300);
            var restoredFromTrayOk = main.IsVisible && main.WindowState != WindowState.Minimized && main.Sessions.Count == 1;
            var trayOk = hiddenToTrayOk && restoredFromTrayOk;
            Log(logPath, "tray hide=" + hiddenToTrayOk + " restore=" + restoredFromTrayOk);

            main.Close();
            await Task.Delay(400);
            var closedOk = main.Sessions.Count == 0;
            var trayCleanedOk = trayField.GetValue(main) is null;
            Log(logPath, "after close: sessions=" + main.Sessions.Count + " trayCleaned=" + trayCleanedOk);
            code = sessions.Count == 0 && switchedOk && ocxOk && closedOk && disabledOk && rejectOk && reenabledOk && resolutionOk && overlayOk && resizedOk && perfSavedOk && reorderOk && indicatorOk && tabDragOk && tabDropOk && notesOk && trayOk && trayCleanedOk && unlockOk && firstRunRecoveryGateOk && recoveryResetUiOk ? 0 : 3;
            Log(logPath, "VERIFY ok=" + (code == 0) + " switchedOk=" + switchedOk + " ocxOk=" + ocxOk + " closedOk=" + closedOk + " disabledOk=" + disabledOk + " rejectOk=" + rejectOk + " reenabledOk=" + reenabledOk + " resolutionOk=" + resolutionOk + " overlayOk=" + overlayOk + " resizedOk=" + resizedOk + " perfSavedOk=" + perfSavedOk + " reorderOk=" + reorderOk + " indicatorOk=" + indicatorOk + " tabDragOk=" + tabDragOk + " tabDropOk=" + tabDropOk + " notesOk=" + notesOk + " trayOk=" + trayOk + " trayCleanedOk=" + trayCleanedOk + " unlockOk=" + unlockOk + " firstRunGate=" + firstRunRecoveryGateOk + " recoveryResetUi=" + recoveryResetUiOk);
        }
        catch (Exception ex)
        {
            Log(logPath, "EXCEPTION " + ex);
        }

        app.Shutdown(code);
    }

    private static string Describe(System.Collections.ObjectModel.ObservableCollection<SessionTabVm> sessions)
    {
        var parts = new List<string>();
        foreach (var s in sessions)
        {
            parts.Add(s.Title + ":" + s.State + ":" + (s.IsActive ? "active" : "-"));
        }

        return string.Join(", ", parts);
    }
}
