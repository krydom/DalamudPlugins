# 来源与许可证

AutoMarket 是独立插件，不是 Daily Routines 官方组件，也不加载、修改或解除 Daily Routines 本体的任何限制。市场操作流程与规则参考以下公开源码，并以新的独立服务、队列和 ImGui 界面实现。

- **DailyRoutines.ModulesPublic**，Daily Routines / AtmoOmen 及贡献者，AGPL-3.0：
  - [固定源码版本 d0dc979059080751953530f8d8bbf4e9ddab051c](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/tree/d0dc979059080751953530f8d8bbf4e9ddab051c)
  - `Interface/AutoRetainerWork/AutoRetainerWork.PriceAdjustWorker.cs`
  - `Interface/AutoRetainerWork/AutoRetainerWork.cs`
  - `Interface/BetterMarketBoard/BetterMarketBoard.Data.cs`
  - `Interface/BetterMarketBoard/BetterMarketBoard.UI.MarketData.cs` 的原生列表成套出售标志（`IsSellingAsSet`）。
  - `Interface/BetterMarketBoard/BetterMarketBoard.cs` 的 `SearchItem(uint) -> bool` 与 `ToggleOverlay(bool?) -> bool` IPC，用于可选的出售界面联动。
  - 保留来源工程 AGPL-3.0 完整许可证于 `LICENSE`。AutoMarket 的相应派生实现按 AGPL-3.0 发布。
- **OmenTools**，Copyright (c) 2025 AtmoOmen，MIT：核对原生界面交互与结构的参考来源。完整许可文本保留于 `LICENSES/OmenTools.LICENSE`。
  - [固定源码版本 c726d53456d56b82074a3ee8dafdef6ac1831811](https://github.com/AtmoOmen/OmenTools/tree/c726d53456d56b82074a3ee8dafdef6ac1831811)
  - `Interop/Game/AddonEvent/Implementations/AddonTalkEvent.cs`
  - `Interop/Game/AddonEvent/Implementations/AddonSelectStringEvent.cs`
  - `Interop/Game/AddonEvent/Implementations/AddonContextMenuEvent.cs`
  - `Interop/Game/Models/Native/AgentRetainer.cs`，包括按 `ushort` 读取出售物品槽位，避免本机 FFCS 的 `int` 声明将相邻字节参与槽位比较。
  - `Extensions/InfoProxyItemSearchExtension.cs`
  - `OmenService/Implementations/Infos/GameState.Internal.cs` 的服务器查询结果观察方式，用于区分确认无在售与请求被拒绝。
  - 不包含 OmenTools DLL；调用本机 FFXIVClientStructs 已公开的结构和方法。
- **Dalamud / FFXIVClientStructs / Lumina**：使用本机 Dalamud 提供的运行库引用，不在发布包中重新打包这些库。
- **ffxiv-datamining-cn**：[Item.csv 固定版本 9ac8b57bd3f716262bd5c713e8678ee510b07fb8](https://github.com/thewakingsands/ffxiv-datamining-cn/blob/9ac8b57bd3f716262bd5c713e8678ee510b07fb8/Item.csv)，用于核对单次出售材料的基础物品 ID：焦炭 `5530`、树汁块 `5532`、天水 `36263`、彩蝶鳞粉 `36260`；不按客户端显示名称匹配。

参考版本核对日期：2026-10-03。本机兼容目标：Dalamud API 15、Hooks `26-10-01-01`、.NET SDK `10.0.112`。

2026-10-17 兼容及收购价复核（1.0.32）：

- 本机游戏 `2026.10.06.0000.0000`，当前 Hooks `26-10-17-01`，Dalamud `15.0.3.7`，FFXIVClientStructs `7.57.0.9563`。使用当前安装的库重新构建；没有引入新的交易钩子。
- DR 的 [10 月 12 日任务回调适配](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/commit/4e87846f6e3b61c485d5f72a5f2e5f7a08da1efe)和 [10 月 13 日 AgentRetainer 引用调整](https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/commit/63f6ed6c64593a82033401208682130f669ccf06)没有改变此处的税后阈值公式；AutoMarket 使用独立队列及 FFCS 原生 AgentRetainer 引用。
- 读取本机游戏资源并在运行中只读对照：雄略魔晶石拾壹型（41760）在 Lumina 与原生 Item 行中的基础 `PriceLow` 都是 197，`FilterGroup` 为 13，未发现这项字段偏移。[官方物品页](https://na.finalfantasyxiv.com/lodestone/playguide/db/item/cfc13243f27/)标注收购价 217，与用户的当前游戏显示一致。原实现把基础价当最终收购价，遗漏魔晶石加成；HQ 也使用了截断而非向上取整。
- 按本机游戏物品价格计算分支复核后，将换算集中到 `VendorPricing`：HQ 先乘 1.1 向上取整；魔晶石本身再乘 1.1 向上取整；其他带镶嵌的物品按实际镶嵌数量计算加成。`GameAccess` 在背包、兵装库、雇员出售列表与规则面板共用此函数。临时原生行读取诊断已移除，正式插件不依赖新增的硬编码内存偏移。

与参考模块的有意差异：自动定价固定为本服 NQ/HQ 合并最低在售价减 1；无有效在售时取本服最近成交价、最多末 4 位改为 9且保留首位；逐件改价的查价超时跳过当前件并继续；价格保护不以另一价格替代统一目标；涨价不会因无符号相减被误认为大幅降价；通用规则的系统收购价取实际物品；行情缓存用整次新结果替换；新上架在查询完成后确认；系统出售只处理选定或刚收回的数量。手动同类定价和库存数量规则仍按品质区分。
