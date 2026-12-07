# 构建、原生验证与候选包

正常入口为 `Cotabby.sln`。验证使用空白或合成数据，正式配置、输入历史、模型和日志都不加入 Git。

```powershell
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_HOME = Join-Path $env:TEMP 'promptverse-cli'
$env:COTABBY_MODELS_DIR = Join-Path $env:TEMP 'promptverse-test-models'
dotnet restore Cotabby.sln --configfile tools/packaging/NuGet.config
dotnet build Cotabby.sln -c Release --no-restore
$env:COTABBY_TEST_MODEL_PATH = 'C:\PublicModels\Qwen3.5-0.8B-Base.i1-Q6_K.gguf'
dotnet test Cotabby.sln -c Release --no-restore --logger trx
```

模型路径必须存在。3 项模型测试明确选择 CPU 后端。`COTABBY_TEST_NATIVE_ROOT` 可指向包的 `runtimes/<RID>/native`，让相同测试加载随包原生 DLL；此变量只属于测试，不影响正式应用。真实剪贴板条件测试不在常规验证中启用。

源码启动使用 [独立配置](isolated-profile.md)，不要复制正式设置。配置与历史测试显式传临时目录；仅覆盖 APPDATA/LOCALAPPDATA 环境变量，不能保证 Windows Known Folder 已隔离。

## 打包

工作树必须干净，`-Commit` 必须是检出的完整 SHA。以下命令不安装或启动应用：

```powershell
$sha = (git rev-parse HEAD).Trim()
./tools/packaging/Build-Packages.ps1 -Runtime win-x64 -OutputDirectory "C:\Promptverse-QA\packages-$sha" -Commit $sha
./tools/packaging/Build-Packages.ps1 -Runtime win-arm64 -OutputDirectory "C:\Promptverse-QA\packages-$sha" -Commit $sha
```

两个 RID 顺序构建，避免共享 obj 的还原结果互相覆盖。需要 NSIS 3 和 Visual Studio 的 `VC/Redist/MSVC/<版本>/<架构>/Microsoft.VC*.CRT`；只装了 x64 组件的机器不能完成 ARM64 便携运行库打包。缺失组件会失败，不从系统目录猜取 DLL。

四件资产位于输出目录，各架构子目录保留发布载荷和卸载清单。两份 manifest 和 SHA256SUMS 绑定完整提交、主程序和程序集哈希，发布时合并两份校验清单。NSIS 引导程序可通过系统兼容层运行，应用与 CPU 库必须是所选 RID 的原生架构。

## 原生 CI

[Windows candidate workflow](https://github.com/Si-Ye/Promptverse/actions/workflows/windows-candidate.yml) 由 `release/0.7.0-beta.1` 的 push 或手动调度触发，不创建 Release 或 tag。

- `windows-2025` 运行 x64，`windows-11-arm` 运行 ARM64；检查 OS、PowerShell 和启动应用的实际架构，不能将模拟运行计作原生通过。
- 还原公开 NuGet、Release 构建并运行全部启用测试；从固定提交下载公开 Nano 模型并核对长度、SHA256。
- 制作自包含安装包和完整便携 ZIP，再用包中的 CPU DLL 执行模型回归。
- 在一次性 runner 上分别正常首启解压版和安装版，观察欢迎及默认值，正常退出后修改合成配置，再重开并检查加载和写回；另验证缓存模型、安装、卸载及用户哨兵文件保留。
- 显式 profile 的 `--quit` 走 Application.Shutdown；无 Explorer 的独立 Win32 desktop 不切换到前台，验证设置回退关窗、设置保存和整个进程（含键盘线程）退出。异常强停只做一次性子进程清理，不算正常退出通过。
- artifact 保存二进制、manifest、哈希、TRX 和合成配置启动日志；主程序 ProductVersion 含完整源码 SHA。

`Verify-Packages.ps1` 只允许在一次性 GitHub runner 中执行，不用于本机正式实例。CI 不代表真人 IME、个人应用或屏幕设置的现场验收。失败记录保留，修复后用新提交生成新 run。
