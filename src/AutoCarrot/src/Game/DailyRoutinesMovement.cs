using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using AutoCarrot.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using NativeFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace AutoCarrot.Game;

// Optional bridge to the OmenTools instance owned by the loaded DR plugin.
// Do not load another OmenTools.dll or initialize a second global service set.
// Packet layouts/opcodes and movement-state encoding stay owned by DR.
internal sealed unsafe class DailyRoutinesMovement : IUndergroundRuntime, IDisposable
{
    private const string CollisionSignature = "48 89 74 24 ?? 48 89 7C 24 ?? 55 41 56 41 57 48 8D AC 24 ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? F3 0F 10 42";
    private delegate nint CollisionDelegate(nint controller, Vector3* expected, nint state, Vector3* current, nint flags, ushort moveType);
    private Hook<CollisionDelegate>? collision;
    private readonly GroundSurfaceProbe surfaceProbe = new();
    private object? movement, packets;
    private MethodInfo? getMoveType, send, register, unregister, controllerInstance;
    private MethodInfo? placePlayer;
    private MethodInfo? nearestVerticalHit, groundPosition;
    private MethodInfo? groundHit, lineOfSight;
    private FieldInfo? rayHitPoint;
    private FieldInfo? rayHitNormal;
    private object? raycastOptions;
    private ConstructorInfo? packetConstructor;
    private ConstructorInfo? treasurePacketConstructor;
    private MethodInfo? sendTreasure;
    private PropertyInfo? managerBusy;
    private Delegate? packetFilter;
    private Type? filterType;
    private object? normalMove;
    private int positionOpcode, treasureOpcode, lockOffset, stateOffset;
    private nint controller;
    private byte originalInputLock;
    private ulong character;
    private volatile bool leased;
    private bool registered, prepared, disposed;
    public bool HasLease => leased;
    public string UnavailableReason { get; private set; } = "Daily Routines 尚未初始化";
    private static bool DrLoaded => Services.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "DailyRoutines" && p.IsLoaded);
    public bool Ready => prepared && !disposed && DrLoaded;
    public bool TreasureReady => Ready && treasurePacketConstructor != null && sendTreasure != null && treasureOpcode is > 0 and <= ushort.MaxValue;
    public bool Available
    {
        get
        {
            if (!Ready) return false;
            try { return managerBusy?.GetValue(movement) is false && (leased || ReadInputLock() == 0); }
            catch { return false; }
        }
    }
    public Vector3 Position => Services.Objects.LocalPlayer?.Position ?? Vector3.Zero;
    public bool Mounted => Services.Condition[ConditionFlag.Mounted];
    public bool CanRestore => SameCharacter && Services.Objects.LocalPlayer is { IsDead: false };
    public string? SurfaceError => surfaceProbe.Error;
    private string BasicLandingState =>
        $"输入锁={ReadInputLock()}，本插件碰撞屏蔽={collision?.IsEnabled == true}，" +
        $"Jumping={Services.Condition[ConditionFlag.Jumping]}，Jumping61={Services.Condition[ConditionFlag.Jumping61]}，" +
        $"InFlight={Services.Condition[ConditionFlag.InFlight]}，Diving={Services.Condition[ConditionFlag.Diving]}；{DescribeController()}";
    public string LandingState
    {
        get
        {
            try { return DescribeLandingProbe(); }
            catch (Exception ex) { return BasicLandingState + $"；落地射线诊断失败：{ex.Message}"; }
        }
    }

    private string DescribeController()
    {
        try
        {
            var address = ReadController();
            var type = controllerInstance?.DeclaringType;
            if (address == 0 || type == null) return "无移动控制器";
            var values = new List<string>();
            foreach (var name in new[] { "MovementMode", "VerticalVelocity", "GroundClampCooldown", "SubMoveState", "SkipPhysicsFlags", "ControlStateBitmask" })
            {
                var field = type.GetField(name);
                if (field == null) continue;
                var offset = (int)Marshal.OffsetOf(type, name);
                if (offset < 0 || offset + 4 > Marshal.SizeOf(type)) continue;
                var fieldType = field.FieldType.IsEnum ? Enum.GetUnderlyingType(field.FieldType) : field.FieldType;
                string? value = fieldType == typeof(byte) ? Marshal.ReadByte(address, offset).ToString() :
                    fieldType == typeof(int) ? Marshal.ReadInt32(address, offset).ToString() :
                    fieldType == typeof(uint) ? $"0x{Marshal.ReadInt32(address, offset):X8}" :
                    fieldType == typeof(float) ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(address, offset)).ToString("G6") : null;
                if (value != null) values.Add($"{name}={value}");
            }
            return string.Join("，", values);
        }
        catch (Exception ex) { return $"移动状态读取失败：{ex.Message}"; }
    }

    public string DescribeLandingProbe()
    {
        var position = Position;
        var result = $"位置 {position}；{BasicLandingState}";
        if (Ready && groundHit != null)
        {
            object?[] args = [position, null, 6f, 2f, raycastOptions];
            if (groundHit.Invoke(null, args) is true)
                result += $"；DR 射线：{rayHitPoint!.GetValue(args[1])}，法线 {rayHitNormal!.GetValue(args[1])}，材质 {rayHitPoint.DeclaringType!.GetField("Material")?.GetValue(args[1])}";
            else result += "；DR 射线：未命中";
        }
        if (BGCollisionModule.RaycastMaterialFilter(position + Vector3.UnitY * 2, -Vector3.UnitY, out var hit, 6))
            result += $"；游戏材质过滤射线：{hit.Point}，法线 {hit.Normal}，材质 0x{hit.Material:X}";
        else result += "；游戏材质过滤射线：未命中";
        return result;
    }
    public MovementFrame Frame
    {
        get
        {
            var framework = NativeFramework.Instance();
            if (framework == null) throw new InvalidOperationException("无法读取游戏帧时间");
            // Inspected DR 2.2.2.0 / 2.2.3.4: GameState.DeltaTime reads this
            // field. RealFrameDeltaTime / elapsed plugin time are not equivalent.
            return new(framework->FrameCounter, framework->FrameDeltaTime);
        }
    }

    public bool Prepare()
    {
        if (leased) return Ready;
        surfaceProbe.Reset();
        if (!DrLoaded) { prepared = false; UnavailableReason = "Daily Routines 未启用"; return false; }
        try
        {
            UnregisterFilter();
            var candidates = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name == "DailyRoutines")
                .SelectMany(a => AssemblyLoadContext.GetLoadContext(a)?.Assemblies ?? [])
                .Where(a => a.GetName().Name == "OmenTools").Distinct().ToArray();
            if (candidates.Length == 0) throw new InvalidOperationException("找不到 DR 已加载的 OmenTools");
            Exception? lastError = null;
            foreach (var assembly in candidates)
            {
                try { Bind(assembly); lastError = null; break; }
                catch (Exception ex) { lastError = ex; }
            }
            if (lastError != null) throw lastError;
            collision ??= Services.Interop.HookFromAddress<CollisionDelegate>(Services.SigScanner.ScanText(CollisionSignature), CollisionDetour);
            prepared = true; UnavailableReason = "";
            return true;
        }
        catch (Exception ex)
        {
            prepared = false;
            UnavailableReason = (ex.InnerException ?? ex).Message;
            Services.Log.Warning(ex, "DR 遁地接口未就绪，允许回退地面寻路");
            return false;
        }
    }

    private void Bind(Assembly assembly)
    {
        var movementType = RequiredType(assembly, "OmenTools.OmenService.MovementManager");
        var managerType = RequiredType(assembly, "OmenTools.OmenService.GamePacketManager");
        var packetType = RequiredType(assembly, "OmenTools.Info.Game.Packets.Upstream.PositionUpdateInstancePacket");
        var moveEnum = packetType.GetNestedType("MoveType") ?? throw new MissingMemberException("PositionUpdateInstancePacket.MoveType");
        var controllerBinding = DrControllerBinding.Resolve(assembly);
        movement = Singleton(movementType);
        packets = Singleton(managerType);
        managerBusy = movementType.GetProperty("IsManagerBusy") ?? throw new MissingMemberException("IsManagerBusy");
        getMoveType = movementType.GetMethod("GetInstanceMoveType", [moveEnum]) ?? throw new MissingMethodException("GetInstanceMoveType");
        placePlayer = movementType.GetMethod("TPPlayerAddress", [typeof(Vector3)]);
        normalMove = Enum.Parse(moveEnum, "NormalMove0");
        // Use the same optional surface helper as DR's TPGround. Unlike the
        // material-filter convenience overload, this searches all loaded scenes
        // with DR's default ray options, including upward from underground.
        nearestVerticalHit = groundPosition = groundHit = lineOfSight = null;
        rayHitPoint = rayHitNormal = null; raycastOptions = null;
        var raycastHelper = assembly.GetType("OmenTools.Interop.Game.Helpers.RaycastHelper");
        var optionsType = raycastHelper?.GetNestedType("RaycastOptions");
        if (optionsType != null)
        {
            groundPosition = raycastHelper!.GetMethod("TryGetGroundPosition",
                [typeof(Vector3), typeof(Vector3).MakeByRefType(), typeof(float), typeof(float), optionsType]);
            var candidate = raycastHelper.GetMethods().FirstOrDefault(m => m.Name == "TryGetNearestVerticalHit" && m.GetParameters().Length == 5);
            var parameters = candidate?.GetParameters();
            if (parameters is { Length: 5 } && parameters[0].ParameterType == typeof(Vector3) &&
                parameters[1].IsOut && parameters[2].ParameterType == typeof(float) &&
                parameters[3].ParameterType == typeof(float) && parameters[4].ParameterType == optionsType)
            {
                rayHitPoint = parameters[1].ParameterType.GetElementType()?.GetField("Point");
                if (rayHitPoint?.FieldType == typeof(Vector3)) nearestVerticalHit = candidate;
            }
            raycastOptions = Activator.CreateInstance(optionsType);
            if (rayHitPoint?.DeclaringType is { } hitType)
            {
                groundHit = raycastHelper.GetMethod("TryGetGroundHit",
                    [typeof(Vector3), hitType.MakeByRefType(), typeof(float), typeof(float), optionsType]);
                rayHitNormal = hitType.GetField("Normal");
                if (rayHitNormal?.FieldType != typeof(Vector3)) groundHit = null;
                lineOfSight = raycastHelper.GetMethod("HasLineOfSight", [typeof(Vector3), typeof(Vector3), optionsType]);
            }
        }
        packetConstructor = packetType.GetConstructor([typeof(float), typeof(Vector3), moveEnum]) ?? throw new MissingMethodException("PositionUpdateInstancePacket constructor");
        send = packetType.GetMethod("Send", Type.EmptyTypes) ?? throw new MissingMethodException("Send");
        // Optional for carrot hunts; the silver/bronze engine requires this
        // contract explicitly before using DR's native treasure packet sender.
        var treasureType = assembly.GetType("OmenTools.Info.Game.Packets.Upstream.TreasureOpenPacket");
        treasurePacketConstructor = treasureType?.GetConstructor([typeof(ulong)]);
        sendTreasure = treasureType?.GetMethod("Send", Type.EmptyTypes);
        filterType = managerType.GetNestedType("PreSendPacketDelegate") ?? throw new MissingMemberException("PreSendPacketDelegate");
        register = managerType.GetMethod("RegPreSendPacket", [filterType, filterType.MakeArrayType()]) ?? throw new MissingMethodException("RegPreSendPacket");
        unregister = managerType.GetMethod("Unreg", [filterType.MakeArrayType()]) ?? throw new MissingMethodException("Unreg");
        packetFilter = Delegate.CreateDelegate(filterType, this, GetType().GetMethod(nameof(FilterPacket), BindingFlags.NonPublic | BindingFlags.Instance)!);
        var opcodeType = RequiredType(assembly, "OmenTools.Info.Game.Packets.Upstream.UpstreamOpcode");
        positionOpcode = (int)(opcodeType.GetProperty("PositionUpdateInstanceOpcode")?.GetValue(null) ?? 0);
        treasureOpcode = (int)(opcodeType.GetProperty("TreasureOpenOpcode")?.GetValue(null) ?? 0);
        if (positionOpcode is <= 0 or > ushort.MaxValue) throw new InvalidOperationException("DR 尚未解析副本位置更新操作码");
        controllerInstance = controllerBinding.Instance;
        lockOffset = controllerBinding.InputLockOffset;
        stateOffset = controllerBinding.StateOffset;
        if (ReadController() == 0) throw new InvalidOperationException("DR 移动控制器尚未初始化");
    }
    private static Type RequiredType(Assembly assembly, string name) => assembly.GetType(name, true)!;
    private static object Singleton(Type type) => type.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)?.Invoke(null, null)
        ?? throw new InvalidOperationException($"{type.Name} 尚未初始化");
    private nint ReadController()
    {
        var value = controllerInstance?.Invoke(null, null);
        return value == null ? 0 : (nint)Pointer.Unbox(value);
    }
    private byte ReadInputLock()
    {
        var address = ReadController();
        return address == 0 ? (byte)1 : Marshal.ReadByte(address, lockOffset);
    }
    private bool SameCharacter => Services.ClientState.IsLoggedIn && Services.ClientState.TerritoryType == Ids.Territory &&
        Services.PlayerState.ContentId == character && Services.Objects.LocalPlayer != null &&
        !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

    public void Acquire()
    {
        if (leased) return;
        if (!Available || Services.ClientState.TerritoryType != Ids.Territory || Services.Objects.LocalPlayer == null)
            throw new InvalidOperationException("无法取得 DR 移动控制");
        character = Services.PlayerState.ContentId;
        controller = ReadController(); originalInputLock = Marshal.ReadByte(controller, lockOffset);
        try
        {
            if (register!.Invoke(packets, [packetFilter, Array.CreateInstance(filterType!, 0)]) is not true)
                throw new InvalidOperationException("注册 DR 位置同步控制失败");
            registered = true;
            collision!.Enable();
            Marshal.WriteByte(controller, lockOffset, 1);
            leased = true;
        }
        catch
        {
            leased = false;
            collision?.Disable();
            Marshal.WriteByte(controller, lockOffset, originalInputLock);
            UnregisterFilter(); controller = 0;
            throw;
        }
    }

    public bool TrySurface(Vector3 position, out Vector3 surface)
    {
        if (Ready && nearestVerticalHit != null)
        {
            try
            {
                object?[] args = [position, null, 1000f, 1000f, raycastOptions];
                if (nearestVerticalHit.Invoke(null, args) is true && rayHitPoint!.GetValue(args[1]) is Vector3 point &&
                    float.IsFinite(point.LengthSquared()) && point.Y > UndergroundMotion.Depth + 1 &&
                    UndergroundMotion.HorizontalDistance(position, point) <= .1f)
                { surface = new(position.X, point.Y + .1f, position.Z); return true; }
            }
            catch (Exception ex) { Services.Log.Warning(ex, "DR 上下地面查询失败，尝试备用查询"); }
        }
        return surfaceProbe.TrySurface(position, RaycastGround, out surface);
    }
    private bool RaycastGround(Vector3 origin, float distance, out Vector3 point)
    {
        if (Ready && groundPosition != null)
        {
            try
            {
                object?[] args = [origin, null, distance, 0f, raycastOptions];
                if (groundPosition.Invoke(null, args) is true && args[1] is Vector3 ground)
                { point = ground; return true; }
            }
            catch (Exception ex) { Services.Log.Warning(ex, "DR 向下地面查询失败，尝试游戏查询"); }
        }
        // Keep a best-effort fallback when DR is unavailable during cleanup.
        var found = BGCollisionModule.RaycastMaterialFilter(origin, -Vector3.UnitY, out var hit, distance);
        point = hit.Point;
        return found;
    }

    public bool TryLandingSurface(Vector3 position, out LandingSurface surface)
    {
        surface = default;
        if (!Ready || groundHit == null) return false;
        // Nearby recovery needs a floor viewed from above, not an arbitrary
        // nearest hit from below. Keep the full normal for slope validation.
        object?[] args = [position, null, 4f, 2f, raycastOptions];
        if (groundHit.Invoke(null, args) is not true ||
            rayHitPoint!.GetValue(args[1]) is not Vector3 point ||
            rayHitNormal!.GetValue(args[1]) is not Vector3 normal) return false;
        surface = new(point, normal);
        return true;
    }

    public bool LandingPathClear(Vector3 from, Vector3 to)
    {
        if (!Ready || lineOfSight == null) return false;
        bool Clear(Vector3 start, Vector3 end) =>
            lineOfSight.Invoke(null, [start, end, raycastOptions]) is true;
        // Check room to stand and both lower/upper body paths; surface rays
        // alone do not establish that a nearby point can be approached.
        return Clear(to + Vector3.UnitY * .35f, to + Vector3.UnitY * 1.8f) &&
               Clear(from + Vector3.UnitY * .6f, to + Vector3.UnitY * .6f) &&
               Clear(from + Vector3.UnitY * 1.5f, to + Vector3.UnitY * 1.5f);
    }

    public void Move(Vector3 position)
    {
        if (!leased || !Ready || !SameCharacter) throw new InvalidOperationException("移动上下文已改变");
        if (!float.IsFinite(position.LengthSquared())) throw new ArgumentException("移动坐标无效");
        // Match DR's TPSmooth: suppress auto-forward, change the local
        // position and send its own instance-position packet. DR's packet
        // sender tags its packets so its normal pre-send filter is bypassed.
        var state = Marshal.ReadInt32(controller, stateOffset);
        if (((state >> 8) & 255) == 3) Marshal.WriteInt32(controller, stateOffset, (state & ~0xFF00) | 0x100);
        SetPosition(position);
        SyncPosition(position);
    }
    private static void SetPosition(Vector3 position)
    {
        var player = Services.Objects.LocalPlayer;
        if (player != null) ((NativeObject*)player.Address)->SetPosition(position.X, position.Y, position.Z);
    }
    public void PlaceOnGround(Vector3 position)
    {
        var seconds = Frame.Seconds;
        if (leased || registered || !Ready || !SameCharacter || !Available || Mounted ||
            collision?.IsEnabled == true || !float.IsFinite(seconds) || seconds <= 0 ||
            Services.Objects.LocalPlayer is not { IsDead: false, IsCasting: false } ||
            Services.Condition[ConditionFlag.InCombat] ||
            !float.IsFinite(position.LengthSquared()) || UndergroundMotion.HorizontalDistance(Position, position) >
                UndergroundMotion.FootSpeed * Math.Min(seconds, UndergroundMotion.MaxFrameSeconds) + .001f ||
            Math.Abs(Position.Y - position.Y) > 3)
            throw new InvalidOperationException("当前状态不允许落地校正");
        if (placePlayer == null) throw new MissingMethodException("DR.TPPlayerAddress");
        var address = ReadController();
        if (address == 0 || Marshal.ReadByte(address, lockOffset) != 0)
            throw new InvalidOperationException("移动控制尚未释放，不能落地校正");
        // Keep DR's existing movement-state handling. TPPlayerAddress also
        // updates the fly-controller position when a flight flag lingers;
        // writing only GameObject.Position would leave that cache untouched.
        var state = Marshal.ReadInt32(address, stateOffset);
        if (((state >> 8) & 255) == 3) Marshal.WriteInt32(address, stateOffset, (state & ~0xFF00) | 0x100);
        if (placePlayer.Invoke(movement, [position]) is not true)
            throw new InvalidOperationException("DR 未接受落地位置校正");
        SyncPosition(position);
    }
    private void SyncPosition(Vector3 position)
    {
        var rotation = Services.Objects.LocalPlayer?.Rotation ?? 0;
        var moveType = getMoveType!.Invoke(movement, [normalMove]);
        var packet = packetConstructor!.Invoke([rotation, position, moveType]);
        send!.Invoke(packet, null);
    }
    public bool OpenTreasure(uint entityId, Vector3 chestPosition)
    {
        if (!leased || !TreasureReady || !SameCharacter || !Available ||
            treasurePacketConstructor == null || sendTreasure == null ||
            Services.Objects.LocalPlayer is not { IsDead: false, IsCasting: false } ||
            Services.Condition[ConditionFlag.InCombat]) return false;
        var origin = Position;
        if (Math.Abs(origin.Y - UndergroundMotion.Depth) > .1f ||
            UndergroundMotion.HorizontalDistance(origin, chestPosition) > .001f) return false;
        // DR sends a position / open / position sequence. We already moved all
        // the way to the coffer's X/Z at the normal frame speed: both position
        // packets use the current position, adding no horizontal teleport.
        SyncPosition(origin);
        try { sendTreasure.Invoke(treasurePacketConstructor.Invoke([(ulong)entityId]), null); }
        finally { SyncPosition(origin); }
        return true;
    }
    private void FilterPacket(ref bool prevented, int opcode, ref nint packet, ref bool prioritize)
    {
        if (leased && opcode == positionOpcode) prevented = true;
    }
    private nint CollisionDetour(nint instance, Vector3* expected, nint state, Vector3* current, nint flags, ushort moveType)
    {
        // Same collision bypass as DR's treasure module, limited to the lease.
        if (leased) return 0;
        return collision!.Original(instance, expected, state, current, flags, moveType);
    }
    public void Release(Vector3? recoverySurface)
    {
        if (!leased && !registered) return;
        try
        {
            if (leased && SameCharacter && recoverySurface is { } surface &&
                Services.Objects.LocalPlayer is { IsDead: false } &&
                UndergroundMotion.HorizontalDistance(Position, surface) <= .1f)
            {
                var ground = new Vector3(Position.X, surface.Y, Position.Z);
                SetPosition(ground);
                try { if (Ready) SyncPosition(ground); }
                catch (Exception ex) { Services.Log.Warning(ex, "恢复地面同步失败，将恢复游戏自身的位置同步"); }
            }
            else if (leased && CanRestore && Position.Y <= UndergroundMotion.Depth + 1)
            {
                Services.Log.Warning("停止时未能定位当前位置的地面，保持坐标并释放控制。{Reason}", SurfaceError ?? "无可用地面");
                Services.Chat.Print("[AutoCarrot] 未能返回地面，已释放移动控制；可使用岛内返回。");
            }
        }
        finally
        {
            leased = false;
            try { collision?.Disable(); }
            finally
            {
                try
                {
                    if (controller != 0 && ReadController() == controller)
                        Marshal.WriteByte(controller, lockOffset, originalInputLock);
                }
                finally { controller = 0; UnregisterFilter(); }
            }
        }
    }
    private void UnregisterFilter()
    {
        if (!registered) return;
        registered = false;
        try
        {
            var array = Array.CreateInstance(filterType!, 1); array.SetValue(packetFilter, 0);
            unregister!.Invoke(packets, [array]);
        }
        catch (Exception ex) { Services.Log.Warning(ex, "释放 DR 位置同步回调失败；回调现已停用"); }
    }
    public void Dispose()
    {
        if (disposed) return;
        try { Release(null); }
        finally { disposed = true; prepared = false; collision?.Dispose(); collision = null; }
    }
}
