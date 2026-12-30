# 换硬盘、重装 Windows 后怎样继续开发

2026-12-30 · [开发状态](development-status.md) · [构建与测试](build-and-test.md) · [本地数据](privacy.md) · [离线开发手册](handbook.html)

**当前开发暂停在 Beta.3 第二阶段 b4。** 代码快照为 [0a5f2cf](https://github.com/Si-Ye/Promptverse/commit/0a5f2cfe13d8f87be6a6bba7a3c0bb2a4fd9e6cf)，分支为 `Si-Ye/Promptverse提示万物`。文档在随后的提交中更新。最容易走错的是直接克隆默认分支，或只复制关联工作树的目录。恢复后先确认版本，保留未通过的验收结论。

## 1　清空旧盘之前

1. 把迁移包和各自需要的私人文件复制到不会被格式化的另一块物理盘。确认新位置的校验值一致，并实际恢复到一个全新目录。若只有一个物理盘上的两个分区，请另做一份独立备份。
2. 记录开发分支、完整提交号以及 `git worktree list --porcelain`。在各工作树检查 `git status --short --branch --untracked-files=all`。未提交文件、未跟踪文件、忽略文件和仓库外实验资料都不会随普通推送自动备份。
3. 在关联工作树运行 `git rev-parse --path-format=absolute --git-common-dir`。如果根目录的 `.git` 是文件，它可能指向另一块盘。仅复制这个目录会失去 Git 历史。推荐用下方的独立克隆，原工作树留作只读对照。
4. 如果还要迁移日常使用的数据，在原账户中先确认[设置、模型、凭据和可选历史](privacy.md)的可用备份。加密数据可能依赖旧 Windows 账户。不要把私人数据、机器配置、端点令牌、原始日志或本地 QA 目录放进公开仓库。

## 2　恢复一份独立工程

使用 Windows、Git for Windows 和 PowerShell 7，在新盘的空父目录中执行。以下目标目录必须尚不存在。若已从本地迁移包恢复，跳到第 3 节。不要在旧工作树内再次克隆。

```powershell
$branch = 'Si-Ye/Promptverse提示万物'
git clone --branch $branch https://github.com/Si-Ye/Promptverse.git Promptverse
if ($LASTEXITCODE) { throw '克隆失败，请保留现场' }
Set-Location -LiteralPath .\Promptverse
```

离线时，如已有维护者保存的完整 Git bundle，可在空父目录用下列命令替代联网克隆。这里假设已将 `Promptverse.bundle` 放在当前目录。

```powershell
$branch = 'Si-Ye/Promptverse提示万物'
git clone --origin archive --branch $branch .\Promptverse.bundle Promptverse
if ($LASTEXITCODE) { throw '本地恢复失败' }
Set-Location -LiteralPath .\Promptverse
git remote add origin https://github.com/Si-Ye/Promptverse.git
```

离线克隆先跟踪本地归档。重新联网后用 `git fetch origin`，再用 `git log --oneline --left-right HEAD...origin/Si-Ye/Promptverse提示万物` 检查双方差异。确认没有意外分叉后，用 `git branch --set-upstream-to=origin/Si-Ye/Promptverse提示万物` 设置跟踪分支。无需强推、重置或覆盖现有目录。

## 3　确认找回了正确的版本

```powershell
git status --short --branch --untracked-files=all
git rev-parse HEAD
git rev-parse --path-format=absolute --git-common-dir
git fsck --full --no-dangling
git merge-base --is-ancestor 0a5f2cfe13d8f87be6a6bba7a3c0bb2a4fd9e6cf HEAD
if ($LASTEXITCODE) { throw '当前历史缺少 b4 开发快照' }
git diff --exit-code 0a5f2cf HEAD -- src tests
if ($LASTEXITCODE) { throw '源码或测试与迁移时不同，请先核对后续提交' }
Test-Path -LiteralPath .\Cotabby.sln
```

对本次暂停快照，预期开发分支名一致，工作区干净，完整提交号与迁移清单一致，公共 Git 目录位于新盘，最后一项为 True。未来若分支新增提交，祖先检查只能证明历史关系。需要精确恢复旧版本时，请从归档另建目录，不要丢弃新工作。

## 4　恢复构建与测试

开发环境使用 .NET SDK **10.0.404**。先检查 `dotnet --list-sdks` 和 `dotnet --version`，再按[构建与测试](build-and-test.md)还原依赖。在线使用仓库里的包源。离线使用本地迁移包说明中提供的包源路径，不能把旧电脑的 `obj` 或 NuGet 全局配置直接当作新机依赖。

```powershell
dotnet build Cotabby.sln -c Release --no-restore
if ($LASTEXITCODE) { throw '构建失败' }
dotnet test tests/Cotabby.Core.Tests/Cotabby.Core.Tests.csproj -c Release --no-build --no-restore
if ($LASTEXITCODE) { throw 'Core 测试失败' }
```

核对实际执行数量和失败项。构建通过只说明开发环境可用。Core 测试不包含全部桌面、模型和真实输入场景。恢复验证不需要打开应用、安装测试包、操作键盘或覆盖剪贴板。

## 5　开发接续

在编辑器里打开直接含 `Cotabby.sln` 的新目录。使用 Orca 时重新绑定这个仓库，逐项核对分支、路径和本地项目指令。旧机器上的绝对路径、任务号、检查点和早期启动脚本仅供追溯，不能用来自动复工。若还要恢复另一个工作树的未提交内容，另建隔离目录，按其原始基线和文件清单验收。

阅读[开发状态与验证边界](development-status.md)。下一项待评估工作是确认已成功写入后，能否在重新定位剩余灰字前释放普通输入。敏感字段保护和按键归属仍需独立验证。当前没有 Beta.3 发版或进入下一阶段的结论。
