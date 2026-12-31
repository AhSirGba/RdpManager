# 远程桌面中心（RdpManager）

在单个 Windows 桌面应用里管理多个 RDP 远程桌面连接：保存连接与密码、点击即自动登录、顶部标签栏秒切会话（不重连）、标签可自定义名称与颜色、登录密码保护本地数据。

当前版本：**1.7.0**（版本号定义于 `src/RdpManager.App/RdpManager.App.csproj`，界面「关于」中同步显示；使用 Git 管理提交记录与版本标签）

**English (brief):** RdpManager is a Windows desktop app for managing multiple RDP connections with saved credentials, instant tab switching without reconnecting, per-connection notes, encrypted local vault, and Simplified Chinese / Traditional Chinese / English UI. Free for personal use. Author: AhSir — https://www.ahsir-gba.com


## 版本记录

- **v1.7.0**：设置新增界面语言（简体中文默认、繁體中文、English，实时切换并保存）；关于页新增作者「由【阿Sir】开发与维护」与项目网站 https://www.ahsir-gba.com；补充个人免费使用许可与功能/使用说明
- **v1.6.2**：修复 v1.6.1 中拦截 RDP ActiveX 鼠标激活消息导致远程桌面窗口无法拖动的问题；移除消息拦截，仅保留窗口还原/激活时恢复输入焦点的修复
- **v1.6.1**：修复窗口最小化到任务栏或从托盘还原后，第一次点击远程桌面窗口无响应（需再点一次）的问题；还原时自动把输入焦点交还给当前 RDP 会话，并确保首次鼠标点击直接转发到远程桌面
- **v1.6.0**：左侧每个连接节点新增备注小按钮，点击打开非模态备注框记录每天的重要事项；支持「保存 / 清空 / 取消」与 `Esc` 退出，点击窗口外部不会关闭；备注保存到加密 Vault，并随普通 CSV / 加密备份一起导出与导入
- **v1.5.0**：导入导出加密化拆分：普通导出不再包含密码；新增「导出加密备份」（独立备份密码，密码列使用 AES-256-GCM 密文）；导入自动识别模板明文密码与加密备份；左侧连接列表同步显示已打开会话与当前激活标记
- **v1.4.0**：新增「忘记密码说明」；Vault 升级为 **Format 2 + 恢复码**：首次设置登录密码时生成一次性展示的恢复码并要求勾选确认已保存，设置页支持「重新生成恢复码」，登录页支持「使用恢复码重置密码」；旧 Format 1 数据保持兼容并可在重新生成恢复码时迁移
- **v1.3.0**：导入 `.rdp` 文件时对主机信息（主机 + 端口）重复项提示并确认跳过；左侧列表底部新增「一键批量开机」按钮
- **v1.2.0**：此前版本（连接列表拖拽排序、CSV 导入导出扩展、关闭到托盘等）

- 技术栈：C# / .NET 8、WPF（界面）+ Windows Forms 宿主 `mstscax.dll` 的 Remote Desktop ActiveX 控件（`MsRdpClient`）
- 无第三方远程桌面组件：直接复用系统自带的 RDP ActiveX 控件，因此与 `mstsc.exe` 使用同一套协议栈（CredSSP / NLA、RDP 8+ 图形管线）

## 功能特性

| 需求 | 实现 |
| --- | --- |
| 连接管理 | 左侧连接列表保存主机、端口、用户名、域、密码与常用 RDP 选项；单击连接即用保存的密码自动登录；支持新建 / 编辑 / 重命名 / 复制 / 删除；每项带启用开关（默认开），关闭会断开并释放该连接的会话以节省内存 |
| 节点备注 | 每个连接节点右侧（启停开关左边）带备注小按钮，已填写备注时按钮高亮；点击打开非模态备注框，可多行记录每天的重要事项，支持「保存 / 清空 / 取消」与 `Esc` 退出；点击备注窗口外部不会关闭；备注随连接一起加密保存，并随 CSV / 加密备份导出与导入 |
| 快速切换 | 顶部标签栏；每个会话是一个常驻的 ActiveX 实例，切换标签只调整 Z 序（`BringToFront`），**不销毁、不重建、不重连**；按住标签左右拖动可调整已打开标签的显示顺序（拖动时显示高亮插入线，松手立即生效） |
| 自定义标识 | 标签可双击或 `F2` 重命名（同步为连接的显示名称），可在编辑器里为每个连接挑选标签颜色 |
| 性能与 UI | 原生 WPF 深色 / 浅色 Fluent 风格界面，会话切换为纯窗口 Z 序切换；无边框窗口、自定义标题栏、覆盖层编辑器 |
| 最小化到托盘 | 点击标题栏右上角 `×` 会隐藏到系统托盘并保留已打开会话与后台自动锁定；左键单击托盘图标恢复窗口；右键托盘图标选择「退出」才真正退出并释放全部会话（最小化按钮 `—` 仍为普通最小化） |
| 安全设置 | 首次运行设置登录密码（至少 8 位，带强度提示）并生成恢复码（必须确认已保存）；启动 / 手动锁定 / 空闲自动锁定后都需要重新输入密码；登录页明确提示“忘记登录密码且没有保存恢复码将无法恢复数据，本软件没有后门”，并提供“使用恢复码重置密码”入口 |
| 导入 / 导出 | 标题栏设置下拉（设置 / 关于）→ 设置内可导出不含密码的连接列表 CSV、导出密码列加密的备份 CSV、生成导入模板（含标签颜色与 4 项内存优化列），以及自动识别明文模板 / 加密备份的批量导入 |

其他：

- 程序图标：蓝紫渐变圆角方块 + 白色 R + 三点（多尺寸 ICO 嵌入 exe，窗口 / 任务栏 / 解锁窗口 / 关于界面一致；可用 `python tools/make_icon.py` 重新生成 `src/RdpManager.App/Assets/app.ico`）
- 主题：深色 / 浅色 / 跟随系统，实时切换；**默认跟随系统**（旧版本未手动选择过主题的用户会从原默认“深色”自动迁移为跟随系统）
- 空闲自动锁定（系统空闲判定，RDP 会话内的键鼠操作同样计入），触发后断开全部会话并回到锁屏
- 修改登录密码（不改变已保存的连接数据；恢复码保持不变）
- 恢复码：首次设置登录密码时生成 20 位 Crockford Base32 恢复码（5 组 4 位，100 位随机熵），只展示一次并需勾选“我已妥善保存恢复码”后才能进入应用；关闭未确认的首次运行窗口会删除刚创建但尚未确认的 Vault，避免留下“看不见恢复码”的半成品；设置页「重新生成恢复码」会让旧恢复码立即失效并再次强制确认保存
- 使用恢复码重置密码：登录页点击「使用恢复码重置密码」，输入恢复码 + 新密码（两次确认）后即可解出数据密钥并用新密码重新封装；重置后旧密码立即失效、数据保留，原恢复码在主动重新生成前仍然有效；恢复码错误与密码错误共用 5 次冷却 60 秒限制
- 导入 / 导出 `.rdp` 文件（支持多选导入、拖拽文件到窗口导入；导出不含密码）；导入时若主机信息（主机地址 + 端口）与现有连接或本次其他文件相同，会列出重复项并弹窗确认，可选择跳过重复项、仍然全部导入或取消导入
- 左侧列表底部提供「一键批量开机」按钮：同时打开左侧列表中所有处于开启状态（开关打开）且尚未打开的连接
- **节点备注**：左侧每个连接节点启停开关左侧有备注小按钮（已有备注时呈强调色）；点击打开独立备注窗口，支持多行文本记录每天的重要事项，窗口无关闭叉号，点击主窗口等外部区域不会消失，只能通过「保存」「取消」或 `Esc` 退出（锁定 / 退出程序 / 删除对应连接时自动放弃未保存内容）；「清空」仅清空输入框，需点击「保存」才会写入空备注；保存后立即加密写入 Vault，连接列表中的高亮状态同步刷新；同一时间只保留一个备注窗口，打开其他节点备注前需先保存或取消当前备注；备注写入 CSV 的 `备注` 列，导出连接列表、导出加密备份、导入连接列表 / 备份时自动带入（多行文本按 CSV 引号规则转义）
- 连接列表 CSV 导出 / 批量导入（设置 → 导入 / 导出连接列表）：CSV 列 `名称,主机,端口,用户名,域,密码,分辨率,颜色,分组,备注,启用,一键省内存,16位颜色深度,关闭位图缓存,关闭远程视觉特效,关闭外设重定向`，UTF-8 带 BOM 可直接用 Excel 编辑；「导出连接列表…」不写密码；「导出加密备份…」会要求设置独立备份密码，密码列使用 PBKDF2-SHA256（600,000 次迭代）+ AES-256-GCM 加密为密文（文件头以 `# RDP-MANAGER-BACKUP v1` 注释行标识，主机、用户名等其余列仍为明文，请妥善保管）；「生成导入模板…」得到带示例行的模板，编辑后「导入连接列表 / 备份…」逐行校验并导入（自动识别模板明文密码 CSV 或加密备份 CSV，加密备份需输入导出时设置的备份密码；无效行会跳过并在结果中列出原因）；与现有连接（或 CSV 内前面某行）完全相同的条目会自动跳过并在结果中汇总，重复导入同一份文件不会产生重复连接（导出的 CSV 不含密码时，空密码/空颜色视为“未指定”参与比较；加密备份先解密再按同样规则去重）；分辨率写 `1920x1080` 形式，启用写 `是`/`否`；颜色列可填 `#RRGGBB`（可省略 `#`）或预设色名 `蓝/紫/粉/橙/绿/青/红/灰`；4 项内存优化列均填 `是`/`否`，单项填写优先，单项留空时由 `一键省内存`（`是` = 4 项全开，`否` = 4 项全关）统一决定，均留空则沿用新连接默认值（默认仅关闭远程视觉特效）；导出时 `一键省内存` 列表示 4 项优化是否全部开启；性能优化项不参与“重复条目”判定
- 标题栏齿轮按钮为下拉菜单：**设置**（主题、自动锁定、修改登录密码、重新生成恢复码、导入 / 导出、数据与安全信息）与**关于**（版本、数据文件位置、功能简介）
- 设置弹窗右下角可拖拽调整大小（最小 480×420，最大不超过主窗口，尺寸记忆在 `ui.json`）；修改登录密码的三个输入框分别带「当前登录密码 / 新登录密码（至少 8 位）/ 确认新登录密码」标签，新密码下方实时显示强度条与建议；「重新生成恢复码」需二次确认，新恢复码窗口必须勾选“我已妥善保存新的恢复码”后才能关闭
- 断线自动重连（可关闭）、连接错误码提示、双击 / 右键重连
- 单实例保护，避免两个进程同时写同一个数据文件
- 分辨率预设：连接编辑器内下拉选择常用分辨率（1024×768 … 3840×2160）；已打开的会话顶部工具条可选择分辨率并点击「应用」生效——应用时会保存配置并**释放旧会话控件、按新分辨率重建并自动重连**（与关闭左侧开关再打开同一路径，避免旧控件断开后立即重连导致的白屏）
- 左侧连接列表与右侧会话区之间有可拖拽分隔条（宽度范围 200–520 像素，退出时记住宽度）
- 登录密码最少 8 位，首次设置与修改密码时显示 4 段强度条与改进建议
- 性能与内存选项（**按每台主机单独设置**：连接编辑器 → 性能与内存，保存后重新连接该主机生效）：16 位颜色深度、关闭位图缓存、关闭远程视觉特效（壁纸/窗口拖动/菜单动画/主题，新连接默认开启即默认关闭特效）、关闭外设重定向（音频/驱动器/打印机/智能卡，剪贴板保留）；编辑器内提供「一键省内存」与「恢复默认画质」；不再提供全局选项；打开很多会话前建议优先降低分辨率预设，或关闭左侧开关释放不用的会话
- 左侧连接列表支持**鼠标拖动排序**：按住卡片移动超过系统拖拽阈值即开始拖动（拖动过程中不会触发连接），鼠标所指卡片的上边缘或下边缘会在独立覆盖层（`Canvas` + 4px 高亮插入线，带蓝色光晕）上显示插入线，松手后新顺序立即加密保存；拖到列表空白处移到末尾；点击开关（启停）不会触发拖拽或连接

## 快捷键

| 快捷键 | 作用 |
| --- | --- |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | 切换到下一个 / 上一个会话标签 |
| `Ctrl+1` … `Ctrl+9` | 切换到第 1–9 个标签 |
| `F2`（或双击标签） | 重命名当前标签 |
| `Ctrl+N` | 新建连接 |
| `Ctrl+W` | 关闭当前标签 |
| `Ctrl+L` | 立即锁定 |
| `Ctrl+F` | 聚焦连接搜索框 |
| `Ctrl+B` | 显示 / 隐藏左侧连接列表 |
| `Ctrl+,` | 打开设置 |
| `F11` | 沉浸全屏（隐藏标题栏、标签栏、侧栏与状态栏）；`Esc` 退出全屏，或关闭覆盖层 |
| `Esc` | 关闭备注窗口（放弃未保存修改）/ 关闭当前覆盖层 / 退出沉浸全屏 |

## 系统要求

- Windows 10 1809+ / Windows 11（开发与验证环境：Windows 11 Pro）
- 运行：.NET 8 Desktop Runtime（x64），或使用 `-SelfContained` 自包含发布
- 系统组件：`mstscax.dll`（所有 Windows 桌面版自带）

## 构建与运行

```powershell
# 还原 + 编译
dotnet build RdpManager.sln -c Release

# 运行（Debug）
dotnet run --project src\RdpManager.App\RdpManager.App.csproj

# 单元测试（71 项）
dotnet test tests\RdpManager.Tests\RdpManager.Tests.csproj

# 发布（依赖 .NET 8 Desktop Runtime，输出到 dist\）
.\publish.ps1

# 自包含发布（目标机器无需安装 .NET）
.\publish.ps1 -SelfContained
```

发布目录中的 `RdpManager.exe` 与 `Interop.MSTSCLib.dll` 需放在同一目录（发布脚本会自动复制）。

### 打包发布（便携版 / 安装版）

```powershell
# 一键打包：自包含单文件便携版 + Inno Setup 安装包，输出到 releases\v<版本>\
.\package.ps1

# 复用 .tmp\publish-portable 中已生成的便携版 exe，仅重新编译安装包
.\package.ps1 -SkipPublish

# 指定输出目录 / Inno Setup 目录
.\package.ps1 -OutputDir D:\release -InnoSetupDir "C:\Program Files (x86)\Inno Setup 7"
```

- 依赖：.NET 8 SDK（或设置 `DOTNET_ROOT`）与 Inno Setup 7 的 `ISCC.exe`（默认查找 `.tmp\tools\InnoSetup7`、`INNO_SETUP_HOME`、`PATH` 及默认安装目录）
- 产物：`RdpManager-v<版本>-portable.exe`（自包含单文件，目标机器无需安装 .NET）、`RdpManager-v<版本>-setup.exe`（按用户安装，无需管理员权限，默认安装到 `%LOCALAPPDATA%\Programs\RdpManager`，自动创建开始菜单与可选桌面快捷方式）、`SHA256SUMS.txt`
- 安装脚本位于 `packaging/installer.iss`，版本号统一取自 `src\RdpManager.App\RdpManager.App.csproj` 的 `<Version>`

## 使用说明

1. 首次启动会要求设置**登录密码**（至少 8 位，界面会显示密码强度条与建议），用于加密所有连接与密码；创建后会展示**恢复码**，必须勾选“我已妥善保存恢复码”并点击“我已保存，进入应用”才能进入。请牢记：**忘记登录密码且没有保存恢复码时，数据将无法恢复；本软件没有后门，开发者或客服也无法帮您找回或绕过。** 如果已保存恢复码，可在登录页点击「忘记密码？使用恢复码重置密码」重设密码。
2. 在左侧点击「新建」，填写主机地址、端口、用户名、密码（以及可选的域、分辨率、重定向选项）并选择标签颜色，点击「保存并连接」。
3. 之后每次单击左侧连接即可自动登录；已打开的会话显示在顶部标签栏中，切换标签不会重新连接。
4. 右键标签可重命名、重新连接、断开连接、关闭；双击标签可直接重命名；按住标签左右拖动可调整标签顺序（仅改变当前打开会话的显示顺序）。
5. 顶部标题栏右侧提供：锁定、设置（主题、自动锁定、修改登录密码、重新生成恢复码、导入 / 导出）、最小化 / 最大化 / 关闭。点击右上角 `×` 会最小化到系统托盘（会话保持连接）；左键单击托盘图标恢复窗口，右键托盘图标选择「退出」才会真正退出程序。

## 数据与安全设计

- 数据文件：`%LOCALAPPDATA%\RdpManager\vault.json`（可用环境变量 `RDPMANAGER_DATA_DIR` 覆盖数据目录）；界面偏好：`ui.json`（非机密，仅主题设置）
- **Format 2（新格式，含恢复码）**：生成随机 256 位数据密钥（DEK），用 **AES-256-GCM** 加密整个 Vault（连接、密码、设置）；登录密码与恢复码各自经 **PBKDF2-SHA256（600,000 次迭代，16 字节随机盐）** 派生 KEK，分别用 AES-256-GCM 封装 DEK 得到 `passwordKey` / `recoveryKey` 两个密钥槽；槽角色、盐与 KDF 参数均绑定进 AAD，密文或槽被篡改/互换都会被拒绝
- 恢复码为 20 位 Crockford Base32（100 位随机熵），格式 `XXXX-XXXX-XXXX-XXXX-XXXX`，输入不区分大小写并忽略连字符，自动归一化易混淆字符（O→0、I/L→1）；`vault.json` 只保存恢复码封装的密钥槽，不保存恢复码明文
- 使用恢复码重置密码时，用恢复码解出 DEK，再用新密码派生新 KEK 重新封装 DEK 并原子写回；数据无需重新加密，旧登录密码立即失效；原恢复码槽保持不变，直到在设置中「重新生成恢复码」
- **Format 1（旧格式）兼容**：旧 `vault.json` 仍可用原登录密码解锁/修改密码；使用「重新生成恢复码」时会无需明文密码地安全迁移至 Format 2（生成新随机 DEK，用原密码派生密钥封装密码槽），原登录密码继续有效
- 外层再叠加 **Windows DPAPI（CurrentUser）** 保护：即使 `vault.json` 被拷走到其他 Windows 账户 / 机器也无法读取
- 连续 5 次输错登录密码或恢复码后冷却 60 秒（冷却期内正确输入也会被拒绝）
- **忘记密码说明**：首次设置、登录页与恢复码重置页均明确提示“没有恢复码将无法恢复数据，本软件没有后门，开发者或客服也无法找回或绕过”，软件不提供万能码/机器码后门
- 密码只保存在内存中的已解锁会话与加密 Vault 内；写入磁盘的 Vault 文件中不出现任何明文主机、用户名、密码或恢复码
- 锁定 / 空闲自动锁定 / 关闭窗口时会断开并释放全部 RDP 会话，并清零内存密钥
- 导出的 `.rdp` 文件不包含密码
- 导出的加密备份 CSV 中密码列为可逆密文（认证信息绑定该行主机/端口/用户名/域）；独立备份密码不写入文件，忘记后密码密文无法恢复；不再提供明文密码导出，模板明文密码导入仍保留（导入后建议删除明文模板文件）

## 项目结构

```
RdpManager.sln
src/
  RdpManager.Core/            核心库（net8.0，无 UI 依赖，可单独测试）
    Models/                   ConnectionProfile / AppSettings / VaultData
    Security/                 Dpapi / VaultFormat / RecoveryCode / VaultService（Format 2 双密钥槽 + KDF + AES-GCM）/ AuthService（限速与恢复码重置）
    Rdp/RdpFileCodec.cs       .rdp 文件解析与导出
    Transfer/ConnectionTransfer.cs  CSV 导出 / 模板 / 批量导入解析与重复条目的跳过判定
    Services/ConnectionStore.cs  连接 CRUD + 加密落盘
    Storage/AppPaths.cs       数据目录 / Vault 路径
  RdpManager.App/             WPF 应用（net8.0-windows）
    App.xaml(.cs)             启动流程、单实例、主题、冒烟入口
    MainWindow.xaml(.cs)      标题栏 + 顶部标签栏 + 连接列表 + 会话区（WindowsFormsHost）+ 覆盖层
    Views/UnlockWindow.xaml(.cs)  首次设置密码 / 恢复码确认 / 解锁 / 使用恢复码重置密码
    Views/RecoveryCodeWindow.xaml(.cs)  设置页重新生成恢复码后的强制保存确认窗口
    Views/NoteWindow.xaml(.cs)  节点备注编辑窗口（非模态、失焦不关闭、保存 / 清空 / 取消 / Esc）
    Rdp/AxMsRdpClient.cs      AxHost 子类：CLSID 解析、配置、连接、COM 事件接收器
    Rdp/AxSmokeTest.cs        --smoke-ax：ActiveX 承载与切换冒烟
    Rdp/UiSmokeTest.cs        --smoke-ui：主窗口 + 会话开启/切换/关闭冒烟
    Themes/                   Dark.xaml / Light.xaml 主题画刷 + Styles.xaml 控件样式
    ViewModels/               SessionTabVm / ConnectionEntry / Palette
    Services/                 ThemeManager / UiPreferences / IdleTime
    Interop/Interop.MSTSCLib.dll  由系统 mstscax.dll 类型库生成的 COM 互操作程序集
tests/
  RdpManager.Tests/           xUnit：VaultServiceTests / VaultRecoveryTests / AuthServiceTests / PasswordPolicyTests / RdpFileCodecTests / ConnectionTransferTests / ConnectionStoreTests
tools/
  GenInterop.cs / gen-interop.ps1  重新生成 Interop.MSTSCLib.dll 的工具
package.ps1                  封装脚本：生成便携版单文件 exe 与 Inno Setup 安装包
packaging/installer.iss      Inno Setup 安装包脚本
```

## 自动化验证

```powershell
# 单元测试
dotnet test tests\RdpManager.Tests\RdpManager.Tests.csproj

# ActiveX 冒烟：创建 2 个常驻 RDP 控件、连接不可达地址、切 Z 序验证实例不重建
src\RdpManager.App\bin\Debug\net8.0-windows\RdpManager.exe --smoke-ax
# 日志：%TEMP%\rdpmanager-smoke.log

# 界面冒烟：隔离临时数据目录中启动主窗口、打开两个会话并切换、关闭清理，并验证节点备注（非模态 / 保存 / 清空 / 取消 / Esc）、首次运行恢复码确认门槛与登录页恢复码重置密码
src\RdpManager.App\bin\Debug\net8.0-windows\RdpManager.exe --smoke-ui
# 日志：%TEMP%\rdpmanager-ui-smoke.log（退出码 0 表示通过）
```

两个冒烟均通过环境变量 `RDPMANAGER_DATA_DIR` 隔离数据，不会读写真实的 `%LOCALAPPDATA%\RdpManager`。

## 实现要点与已知限制

- **ActiveX 承载**：本机等部分 Windows 11 未注册 `MsRdpClient*NotSafeForScripting` ProgID，且版本 13 的类工厂在部分机器上返回 `CLASS_E_CLASSNOTAVAILABLE`；`AxMsRdpClient.ResolveClsid()` 按“ProgID → 内置 CLSID 列表 → 注册表存在性 + 实例化探测”的顺序解析并缓存可用版本（本机为版本 11/12 对应的 `1df7c823-…`）
- **切换不重连**：每个会话的 `AxMsRdpClient` 常驻同一个 WinForms `Panel`（`Dock=Fill`、始终可见），切换标签仅调用 `BringToFront()`；显示 WPF 覆盖层（编辑 / 设置 / 重命名）时只隐藏 `WindowsFormsHost`，不会销毁控件句柄
- 会话分辨率默认为 1280×800 并按窗口缩放显示（`SmartSizing`）；可在连接编辑器的下拉预设中选择，或在已打开的会话顶部工具条选择分辨率后点「应用」：保存配置后销毁旧 ActiveX 实例并按新分辨率重建、自动重连（不依赖服务端动态分辨率支持，稳定且不会白屏；代价是该标签会短暂重连一次）
- 仅支持 x64；`F11` 沉浸模式为“隐藏全部外框并最大化主窗口”，不改变显示器分辨率
- 凭据仅通过保存的密码自动登录；若服务器要求交互式凭据（如智能卡 PIN、未保存的密码），会在会话窗口内出现系统登录提示
- 连接失败时错误码以 RDP 控件返回的 `OnDisconnected` / `OnFatalError` / `OnLogonError` 原始代码展示在状态栏与标签提示中

## 重新生成互操作程序集（可选）

若需针对其他 Windows 版本重新生成 `Interop.MSTSCLib.dll`（例如 `mstscax.dll` 新增版本）：

```powershell
.\tools\gen-interop.ps1
```

该方法调用 .NET Framework 自带的 `tlbimp`（或等效工具链）对 `C:\Windows\System32\mstscax.dll` 的类型库进行导入，输出到 `src\RdpManager.App\Interop\Interop.MSTSCLib.dll`。


## 许可

本项目采用 **RdpManager Personal Free License**：允许个人免费使用、复制、修改与分发本软件用于非商业目的；商业使用、转售或盈利性再分发需事先获得作者书面许可。软件按“现状”提供，不附带任何明示或暗示担保。完整条款见根目录 [`LICENSE`](LICENSE)。

## 作者与项目网站

- 作者：由【阿Sir】开发与维护
- 项目网站：https://www.ahsir-gba.com
