# krydom 的 Dalamud 插件库

适用于国服 XIVLauncherCN、Dalamud API 15 和 Windows x64。添加下面一条库链即可搜索四个插件。

```text
https://raw.githubusercontent.com/krydom/DalamudPlugins/main/pluginmaster.json
```

1. 游戏内输入 `/xlsettings`，进入 **插件 → 第三方插件**。部分版本将这个入口称为「自定义插件仓库」。
2. 粘贴上面的地址，点击添加，勾选启用并保存。
3. 输入 `/xlplugins` 打开插件安装器，搜索 **`krydom`** 查看全部，也可以按下表中的名称或中文关键词搜索。

> 如果之前用本地 DLL 加载过同名插件，请先停止任务，在「本地插件」停用原副本并保存，再安装仓库版。更新时继续使用同一条库链。

## 插件列表

| 插件和使用说明 | 版本 | 中文搜索词 | 打开面板 |
| --- | --- | --- | --- |
| [AutoCarrot](src/AutoCarrot) | 1.3.12.0 | 新月岛、胡萝卜、寻宝 | `/autocarrot` |
| [AutoMarket](src/AutoMarket) | 1.0.35.0 | 雇员、改价、出售 | `/automarket` |
| [AutoRetainerCollect](src/AutoRetainerCollect) | 1.0.3.0 | 自动收放、雇员、探险 | `/arcollect` |
| [AutoBeastmaster](src/AutoBeastmaster) | 1.0.6.0 | 驯兽师、练级、抓怪、图鉴 | `/abm` |

- **AutoCarrot** 自动巡查南岛胡萝卜并开箱。15 号点固定原地亚返回，其他点落地失败时也会回营传送并骑乘取宝。遁地巡查需要 Daily Routines，地面寻路和骑乘取宝需要 vnavmesh。
- **AutoMarket** 支持批量改价和上架，可联动 Daily Routines 的「更好的市场布告板」。**默认启用低利润委托出售，符合条件的物品可能卖给系统。** 首次运行前请核对出售规则、价格保护及参与的雇员。
- **AutoRetainerCollect** 在传唤铃处领取已完成的探险，并再次派遣相同任务。请避免多个插件同时操作雇员界面。
- **AutoBeastmaster** 支持驯兽师 1–50 级练级、野外捕获和按图鉴补缺。野外模式需要 vnavmesh。职业任务、进本和副本推进需自行完成，科纳格壶的使用与兑换默认关闭。首版已通过离线测试，尚未在游戏内实测。

## 其他插件的上游库链

以下链接由上游维护，按需单独添加。本仓库不分发这两个插件。

### Lifestream

[NiGuangOwO 国服适配库](https://github.com/NiGuangOwO/DalamudPlugins) 收录了 API 15 版本，可搜索 `Lifestream`。

```text
https://raw.githubusercontent.com/NiGuangOwO/DalamudPlugins/main/pluginmaster.json
```

### DCTravelerX

[原项目](https://github.com/Dalamud-DailyRoutines/DCTraveler) 指向 [AtmoOmen 插件库](https://github.com/AtmoOmen/DalamudPlugins)。该库当前公布的地址为

```text
https://plugins.atmoomen.top/pluginmaster.json
```

**截至 2026-12-28，该库已查不到 DCTravelerX。** 原项目已经归档，仍可查看 [上游 0.3.5.0 发布页](https://github.com/Dalamud-DailyRoutines/DCTraveler/releases/tag/0.3.5.0)。该版本的清单标注 API 15，当前游戏版本的实际兼容性未经验证。

## 源码与发布

每个项目在 [src](src) 下保留源码、回归测试、构建脚本、`LICENSE` 和 `NOTICE.md`。在装有 .NET 10 SDK 和国服 API 15 Hooks 的 Windows x64 上，可在项目目录运行 `./build.ps1` 单独构建。

维护仓库时，在对应项目的 `.csproj` 和同名 `.json` 中同步提升版本号，更新说明和上表。然后在仓库根目录用 PowerShell 7.6 或更高版本执行

```powershell
./tools/Build-Repository.ps1
```

脚本会为新版本构建、测试并打包，保留旧版本 ZIP，生成 [pluginmaster.json](pluginmaster.json) 和 [SHA-256 校验值](SHA256SUMS)。默认使用 `$env:APPDATA/XIVLauncherCN/addon/Hooks/dev`，可用 `-DalamudLibPath` 指定其他 API 15 Hooks 路径。提交源码、安装包、清单和校验值并推送到 `main` 后，执行以下命令核对公网下载、清单、搜索匹配和包内文件。

```powershell
./tools/Test-Repository.ps1 -Online
```
