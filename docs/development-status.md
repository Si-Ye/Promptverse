# 开发交接与验证边界

2026-12-30 · [项目说明](../README.md) · [换机与恢复](migration.md) · [构建与测试](build-and-test.md) · [离线手册](handbook.html)

**项目暂停在 Beta.3 第二阶段。** 最近的独立验收未通过。开发版会漏判一些敏感字段，且仍有换框后的按键归属风险。请只用合成输入。恢复工程后先做只读核对，开发、真实桌面实验和发布都未自动恢复。

## 从哪个版本继续

| 对象 | 已核实的状态 |
| --- | --- |
| 公开预发布版 | [v0.7.0-beta.2](https://github.com/Si-Ye/Promptverse/releases/tag/v0.7.0-beta.2)，提交 `f79baa095105cd45bfc6cce8d1e14601a0dd5896`。保留现有用户指南与下载 |
| 当前开发分支 | `Si-Ye/Promptverse提示万物`。开发目标为 Beta.3，工程版本仍为 Beta.2 |
| 当前源码 | [0a5f2cf](https://github.com/Si-Ye/Promptverse/commit/0a5f2cfe13d8f87be6a6bba7a3c0bb2a4fd9e6cf)，含相对 `b5379d3` 的 46 处文件修改和 7 个新增文件。保存已有改动，之后的隔离实验没有写入产品 |
| 历史记录 | `e549d12` 是更早的 Q 候选，`b5379d3` 是当时的文档交接点。原 Q 结论不能替代 b4 验收 |
| 七阶段顺序 | ① 视觉定位在指定环境通过。② 全局输入框兼容未通过。③ 补全质量、④ 双引擎、⑤ 稳定性、⑥ 性能资源、⑦ 总验与发布准备均未启动 |

```powershell
git status --short --branch
git log -3 --oneline --decorate
git diff --stat b5379d3 0a5f2cf -- src tests
git diff --exit-code 0a5f2cf HEAD -- src tests
```

迁移时最后一条应退出 0。它只比较产品与测试目录。请另外检查分支、完整提交号与工作区状态。

## 从现象定位代码

| 现象或变更 | 先读实现 | 再读测试 |
| --- | --- | --- |
| 灰字偏高、字号不合适 | [微调范围](../src/Cotabby.App/Settings/GhostAlignment.cs)、[设置控件](../src/Cotabby.App/UI/Settings/Panes/AlignmentCard.cs)、[实际窗口](../src/Cotabby.App/Overlay/GhostOverlayWindow.xaml.cs) | [主机缩放](../tests/Cotabby.Core.Tests/Overlay/Font/HostZoomLadderTests.cs)、[设置迁移](../tests/Cotabby.Inference.Tests/SettingsStoreTests.cs) |
| 不显示、读到错误控件 | [焦点捕获](../src/Cotabby.Win32/Focus/UiaFocusTracker.cs)、[能力判断](../src/Cotabby.Core/Focus/EditorCapabilities.cs)、[分类计数](../src/Cotabby.Core/Focus/InputDiagnostics.cs) | [可编辑性](../tests/Cotabby.Inference.Tests/UiaEditableFieldTests.cs)、[诊断链路](../tests/Cotabby.Core.Tests/Suggestions/InputDiagnosticTests.cs) |
| 切换窗口、焦点离开又返回 | [按键与焦点](../src/Cotabby.Core/Suggestions/SuggestionCoordinator.Input.cs)、[采纳时重读](../src/Cotabby.Core/Suggestions/SuggestionCoordinator.Acceptance.cs)、[前台目标](../src/Cotabby.Win32/Insertion/ForegroundTarget.cs) | [窗口绑定](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorWindowBindingTests.cs)、[切换边界](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorHandoffTests.cs) |
| 长文本、剪贴板和多行 | [写入器](../src/Cotabby.Win32/Insertion/SendInputTextInserter.cs)、[设置](../src/Cotabby.App/UI/Settings/Panes/AdvancedPane.cs) | [剪贴板写入策略](../tests/Cotabby.Inference.Tests/ClipboardInsertionPolicyTests.cs) |
| 机密输入漏判或误拦 | [字段用途](../src/Cotabby.Core/Focus/FieldPurpose.cs)、[读前保护和目标判断](../src/Cotabby.Core/Focus/FieldSafetyPolicy.cs)、[可用性](../src/Cotabby.Core/Suggestions/SuggestionAvailability.cs) | [用途测试](../tests/Cotabby.Core.Tests/Focus/SensitivePurposeTests.cs)、[安全路径](../tests/Cotabby.Core.Tests/Suggestions/FieldSafetyFlowTests.cs) |
| 退键、排队和写后确认 | [按键队列](../src/Cotabby.Core/Input/KeyHold.cs)、[采纳输入](../src/Cotabby.Core/Suggestions/SuggestionCoordinator.Input.cs)、[写入与重定位](../src/Cotabby.Core/Suggestions/SuggestionCoordinator.Acceptance.cs) | [队列](../tests/Cotabby.Core.Tests/Input/KeyHoldTests.cs)、[文档切换](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorDocumentTests.cs)、[顺序](../tests/Cotabby.Core.Tests/Suggestions/SuggestionCoordinatorOrderingTests.cs) |

## 为什么仍不能发布

- **独立复验失败。** b4 在 60 个敏感用途上漏拦 2 个，在 60 个普通用途上误拦 16 个。另有 4 个新公开的写作语境反例相对 b3 退步。不同样本集单列。原 240 项历史复验仍未验证。合成测试没有连接真实端点，不能据此声称发生过实际数据泄露。
- **实际按键去向。** b4 的增强诊断副本在自建双框、合成输入中测到 8 次接管后切换，2 次回放 Tab 的按下与抬起都到了另一框。另 6 次到了重新获得焦点的原框。这些样本没有真正发送补全文字。真实应用中的导航、缩进后果和发生率未验证。
- **已确认的交互原则。** 接管之后一旦确认换框、换文档或离开再返回，旧采纳键不得回放到新的目标或访问。按下前已经切换、文档标识暂缺、同文档改名须区分。旧测试仍保留原行为，不能直接删改断言来换取通过。
- **发布边界。** 第一阶段的观察来自 x64 单屏 125% 环境，44/44 个基线观测在 ±1 物理像素内。多屏与跨 DPI 不能直接推断。没有 Beta.3 发行包，b4 也未完成全量实机验证。

## 仓库外的隔离研究

以下证据只用于说明方向。实验脚本、原始样本和机器专属记录均留在本地。不同批次有各自的版本和分母。

| 问题 | 已观察到的限制 |
| --- | --- |
| 输入法与焦点 | 中文上屏后的访问编号可能变化。系统焦点事件可能提前提示切换，缺少事件不能证明访问连续。额外 UIA 来源观察器启停仍有未决故障 |
| 后续普通字符 | 在专门构造的 280 组中，560 个普通字符在 A 入队。480 个进入新文档，80 个进入重新访问的 A。直接拦截会造成未交付 |
| 继续打字时取消补全 | 19,440 条内存测试和 40,000 次决策竞争表明，互斥决定可以防止重复启动。提前取消也使 120 次本可成功的同框采纳全部落空。未获回执不保证未写入 |
| 写后等待 | 此前 14 次实机成功采纳中，从确认完成标记到准备释放按键的中位间隔约 81.3 毫秒。均有剩余灰字重定位，未在这批旧试次中输入后续字符，尚无实机提速结论 |

## 恢复开发后的建议

1. 按[迁移说明](migration.md)核验工作区、开发分支、提交和工具链。先保留失败与未测项。历史时段、脚本和任务回执不代表新的操作许可。
2. 待维护者同意后，先在隔离副本比较“确认写入后立即释放普通字符再更新剩余灰字”与当前顺序。关注连续采纳、文档切换、失焦返回、旧灰字复现及过期回调。已提交、部分成功和回执丢失不能走提前释放路径。
3. 即使等待缩短，敏感字段读前保护、误拦和真实交付仍要分别验证。第二阶段独立验收通过前保持后续阶段暂停。任何真实键盘、焦点或剪贴板操作需另约。
