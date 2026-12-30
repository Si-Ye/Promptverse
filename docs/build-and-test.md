# 开发、测试与打包

[文档目录](README.md) · [独立配置](isolated-profile.md) · [Beta.2 的测量方法](validation-0.7.0-beta.2.md)

本次保存的开发分支为 `Si-Ye/Promptverse提示万物`。Beta.3 候选 b4 的代码提交是 `0a5f2cf`，后续说明文档单独提交。第二阶段未通过，项目暂停。源码里的版本号仍是 Beta.2，不能据此发布。

重装系统后先核对[迁移与恢复](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/migration.md)。离线迁移包有单独的本机包源，仓库内的 NuGet 配置用于联网还原。参阅[开发状态](https://github.com/Si-Ye/Promptverse/blob/Si-Ye/Promptverse%E6%8F%90%E7%A4%BA%E4%B8%87%E7%89%A9/docs/development-status.md)了解已知风险和验证口径。源码目录中的 `docs/handbook.html` 可离线阅读。

## 从哪里开始

| 目录 | 主要职责 |
| --- | --- |
| `src/Cotabby.App` | WPF 界面、托盘、语言资源、用户设置、启动与关闭、灰字窗口 |
| `src/Cotabby.Core` | 输入事件、建议会话、触发条件、文本过滤、长度、排版、按键采纳和历史策略 |
| `src/Cotabby.Inference` | 本地模型下载与运行、前缀复用、兼容端点 |
| `src/Cotabby.Win32` | UI Automation、微软输入法状态、光标与键盘、输入写回 |
| `tests/Cotabby.Core.Tests` | 模拟控件、输入与时序、文本和显示策略 |
| `tests/Cotabby.Inference.Tests` | Windows 组件、设置及 WPF、真实模型和独立配置检查 |
| `tools` | 应用、协调器、推理快速检查及 `packaging` 发布脚本 |
| `docs`、`licenses` | 用户文档与配图、验证说明、第三方授权 |

输入框提供内容、位置和状态。协调器先判断是否适合提供建议，再组织本机或远程请求。结果经过过滤和长度限制后交给显示窗口。用户按下采纳键时，协调器回查原目标、可见字符和实际正文。排查错误时先定位在哪一步发生分歧。

![上下文、模型和写入流程](images/data-flow.svg)

## 构建

在 Windows 上安装对应架构的 .NET 10 SDK 和 PowerShell 7。仓库的 `global.json` 使用 10.0.404 和 latestFeature 策略。优先用 10.0.404 复现。已有工作目录时，在 VS Code 选择「文件 → 打开文件夹」，选中直接包含 `Cotabby.sln` 的那一层，跳过克隆。不要在当前仓库里再克隆一份。

只在新电脑或空的父目录中执行以下两行。省略分支参数会得到默认分支，可能与本文不同。

```powershell
git clone --branch 'Si-Ye/Promptverse提示万物' https://github.com/Si-Ye/Promptverse.git Promptverse
Set-Location -LiteralPath .\Promptverse
```

已有项目从这里开始。先确认解决方案存在、当前分支正确。工作区中若有不认识的改动，先保留并查明归属。首次还原需要 NuGet 网络或齐全的本地缓存。

```powershell
Test-Path -LiteralPath .\Cotabby.sln
git status --short --branch
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
dotnet --version
dotnet restore Cotabby.sln --configfile tools/packaging/NuGet.config
dotnet build Cotabby.sln -c Release --no-restore
dotnet test tests/Cotabby.Core.Tests/Cotabby.Core.Tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~SuggestionLengthPolicyTests'
```

逐行执行，任何一步失败先停下看第一条错误。最后一条只跑长度规则，不用下载 GGUF。改过 C# 后要再构建，或在单测命令里去掉 `--no-build`。测试输出必须包含实际执行的用例，匹配零项不能算通过。

只阅读和做练习无需启动软件。需要用专门的测试桌面时，先退出原实例，按[隔离运行](isolated-profile.md)准备空目录。用 `dotnet run --project src/Cotabby.App -c Release --no-build -- --data-dir "$env:TEMP\Promptverse-Profiles\dev" --settings` 可开启独立配置。请勿在此目录保存个人输入或端点凭据。

## 测试

先单独运行 Core。全解决方案还覆盖 Windows 界面测试，部分测试会创建窗口。不要在演示或正在输入时启动真实桌面工具。`Cotabby.Tools.AppSmoke` 会打开记事本并模拟输入。`InferenceSmoke` 可下载模型，`CoordinatorSmoke` 使用模拟输入和实际本机模型。

```powershell
$env:COTABBY_CLIPBOARD_TEST = '0'
$env:COTABBY_DEBUG_LOG = '0'
$env:COTABBY_MODELS_DIR = Join-Path $env:TEMP ('promptverse-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $env:COTABBY_MODELS_DIR -Force | Out-Null
dotnet test tests/Cotabby.Core.Tests/Cotabby.Core.Tests.csproj -c Release --no-build --no-restore
# 准备好 Windows 界面测试环境后，另行执行全套
dotnet test Cotabby.sln -c Release --no-build --logger trx
```

- 有本地 Nano 模型时，将 `COTABBY_TEST_MODEL_PATH` 指向实际存在的 GGUF，再运行测试。当前有 4 个 `LlamaRuntimeCoreModelTests` 用例。缺少依赖时要检查跳过原因。
- `COTABBY_TEST_NATIVE_ROOT` 可指向已解压包中的 `runtimes\win-x64\native` 或 `runtimes\win-arm64\native`。它只影响测试所加载的库。结合 `COTABBY_EXPECTED_ARCHITECTURE` 可以检查目标架构。
- 默认跳过真实剪贴板测试。仅在可丢弃的桌面上、明确允许覆盖剪贴板时设置 `COTABBY_CLIPBOARD_TEST=1`。请勿在日常账户上开启正文日志用于自动化。
- 排查输入错误先用虚构数据。验证切焦和标题变化时，同时检查原文、Tab 去向和另一窗口是否收到写入。验证流式交接时，要区分第一帧、增长帧、最终结果与按键发生的时间。

## 本地打包

以下是后续发布流程的说明。当前代码保留 Beta.2 的版本号，仅供开发交接，不能拿它覆盖同名预发布包。打包脚本按清单复制用户指南，源码专用的接手网页和阶段说明无需随安装包分发。

先确认需要的 Visual Studio VC 可再发行组件、NSIS 3 和对应的 .NET 运行时可用。脚本要求干净工作树，输出必须是新目录。选择与目标对应的 RID。在同一工作树构建两个架构时请顺序执行。

```powershell
$sha = (git rev-parse HEAD).Trim()
$version = & ./tools/packaging/Get-PackageVersion.ps1
$out = Join-Path $env:TEMP "Promptverse-$version-$sha"
./tools/packaging/Test-PackageDocs.ps1 -Root (Get-Location).Path -Version $version
./tools/packaging/Build-Packages.ps1 -Runtime win-x64 -OutputDirectory $out -Commit $sha
./tools/packaging/Build-Packages.ps1 -Runtime win-arm64 -OutputDirectory $out -Commit $sha
```

脚本从 `src/Cotabby.App/Cotabby.App.csproj` 读取版本，为每个架构生成安装程序、便携 ZIP、清单与校验值。包内有当前指南、图片、授权、运行时和 `build-info.json`，不含模型或用户设置。运行时使用对应架构的 VC 文件。NSIS 引导程序自身的架构不能用来判定包内程序是否原生运行。

## 发布与回归顺序

1. 更新项目版本、根目录下载链接和对应版本的发布说明、验证页。执行文档检查。工作树里只提交源码、测试、许可、文档及必要工具。
2. [Windows 构建流程](https://github.com/Si-Ye/Promptverse/actions/workflows/windows-candidate.yml)响应 `release/*` 分支的推送，也支持手动触发。推送的分支名要与项目版本一致，例如 `release/0.7.0-beta.2`。流程本身不推送标签或创建公开 Release。
3. x64 使用 `windows-2025`，ARM64 使用 `windows-11-arm`。检查操作系统、运行 PowerShell 的进程和实际程序架构。从固定来源取得 Nano 测试模型并验证长度与 SHA-256。构建 Release，分开运行 Core、Inference 和随包 CPU 模型测试。
4. 在一次性 runner 检查 ZIP 和安装版的首次启动、设置持久化、已有模型加载、无托盘回退、正常退出和卸钩。逐文件核对安装目录，再卸载并验证用户自建文件仍在。`Verify-Packages.ps1` 限定在一次性 GitHub runner 上运行。
5. 两个原生任务都通过后，交叉核对同一次运行的提交、清单、四个包和 `SHA256SUMS.txt`。让发行标签指向同一提交。发布后从公开下载页重新下载比对。真实 IME、滚动、跨应用等桌面验证与打包验证分别记录。

## 控制磁盘占用

`bin`、`obj`、`artifacts` 和测试结果不纳入 Git。可通过 `dotnet clean Cotabby.sln -c Release` 清除对应构建输出。使用外部输出目录时，按提交和架构分开，并保留要复核的清单和日志。不要清理正在运行的程序目录、用户模型、配置、原始证据或尚未提交的工作树。
