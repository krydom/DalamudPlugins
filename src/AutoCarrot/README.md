# AutoCarrot · 新月岛寻宝

进入新月岛南征之章，携带好运胡萝卜。输入 `/autocarrot` 打开面板，检查启用点位和移动模式。启动前请停止其他自动寻宝或移动任务。

| 功能 | 使用条件 |
| --- | --- |
| 地面巡查和南岛 15 号点骑乘取宝 | 启用 vnavmesh 并等待网格加载 |
| 默认跑刀模式 | 启用 Daily Routines（DR） |
| 入岛满箱检查 | 解锁探宝所需的自由人技能和辅助武士，按需开启 |
| 北岛联动 | 启用撒娇罐和 DR 的「新月岛助手」模块 |

| 命令 | 作用 |
| --- | --- |
| `/autocarrot start` | 从最近的启用点开始巡查，直至道具用完 |
| `/autocarrot treasure` | 检查银箱和铜箱数量，满箱时开始跑刀 |
| `/autocarrot pause`、`/autocarrot resume` | 暂停或继续 |
| `/autocarrot stop` | 结束任务，取消本插件发起的移动 |
| `/autocarrot status` | 查看状态和剩余道具 |

路线和点位随程序集内嵌，原始数据和路线生成工具分别在 [Data](Data) 和 [tools](tools)。第三方联动依赖其当前版本提供的接口，升级后请先检查运行状态。

[安装与构建](../../README.md) · [来源和许可](NOTICE.md) · [许可证](LICENSE)
