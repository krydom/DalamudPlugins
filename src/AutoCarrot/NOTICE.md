# 来源、版本及许可

AutoCarrot 的巡查状态机、中文界面、导航生命周期和回归检查在本目录实现；项目使用 GNU Affero General Public License version 3 or later，全文见 `LICENSE`。完整可构建源码与构建脚本随源码包提供。

## BOCCHI

- 作者 / 项目：OhKannaDuh 及 BOCCHI contributors。
- 仓库：https://github.com/OhKannaDuh/BOCCHI
- 固定版本：`400de1ca05a327f016978168560d511e74ff5eed`
- 复制的数据：`BOCCHI.Treasure/Data/SouthHorn/carrot_locations.json`，本项目保存在 `Data/south-horn.carrots.json`，原文未修改；来源元数据 `generatedAtUtc=2026-08-10T10:11:58.2868756Z`，`source=worker-accepted`。
- 技术参考：`BOCCHI.Treasure/Services/CarrotHunterService.cs`、`CarrotTracker.cs`、`BOCCHI.Common/Data/OccultObjectType.cs`、`BOCCHI.Common/Services/InventoryItemAssist.cs`、`BOCCHI.Treasure/ChainRecipes/OpenTreasureCofferChain.cs`。
- 许可：AGPL-3.0，原始许可证保存在 `LICENSES/BOCCHI-AGPL-3.0.txt`。仓库 LICENSE 为通用许可文本；原作者署名在此保留。

- 1.2.0 新增复制 `BOCCHI.Treasure/Data/SouthHorn/treasure_locations.json`，固定版本 `5f3d33a5d72cb5dee373d10dcc3a74f600fdac74`，原文保存在 `Data/south-horn.treasures.json`；8 个银箱点、60 个铜箱点，来源 `layout`。与先前版本 `400de1ca05a327f016978168560d511e74ff5eed` 数据一致。
- 1.2.0 参考该项目 `TreasureHuntFillGate.cs` 的银 8／铜 30 上限，`TreasureTracker.cs` 的日志 10965／10966 与参数顺序、`TreasureCoffer.cs` 的模型 1596／1597 与开启标志、`PhantomActions.cs` 的自由人技能表读取。中文屏幕提示模板另从本机国服数据以 `ToMacroString()` 读取，保留 `<num(lnum1)>` 和 `<num(lnum2)>`。状态机、回执窗口和 TSP 路线由本项目实现。

## Daily Routines

- 作者 / 项目：Dalamud-DailyRoutines contributors。
- 参考：https://github.com/Dalamud-DailyRoutines/DailyRoutines.ModulesPublic/blob/d0dc979059080751953530f8d8bbf4e9ddab051c/Duty/OccultCrescentHelper/OccultCrescentHelper.Treasure.cs
- 固定版本：`d0dc979059080751953530f8d8bbf4e9ddab051c`
- 参考范围：新月岛的对象识别、候选点巡查、南征地下高度 -20、12/24 移动速度、碰撞控制签名及副本位置更新拦截。1.1.0 通过反射调用已加载的 DR/OmenTools 单例完成位置同步；不打包或初始化另一套 DR 服务。
- 1.1.3 重新核对 `MoveToNextTreasurePoint`、`EnqueueMoveTo` 和 `StopAutoTreasureHunt`：DR 的地下巡查直接逐帧使用 TPSmooth，不要求沿途地面射线命中；停止会中止任务并释放移动锁与碰撞控制。本插件相应取消所有启动和移动步骤中的地面探测。
- 1.1.8 参考同一版本 `OccultCrescentHelper.cs` 的亚返回动作 ID `41343`，以及 `MoveToNextTreasurePoint` 的动作可用性检查和返回后水平位置转移判定；本插件使用游戏原生动作接口，最后开箱后释放控制，再等待读条/加载与实际转移确认。
- 1.1.9 在 2026-10-16 核对本机 DR `2.2.3.4` 与公开 `OccultCrescentHelper.Treasure.cs`：`PlayerController` 迁移至 `FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control`；碰撞签名、骑乘 24 / 步行 12 和游戏帧时间计步规则未变。更新仅适配类型所在的程序集。
- 许可：AGPL-3.0，原始许可证保存在 `LICENSES/DailyRoutines-AGPL-3.0.txt`。

- 1.2.0 于 2026-10-18 核对公开 `aa5832c9a78142bf48ef78913e9cbf9746bab96f` 的南岛内外环、`HandleAutoOpenTreasures`、`InteractWithTreasure` 及 `PhantomJobSwitchCommand.cs`：新银铜箱流程采用地下骑乘开箱、`EventObjectManager` 活动对象与 `TreasureOpenPacket`，自由人切换调用游戏的 `AgentMKDSupportJobList.ChangeSupportJob(0)`。移动沿用本插件原有的 DR 桥接。

## OmenTools

- 作者：AtmoOmen；项目：https://github.com/AtmoOmen/OmenTools
- 核对的公开版本：`c726d53456d56b82074a3ee8dafdef6ac1831811`。
- 参考：`OmenService/Implementations/Managers/Movement/MovementManager.cs` 的平滑移动、自动前进状态处理；`OmenService/Implementations/Managers/GamePacketManager.cs` 的带标记封包发送及 PreSend 回调。
- 本机运行契约来自 Daily Routines `2.2.2.0/OmenTools.dll`：`MovementManager.GetInstanceMoveType`、`PositionUpdateInstancePacket`、`GamePacketManager.RegPreSendPacket/Unreg` 和 `PlayerController`。布局通过元数据读取并要求与核对过的国服偏移一致；动作执行前必须已有活动角色和正确区域。
- 1.1.1 额外核对本机程序集的 `GetTPSmoothNextPosition` 和 `GameState.get_DeltaTime`：水平位移为速度乘以游戏 `Framework.FrameDeltaTime`。本插件读取同一字段，以 `FrameCounter` 限制重复步进，并额外将单帧计入的时间限制为 100 毫秒；保留终点前地下行进、到达后升到目标高度的行为。
- 1.1.2 核对本机 `RaycastHelper.TryGetGroundPosition`、`TryGetNearestVerticalHit`：使用射线命中的 `Point`，不要求 `Normal.Y`。本插件修正相同位置查询中的额外法线判断。
- 1.1.3 停止时的可选地面恢复优先调用 DR 的 `TryGetNearestVerticalHit` 与 `TryGetGroundPosition`。公开文件 `Interop/Game/Helpers/RaycastHelper.cs` 和本机程序集均确认默认场景查询不启用材质过滤；这与 FFXIVClientStructs 的 `RaycastMaterialFilter` 便捷重载不同。探测只用于退出恢复，不影响巡查。本插件的胡萝卜道具使用仍在对象真实位置进行，未复制 DR 的 TreasureOpenPacket 交互方式。
- 1.1.9 读取本机 DR `2.2.3.4/OmenTools.dll` 与 `FFXIVClientStructs.Expansion.dll` 的类型元数据和移动方法 IL：`MoveControllerWalk` 偏移 `0x10`、`IsMovementInputLocked` 偏移 `0x124`、`ControlStateBitmask` 偏移 `0x580`；`MoveState` 仍是位图的第 8–15 位。控制器指针由 DR 初始化的扩展程序集提供，本插件不分发或初始化该程序集。
- 1.1.10 核对本机 `MovementManager.TPPlayerAddress`：飞行/潜水条件下更新 `MoveControllerFly.MountPosition`，其他情况下更新玩家对象位置；落地恢复通过该已加载实例处理残留飞行位置缓存。只对已验证的附近地面做有限垂直校正，不创建 DR 任务或重新接管碰撞/输入；正常移动沿用原流程。
- 1.1.11 于 2026-10-17 核对本机 DR `2.2.4.0/OmenTools.dll` 的 `TPPlayerAddress`、`Dismount`、`TPGround`、`ExecuteTPSmoothPosition` IL 和公开 [MovementManager.cs](https://github.com/AtmoOmen/OmenTools/blob/main/OmenService/Implementations/Managers/Movement/MovementManager.cs)：`TPPlayerAddress` 仅改变位置，返回值不代表游戏已确认落地；`MoveState` 的 3→1 处理是禁止自动前进，并不是清除跳跃条件。附近落地恢复由本插件控制，不冒充 DR 的落地完成回执。
- 1.1.11 核对 [RaycastHelper.cs](https://github.com/AtmoOmen/OmenTools/blob/main/Interop/Game/Helpers/RaycastHelper.cs) 与本机同名接口，使用 `TryGetGroundHit` 从附近上方向下检查地面，使用 `HasLineOfSight` 检查站立空间和短段通路。保留命中法线用于坡度检查；法线缺失时使用周围地面采样验证支撑，不影响原有地下移动或停止时的可选垂直恢复。候选落脚点、重试去重和正常碰撞下的有限步进是本插件的实现；不直接改写游戏跳跃条件或未核实的物理状态字段。
- MIT 许可证保存在 `LICENSES/OmenTools-MIT.txt`。OmenTools 程序集不随包分发；由用户已启用的 DR 提供。

- 1.2.0 核对本机 DR `2.2.4.1/OmenTools.dll` 的 `TreasureOpenPacket(ulong)`、`Send()`、`UpstreamOpcode.TreasureOpenOpcode`，并参考公开 `5e8859b5655b7ced3d4c0014944fc82ae811d153` 对应封包定义；运行时只调用 DR 已加载的封包构造与发送。开箱前按原有帧速移动到箱子 X/Z，前后位置同步均使用当前位置，不附加水平瞬移。银铜箱开箱与亚返回等待使用同帧预算约束下的保持位置功能。

## vnavmesh 与本机运行接口

- 官方 IPC 参考：https://github.com/awgil/ffxiv_navmesh/blob/6fc80725eb8290472eee433fc4be7ee06ec79357/vnavmesh/IPCProvider.cs
- 本机已安装版本：`1.2.3.14`，已读取程序集元数据确认本插件使用的 IPC 名称和签名。
- 使用 `Nav.IsReady`、`Nav.PathfindCancelable`、`Path.MoveTo`、`Path.Stop`、`Path.IsRunning`、`Path.GetMovementAllowed`、`SimpleMove.PathfindInProgress`。该项目仅作为运行时前置，未复制其实现。
- 编译接口来自本机 XIVLauncherCN `26-10-17-01` 的 Dalamud API 15 与 FFXIVClientStructs。游戏/框架程序集及 vnavmesh 不随包附带。
- 地面查询字段语义参考 [FFXIVClientStructs 的 BGCollisionModule / RaycastHit 定义](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Common/Component/BGCollision/BGCollisionModule.cs)（核对日期 2026-10-03）：`RaycastHit.Normal` 并非所有碰撞类型都会填充。公开说明与本机程序集的结构、射线重载一致。
