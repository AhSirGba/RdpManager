# RdpManager v1.6.2 更新说明

- 修复 v1.6.1 中远程桌面内已打开的程序窗口无法拖动的问题：移除了对 RDP ActiveX 控件 `WM_MOUSEACTIVATE` 与鼠标按下消息的拦截，避免破坏控件自身的鼠标捕获与拖动流程。
- 保留窗口最小化到任务栏 / 从托盘还原 / 切换标签后自动把焦点交还给当前 RDP 控件的修复，首次点击无响应问题仍按 v1.6.1 思路处理。
- 发布包更新为 `RdpManager-v1.6.2-portable.exe` 与 `RdpManager-v1.6.2-setup.exe`，附 `SHA256SUMS.txt`。
