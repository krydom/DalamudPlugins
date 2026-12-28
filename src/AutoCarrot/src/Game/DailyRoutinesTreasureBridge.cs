using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using AutoCarrot.Core;
using Dalamud.Game.ClientState.Objects.Enums;
using Lumina.Excel.Sheets;

namespace AutoCarrot.Game;

// Bind only the already loaded DR module; never create a second module/service
// or load a private copy of DR. A changed contract fails before starting a route.
internal sealed class DailyRoutinesTreasureBridge(Func<bool> loaded, INavigation navigation, Action<string> log) : IDisposable
{
    private readonly AetheryteApproach approach = new(navigation, () => Environment.TickCount64);
    private readonly HashSet<string> sourceNames = new(new[] { 2006473u, 2014664u }
        .Select(id => Services.Data.GetExcelSheet<EObjName>().GetRow(id).Singular.ToString()), StringComparer.OrdinalIgnoreCase);
    private object? pendingCrystal;
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;
    private object? manager, module, treasure, aetheryte, movement, config;
    private MethodInfo? getModule, isEnabled, startRoute, stopRoute, teleport, stopTeleport;
    private FieldInfo? treasureTasks, teleportTasks, queue, currentRoute, autoOpen;
    private PropertyInfo? movementBusy;
    private List<Vector3>? outerRoute, innerRoute;
    private object? outerCrystal, innerCrystal;
    private bool ownRoute, ownTeleport, originalAutoOpen, configured;

    public string Inspect()
    {
        if (!loaded()) return "DailyRoutines 未启用，北岛联动待命";
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "DailyRoutines"))
        {
            Bind(assembly); CheckLive();
            var source = Services.Objects.LocalPlayer is { } player ? FindSource(player.Position) : null;
            var sourceInfo = source == null ? "附近无可交互传送水晶" : $"附近传送水晶 {source.BaseId}，位置 {source.Position}";
            return $"已确认 DR 新月岛助手：北岛外环 {outerRoute!.Count} 点、内环 {innerRoute!.Count} 点；腐坏的街道前 5574、妖火渔村 5575；{sourceInfo}";
        }
        throw new InvalidOperationException("找不到 DailyRoutines 运行实例");
    }

    public void Prepare()
    {
        if (configured) { CheckLive(); return; }
        if (!loaded()) throw new InvalidOperationException("DailyRoutines 未启用");
        var candidates = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "DailyRoutines");
        Exception? failure = null;
        foreach (var assembly in candidates)
        {
            try { Bind(assembly); failure = null; break; }
            catch (Exception ex) { failure = ex; module = null; }
        }
        if (failure != null) throw new InvalidOperationException("DailyRoutines 新月岛助手接口不可用", failure);
        if (module == null) throw new InvalidOperationException("找不到已加载的 DailyRoutines 新月岛助手");
        CheckLive();
        if (TaskBusy(treasureTasks!.GetValue(treasure)) || TaskBusy(teleportTasks!.GetValue(aetheryte)) || movementBusy!.GetValue(movement) is true)
            throw new InvalidOperationException("DailyRoutines 正在执行其他移动或跑刀任务");
        originalAutoOpen = (bool)autoOpen!.GetValue(config)!;
        autoOpen.SetValue(config, true); configured = true;
    }

    private void Bind(Assembly assembly)
    {
        if (sourceNames.Count == 0 || sourceNames.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("无法读取国服传送水晶名称");
        var managerType = assembly.GetType("DailyRoutines.Manager.ModuleManager", true)!;
        manager = managerType.GetMethod("Instance", Static, Type.EmptyTypes)!.Invoke(null, null)
            ?? throw new InvalidOperationException("DailyRoutines 模块管理器未就绪");
        getModule = managerType.GetMethod("GetModuleByName", Instance, [typeof(string)])!;
        isEnabled = managerType.GetMethod("IsModuleEnabled", Instance, [typeof(string)])!;
        module = getModule.Invoke(manager, ["OccultCrescentHelper"])
            ?? throw new InvalidOperationException("DailyRoutines 新月岛助手未加载");
        if (isEnabled.Invoke(manager, ["OccultCrescentHelper"]) is not true)
            throw new InvalidOperationException("请启用 DailyRoutines 的新月岛助手");
        var type = module.GetType();
        treasure = Field(type, "treasureModule").GetValue(module) ?? throw new InvalidOperationException("宝箱模块未就绪");
        aetheryte = Field(type, "aetheryteModule").GetValue(module) ?? throw new InvalidOperationException("水晶模块未就绪");
        config = Field(type, "config").GetValue(module)!;
        autoOpen = Field(config.GetType(), "IsEnabledAutoOpenTreasure");
        var tt = treasure.GetType(); var at = aetheryte.GetType();
        treasureTasks = Field(tt, "treasureTaskHelper"); teleportTasks = Field(at, "moveTaskHelper");
        queue = Field(tt, "queuedGatheringList"); currentRoute = Field(tt, "currentRoute");
        startRoute = Method(tt, "EnqueueAutoTreasureHunt", [typeof(List<Vector3>)]);
        stopRoute = Method(tt, "StopAutoTreasureHunt", Type.EmptyTypes);
        stopTeleport = Method(at, "StopPathfinding", Type.EmptyTypes);
        var routes = (IEnumerable)Field(tt, "Routes", Static).GetValue(null)!;
        outerRoute = innerRoute = null;
        foreach (var route in routes)
        {
            var rt = route.GetType();
            if (Convert.ToUInt32(rt.GetProperty("TerritoryType")!.GetValue(route)) != Ids.NorthTerritory) continue;
            var name = (string)rt.GetProperty("Name")!.GetValue(route)!;
            var points = (List<Vector3>)rt.GetProperty("Points")!.GetValue(route)!;
            if (name.Contains("外环") || name.Contains("Outer", StringComparison.OrdinalIgnoreCase)) outerRoute = points;
            if (name.Contains("内环") || name.Contains("Inner", StringComparison.OrdinalIgnoreCase)) innerRoute = points;
        }
        if (outerRoute is not { Count: > 0 } || innerRoute is not { Count: > 0 } ||
            outerRoute.Any(p => !float.IsFinite(p.LengthSquared())) || innerRoute.Any(p => !float.IsFinite(p.LengthSquared())))
            throw new InvalidOperationException("无法确认北岛外环和内环的有效路线，未开始跑刀");
        var omen = AssemblyLoadContext.GetLoadContext(assembly)!.Assemblies.Single(a => a.GetName().Name == "OmenTools");
        var ct = omen.GetType("OmenTools.Info.Game.CrescentAetheryte", true)!;
        outerCrystal = ct.GetProperty("MolderingOutskirts", Static)!.GetValue(null);
        innerCrystal = ct.GetProperty("UnhallowedHamlet", Static)!.GetValue(null);
        ValidateCrystal(ct, outerCrystal!, EntryTreasureCoordinator.OuterCrystal, EntryTreasureCoordinator.OuterPosition);
        ValidateCrystal(ct, innerCrystal!, EntryTreasureCoordinator.InnerCrystal, EntryTreasureCoordinator.InnerPosition);
        teleport = Method(at, "TryUseAetheryte", [ct]);
        var mt = omen.GetType("OmenTools.OmenService.MovementManager", true)!;
        movement = mt.GetMethod("Instance", Static, Type.EmptyTypes)!.Invoke(null, null)!;
        movementBusy = mt.GetProperty("IsManagerBusy", Instance) ?? throw new MissingMemberException(mt.FullName, "IsManagerBusy");
        // Validate helper instances/properties before enabling auto-open.
        _ = TaskBusy(treasureTasks.GetValue(treasure)); _ = TaskBusy(teleportTasks.GetValue(aetheryte));
    }

    private static void ValidateCrystal(Type type, object crystal, uint id, Vector3 expected)
    {
        if (Convert.ToUInt32(type.GetProperty("DataID")!.GetValue(crystal)) != id ||
            type.GetProperty("Position")!.GetValue(crystal) is not Vector3 p || Vector3.Distance(p, expected) > 1)
            throw new InvalidOperationException("DailyRoutines 北岛水晶数据与国服核对结果不一致");
    }
    private void CheckLive()
    {
        if (!loaded() || module == null || isEnabled!.Invoke(manager, ["OccultCrescentHelper"]) is not true ||
            !ReferenceEquals(getModule!.Invoke(manager, ["OccultCrescentHelper"]), module))
            throw new InvalidOperationException("DailyRoutines 新月岛助手已关闭或重载");
    }
    public bool TeleportBusy { get { CheckLive(); return approach.Active || TaskBusy(teleportTasks!.GetValue(aetheryte)); } }
    public bool Teleport(uint placeNameId, WorldSnapshot world)
    {
        CheckLive();
        var crystal = placeNameId switch
        {
            EntryTreasureCoordinator.OuterCrystal => outerCrystal,
            EntryTreasureCoordinator.InnerCrystal => innerCrystal,
            _ => throw new ArgumentOutOfRangeException(nameof(placeNameId))
        };
        if (TeleportBusy || RouteState.Busy || movementBusy!.GetValue(movement) is true) return false;
        var source = FindSource(world.Position);
        if (source == null || !approach.Begin(world, source)) return false;
        pendingCrystal = crystal;
        log("[撒娇罐联动] 靠近北岛水晶的交互位置，进入 3.5 米范围后传送");
        UpdateTeleport(world);
        return true;
    }
    public void UpdateTeleport(WorldSnapshot world)
    {
        CheckLive();
        if (!approach.Active) return;
        if (!approach.Tick(world, FindSource(world.Position, approach.SourceId))) return;
        var crystal = pendingCrystal ?? throw new InvalidOperationException("北岛传送目标丢失");
        pendingCrystal = null;
        // The old DR approach is never queued: this call is made only within
        // its 4-unit direct-interaction range, after our navigation is stopped.
        ownTeleport = true;
        if (teleport!.Invoke(aetheryte, [crystal]) is not true)
            throw new InvalidOperationException("DailyRoutines 未接受近距离水晶传送");
        log("[撒娇罐联动] 已在水晶交互范围内停步，已请求传送，等待实际抵达");
    }
    private WorldObject? FindSource(Vector3 position, ulong? id = null)
    {
        return Services.Objects.Where(obj => obj.ObjectKind == ObjectKind.EventObj && obj.IsValid() && obj.IsTargetable &&
                (id == null || obj.GameObjectId == id) && sourceNames.Contains(obj.Name.TextValue))
            .Select(obj => new WorldObject(obj.GameObjectId, obj.BaseId, obj.Position, obj.IsTargetable))
            .Where(obj => float.IsFinite(obj.Position.LengthSquared()))
            .OrderBy(obj => Vector3.DistanceSquared(position, obj.Position)).FirstOrDefault();
    }
    public bool StartRoute(bool outer)
    {
        CheckLive();
        if (RouteState.Busy || TeleportBusy || movementBusy!.GetValue(movement) is true) return false;
        ownTeleport = false;
        ownRoute = true;
        startRoute!.Invoke(treasure, [new List<Vector3>((outer ? outerRoute : innerRoute)!)]);
        return RouteState.Busy;
    }
    public DrRouteState RouteState
    {
        get
        {
            CheckLive();
            return new(TaskBusy(treasureTasks!.GetValue(treasure)),
                ((ICollection)queue!.GetValue(treasure)!).Count, ((ICollection)currentRoute!.GetValue(treasure)!).Count);
        }
    }
    private static bool TaskBusy(object? task)
    {
        if (task == null) throw new InvalidOperationException("DailyRoutines 任务管理器未初始化");
        return (bool)(task.GetType().GetProperty("IsBusy", Instance)?.GetValue(task)
            ?? throw new MissingMemberException(task.GetType().FullName, "IsBusy"));
    }
    private static FieldInfo Field(Type type, string name, BindingFlags flags = Instance) =>
        type.GetField(name, flags) ?? throw new MissingFieldException(type.FullName, name);
    private static MethodInfo Method(Type type, string name, Type[] parameters) =>
        type.GetMethod(name, Instance, parameters) ?? throw new MissingMethodException(type.FullName, name);
    public void Dispose()
    {
        pendingCrystal = null;
        approach.Stop();
        // The caller never cancels a DR task that it did not start.
        try { if (ownRoute) stopRoute?.Invoke(treasure, null); }
        finally
        {
            ownRoute = false;
            try { if (ownTeleport) stopTeleport?.Invoke(aetheryte, null); }
            finally
            {
                ownTeleport = false;
                if (configured && autoOpen?.GetValue(config) is true) autoOpen.SetValue(config, originalAutoOpen);
                configured = false; module = null;
            }
        }
    }
}
