# Promptverse 提示万物 · Windows Beta

在支持的输入框中提供光标后的灰字补全，按 Tab 分段采纳。默认使用本机 GGUF 模型，也可自行配置 OpenAI 兼容接口。本项目基于 [Cotabby Windows](https://github.com/Msde-7/cotabby-windows) 与 [Cotabby macOS](https://github.com/FuJacob/cotabby)，保留补全、表情、宏、拼写纠正及托盘设置功能。程序文件名本版仍为 `Cotabby.exe`。

## 下载与架构

版本为 **0.7.0-beta.1**。四件下载、完整 Git SHA、`SHA256SUMS.txt` 与实测结果统一列在 [本版发布页](https://github.com/Si-Ye/Promptverse/releases/tag/v0.7.0-beta.1)。开发候选可在 [Actions](https://github.com/Si-Ye/Promptverse/actions/workflows/windows-candidate.yml) 按完整 SHA 查询。

| 文件 | 适用电脑 | 用法 |
| --- | --- | --- |
| `Promptverse-0.7.0-beta.1-win-x64-setup.exe` | Intel / AMD 的 64 位 Windows | 运行安装器 |
| `Promptverse-0.7.0-beta.1-win-x64-portable.zip` | Intel / AMD 的 64 位 Windows | 完整解压后运行 `Cotabby.exe` |
| `Promptverse-0.7.0-beta.1-win-arm64-setup.exe` | ARM64 Windows，例如部分 Snapdragon 电脑 | 安装 ARM64 原生程序 |
| `Promptverse-0.7.0-beta.1-win-arm64-portable.zip` | ARM64 Windows | 完整解压后运行原生 `Cotabby.exe` |

Windows「设置 → 系统 → 系统信息」可查看系统类型。NSIS 安装器使用兼容引导程序，包内应用和 CPU 库分别为原生 x64/ARM64；Vulkan 仅随 x64。两种包均带 .NET Desktop Runtime 和应用目录内的 VC 运行库，不需另装 .NET。不要只复制单个 EXE 或混用两个架构的 DLL。

推荐 Windows 11。项目目标 API 起点为 Windows 10 2004，仍须满足 [.NET 10 系统要求](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md)。CI 使用 Windows Server 2025 x64 和 Windows 11 ARM64，不代表所有 Windows 10 版本或应用都已实测。

## 安装、便携与首次启动

1. 安装包默认写入 `%LOCALAPPDATA%\Programs\Promptverse\x64` 或 `arm64`，创建当前用户开始菜单入口，无需管理员权限，也不会自动设置开机启动。
2. 便携包完整解压后运行 `Cotabby.exe`。程序目录可移动，**默认配置和模型仍按下文路径保存**；需要独立数据时使用 [专用配置参数](docs/isolated-profile.md)。
3. 首次向导可选择并下载模型，也可在「设置 → 引擎」管理。包内不含模型；下载一次后可离线推理。
4. 程序常驻托盘，左击打开设置，右击可暂停或退出。退出后再替换文件。安装版可从 Windows「已安装的应用」或 `Uninstall.exe` 卸载，保留用户数据与用户创建的文件。

系统暂时没有可用托盘时，程序打开设置窗口作为控制入口；关闭该回退窗口会正常保存并退出，不会留下无控制入口的后台实例。托盘恢复后可重启程序重新注册。

本 Beta 未做代码签名。Windows 若提示未知发布者，请先核对来源和 SHA256：

```powershell
Get-FileHash .\Promptverse-0.7.0-beta.1-win-x64-portable.zip -Algorithm SHA256
```

## 模型与设置

| 模型 | 下载大小约 | 用途 |
| --- | --- | --- |
| Cotabby Nano | 0.63 GB | 较小，适合 CPU 和低内存电脑 |
| Cotabby Mini | 1.27 GB | 默认选择 |
| Cotabby Base | 3.85 GB | 较大的本地模型 |
| Cotabby Pro | 5.34 GB | 更高内存需求 |

下载大小不等于运行内存，速度取决于处理器和上下文。x64 的 Vulkan 可在可用时使用显卡；现有引擎在失败时尝试 CPU。自己的 GGUF 基座模型放入模型目录后会进入列表，模型自己的许可继续适用。可按供电状态切换模型。

「外观」可调整界面语言、字体、字号、透明度与灰字/自动/卡片模式。「写作」和托盘菜单可切换建议长度。

在 **Beta.2 开发版**中，中文按完整汉字计，英文按词计，中英混写时相加。四档上限依次为 4、7、12、20 字/词。多行建议的各行共用同一个上限，行内最多显示六行。组合字符、变体选择符和 emoji 保持完整。

默认使用本地引擎。可选 OpenAI 兼容接口需自行配置地址、模型和凭据；公网服务可能收费。启用前确认愿意向该地址发送的上下文范围。

## 使用与快捷键

| 默认按键 | 行为 |
| --- | --- |
| `Tab` | 采纳当前可见建议的下一词或下一短语 |
| 反引号 `` ` `` | 采纳当前真正显示的全部前缀 |
| `Esc`、`Enter` 或继续输入其他内容 | 取消建议，Enter 仍交给原应用 |
| 全局开关 | 默认未绑定，可在「快捷键」中设置 |

支持更改按键、按应用覆盖和双击接受全部。表情输入使用 `:wave` 等别名，`/` 可触发现有的计算、换算等宏。

Beta.2 默认按词采纳，并开启「连同标点一起采纳」。如果建议是「，我打算去公园」，第一次按 `Tab` 会插入「，我」。关闭该选项后，第一次按 `Tab` 只插入逗号。

窄框、行末或多行空间不足时，只绘制能放下的完整前缀；采纳不会越过它，余下部分重新排版。自动模式在可可靠定位时使用卡片；过宽或过高、工作区无法容纳的卡片被抑制。滚动时可定位的建议跟随当前光标；字段离开可视区域或失去可信锚点后撤下建议，把 Tab 交回宿主。没有建议或无法绘制时，Tab 保留原应用行为。

## 隐私与数据路径

本地推理在本机运行，没有本项目的遥测或崩溃上报。`Cotabby` 是沿用的兼容目录名：

| 数据 | 默认位置 |
| --- | --- |
| 设置、表情使用、请求统计、加密凭据及可选输入历史 | `%APPDATA%\Cotabby` |
| 设置文件 | `%APPDATA%\Cotabby\settings.json` |
| 模型 | `%LOCALAPPDATA%\Cotabby\models` |
| 日志 | `%LOCALAPPDATA%\Cotabby\logs\cotabby.log` |

输入历史默认关闭，开启后使用加密存档与当前 Windows 用户的 DPAPI 密钥。常规日志记录时序和数量；正文日志需显式设置 `COTABBY_DEBUG_LOG=1`。共享日志前请先检查内容。独立配置强制关闭正文日志，并把设置、历史、凭据、日志、模型放入专用目录，不改登录启动项。

屏幕上下文和应用上下文默认开启，剪贴板上下文默认关闭，可分别调整。屏幕上下文使用本机 Windows OCR；远端引擎会向所配置地址发送已启用的上下文摘录。密码与凭据字段被排除，但未知应用或错误 UI Automation 提供者仍可能影响识别。

## 兼容与排查

- **没有灰字：** 检查托盘暂停、模型状态和应用排除项。光标不可靠、密码/只读控件、终端、选区或空间不足都可能抑制建议。普通权限程序通常无法读写以管理员运行的应用。
- **中文输入法与偏移：** 组合输入期间暂缓建议，上屏后依赖宿主提供的光标。浏览器单/多行、富文本和 Electron 可能不同。请在空白合成文本中记录宿主、缩放和显示模式，不提交真实输入。
- **长短与采纳：** 检查「写作」的长度和多行设置。全部接受只取当前显示的前缀，屏幕外尾部不会一起写入。
- **DLL 或模型加载失败：** 重新完整解压正确架构包，检查安全软件隔离项；VC 运行库也应保留。日志可区分模型缺失、加载失败和超时。
- **下载失败：** 在引擎设置重试，或把对应公开 GGUF 放入模型目录。下载需要联网，本地推理可离线。
- **提示已运行：** 查看托盘。默认配置仅一个实例；独立目录各有互斥名，但不要让两个启用实例同时处理同一输入框。

CI 的启动、安装、卸载和 CPU 模型测试与真人 IME 实测分开，不代表各宿主、缩放、滚动和焦点切换都已现场通过。

## 从源码构建

需要匹配架构的 .NET 10 SDK；打包另需 NSIS 3 和 Visual Studio 对应架构的 VC 可再发行组件。

```powershell
git clone https://github.com/Si-Ye/Promptverse.git
cd Promptverse
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
dotnet restore Cotabby.sln --configfile tools/packaging/NuGet.config
dotnet build Cotabby.sln -c Release --no-restore
dotnet test Cotabby.sln -c Release --no-restore
```

设置 `COTABBY_TEST_MODEL_PATH` 为已有 GGUF 路径可启用模型测试。真实剪贴板测试默认跳过，只有显式设置 `COTABBY_CLIPBOARD_TEST=1` 才会读写系统剪贴板，常规验证无需开启。

[构建与验证](docs/build-and-test.md) 给出原生 x64/ARM64 打包和复验命令。`ProductVersion` 和随包 `build-info.json` 含完整 Git SHA，各资产另有 SHA256；不能只凭文件名或 tag 判断产物相同。

## 授权与致谢

项目使用 [AGPL-3.0](LICENSE)。第三方保留各自许可证，见 [第三方通知](THIRD_PARTY_LICENSES.md) 和 [随包来源](licenses/SOURCES.md)。模型不随包分发。

感谢 FuJacob、jam-cai、akramj13 及 Cotabby 上游贡献者、Windows 移植项目，llama.cpp、LLamaSharp、H.NotifyIcon、SymSpell、gemoji、Windows spell checker 与 .NET/WPF 社区。补全设计、处理流程和大量测试继承自上游，源码历史保存在本仓库。欢迎提交不含个人内容的最小复现 Issue。
