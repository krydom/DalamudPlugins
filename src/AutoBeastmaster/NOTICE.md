# 资料与许可

AutoBeastmaster 使用独立的任务调度、客户端适配、界面和验证代码。下面列出构建内置数据采用的来源和参考项目。运行时不会联网下载数据、插件或代码。

## 数据来源

- [MobGrinder 的野外图鉴数据](https://github.com/irimsky/MobGrinder/blob/1e345fbdbbeaacc181cc3a2cfc9d62501a5ef820/docs/beastmaster-sources.json)提供图鉴编号、野怪 ID、等级与部分地图坐标，原始资料来自[艾欧泽亚天气](https://eorzea-weather.com/zh/beastmaster)。已用国服数据表核对名称并合并邻近点，保留 [MIT 声明](LICENSES/MobGrinder.txt)。
- [FFXIV Teamcraft 数据集](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft/blob/cb9eede14f45cd16b4ee229e7a80e624a44c0209/libs/data/src/lib/json/monsters.json)用于统计各等级常驻野怪密度和筛选候选营地，保留 [MIT 声明](LICENSES/Teamcraft.txt)。
- [LuminaSupplemental 5.1.2 的 MobSpawn.csv](https://github.com/Critical-Impact/LuminaSupplemental/blob/50d99b1d70b2f7a1d5ff4df8f2c4b4cafd7f27ac/src/LuminaSupplemental.Excel/Generated/MobSpawn.csv)提供阴沟毒液和角祖的候选坐标记录。仅提取对应地图的 X/Y 事实数据，做了过滤、去重和排序。附[上游许可](LICENSES/LuminaSupplemental.txt)和本项目的转换脚本。
- 当前客户端的 XBMPet、Pet、BNpcName、Fate、Item、SpecialShop、ENpcBase、ENpcResident、Level、Quest、Action、Status 等表用于核对国服数据。未打包游戏客户端、第三方 DLL 或完整游戏表。

## 参考

- [AutoLevel](https://github.com/Twiliminal/ff14-dalamud/tree/main/plugins/auto-level) 的适级临危受命和野外后备练级思路。
- [NoFocusLab Beastmaster Helper](https://github.com/NoFocusLab/ffxivplugins/tree/main/BeastmasterHelper) 的捕获与练级切换思路。
- [驯兽师助手](https://github.com/anmili2022/Beastmaster) 的职业机制说明。
- [vnavmesh](https://github.com/awgil/ffxiv_navmesh) 的寻路接口，[ADS 购物流程文档](https://github.com/McVaxius/ADS/blob/main/docs/SHOP_PURCHASING.md) 的交易核对思路。
- [官方职业指南](https://na.finalfantasyxiv.com/jobguide/beastmaster/)与[魔兽图鉴](https://ff14.huijiwiki.com/wiki/魔兽图鉴)用于核对图鉴来源及科纳格壶机制。

## 战斗与导航参考

- 战斗循环参照[官方职业指南](https://na.finalfantasyxiv.com/jobguide/beastmaster/)的技力与兽心协作机制，并对照 [RotationSolverReborn 的 BST 循环](https://github.com/FFXIV-CombatReborn/RotationSolverReborn/blob/0575b935d030c491e52787a44184588eedd20452/RotationSolver/Rotations/Limited/Beastmaster/BST_Reborn.cs)、[BossMod 的 BST 循环](https://github.com/awgil/ffxiv_bossmod/blob/dfc735144b0286b8183e76ce44f0b439a7a0a2c4/BossMod.Autorotation/Standard/xan/Melee/BST.cs)核对职业量谱和动作含义。动作名称、目标类型、等级与连击前置以国服客户端表校验。插件独立选择技能，运行时无需安装上述循环。
- 参考 vnavmesh 的 [AsyncMoveRequest](https://github.com/awgil/ffxiv_navmesh/blob/38d2a24c3306f24640e64efe13915a78d301e878/vnavmesh/AsyncMoveRequest.cs) 核对自动重算和路径完成时序。脱困仅通过公开寻路接口和游戏内跳跃操作执行。

## 重新生成数据

源码包内的 JSON 可以直接编译。重新生成时使用 Python 3.10 或更高版本。只有维护数据时才需要以下步骤。

1. 用 `dotnet run --project tools/CheckGame.csproj -- <sqpack目录> dev` 在本地生成 names.tsv 和 extra.txt。
2. 将以上固定提交的三份数据文件依次保存为 dev/mob.json、dev/monsters.json、dev/spawn.csv。
3. 在项目根目录执行 `python -X utf8 tools/build_data.py`。新生成的 Data/Bestiary.json 记录图鉴及巡查点，Data/Camps.json 为各等级生成独立候选记录。
4. 重新运行带 `-SqPack` 的构建，再核对游戏内路线和版本差异。
