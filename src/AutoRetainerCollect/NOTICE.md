# 来源与许可证

AutoRetainerCollect 是独立插件，不是 Daily Routines 官方组件。它参考公开的探险收放流程，重新实现独立状态机、原生游戏访问、中文面板、配置与检查；不加载或修改 Daily Routines，也不解除其任何限制。

- **DailyRoutines.ModulesPublic**，Daily Routines / AtmoOmen 及贡献者，AGPL-3.0。
  - 固定版本：[ccf1c641636c6216cea91f26e16980d405db8cab](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/tree/ccf1c641636c6216cea91f26e16980d405db8cab)。
  - [AutoRetainerWork.CollectWorker.cs](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/blob/ccf1c641636c6216cea91f26e16980d405db8cab/Interface/AutoRetainerWork/AutoRetainerWork.CollectWorker.cs)：完成时间判定、依次读取报告 / 再次派遣 / 确认流程、完成文本和列表定时重查。
  - [AutoRetainerWork.cs](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/blob/ccf1c641636c6216cea91f26e16980d405db8cab/Interface/AutoRetainerWork/AutoRetainerWork.cs)：进入雇员的列表回调和返回菜单回调。
  - 本项目及上述流程的派生实现以 AGPL-3.0 发布；完整许可证保存在 `LICENSE`。
- **OmenTools**，Copyright (c) 2025 AtmoOmen，MIT。
  - 固定参考版本：[c726d53456d56b82074a3ee8dafdef6ac1831811](https://github.com/AtmoOmen/OmenTools/tree/c726d53456d56b82074a3ee8dafdef6ac1831811)。
  - `Interop/Game/AddonEvent/Implementations/AddonSelectStringEvent.cs` 和 `AddonTalkEvent.cs`：原生菜单文本读取与对话点击事件。
  - 菜单与 Talk 交互同时沿用本工作区 AutoMarket 的独立实现；MIT 全文保存在 `LICENSES/OmenTools.LICENSE`。
- **Dalamud / FFXIVClientStructs / Lumina**：使用本机 Hooks 提供的公共服务、结构和表格；不分发其运行库。
  - 核对本机 `Hooks/26-10-03-01` 的 `RetainerManager`、`AddonRetainerTaskResult`、`AddonRetainerTaskAsk`、`AgentRetainerTask`、`InventoryManager` 与 `RetainerTask`。
  - 原生结构公开参考：[Dalamud-DailyRoutines/FFXIVClientStructs](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs)。

核对日期：2026-10-04。目标：国服 Dalamud API 15、.NET 10、Windows x64。

与 DR 收放部分的差异：自动模式默认关闭；按稳定雇员 ID 重新定位列表序号；增加资源、按钮、任务与身份核对；每笔操作发送一次后等待回执，以新的探险结束时间确认完成；额外确认窗口停止处理；不包含收放后的市场改价功能。

1.0.1 根据本机国服完成报告截图和运行日志移除 `ResultMode == 2` 的“提前召回”推断；此字段仅保留原始值供诊断，不决定是否点击「重新委托」。

1.0.3 延迟对照核对日期：2026-10-06。本机重新构建使用 Hooks `26-10-05-02`。

- DailyRoutines.ModulesPublic [固定版本 081ad4381564d0ad85ac4d1d64b87fbff051512b 的收放流程](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/blob/081ad4381564d0ad85ac4d1d64b87fbff051512b/Interface/AutoRetainerWork/AutoRetainerWork.CollectWorker.cs)：逐步等待界面就绪，不插入固定操作延迟；该任务队列超时为 15 秒，列表挂机检查以 5 秒节流并延后 1 秒触发。[进入雇员](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/blob/081ad4381564d0ad85ac4d1d64b87fbff051512b/Interface/AutoRetainerWork/AutoRetainerWork.cs)以 100 毫秒节流，并声明 AutoTalkSkip 为前置模块。
- OmenTools [固定版本 ad54259b9215a8eb01dad18495e928b6857585bb 的 TaskHelper](https://github.com/AtmoOmen/OmenTools/blob/ad54259b9215a8eb01dad18495e928b6857585bb/Threading/TaskHelper/TaskHelper.cs)：`RetryIntervalMS`、`TaskIntervalMS` 默认均为 0；用于核对 DR 没有隐含的每步 350 毫秒等待。仅参考调度方式，没有引入 TaskHelper 或新的运行库。
- 本插件相应改为默认无额外等待，收放期间每帧读取状态；进入雇员和重复对话点击保留独立的 100 毫秒节流。对话仍使用本插件已有的原生点击方式，不实现 DR 的全局 AutoTalkSkip 钩子；实际速度也受游戏界面动画、服务器响应和帧率影响。单步 30 秒超时及交易回执核对继续保留。
