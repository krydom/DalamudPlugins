using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace AutoCarrot.Game;

// Metadata only: resolving the bridge must not initialize another plugin's
// services, load a second native runtime, or invoke a controller pointer.
internal sealed record DrControllerBinding(MethodInfo Instance, int InputLockOffset, int StateOffset)
{
    public static DrControllerBinding Resolve(Assembly omen)
    {
        var controlType = omen.GetType("OmenTools.Interop.Game.Models.Native.PlayerController");
        if (controlType == null)
        {
            // DR 2.2.3 moved these structs out of OmenTools. Use only the
            // expansion already loaded by this exact DR load context.
            var context = AssemblyLoadContext.GetLoadContext(omen);
            var expansion = context?.Assemblies.FirstOrDefault(a => a.GetName().Name == "FFXIVClientStructs.Expansion");
            controlType = expansion?.GetType("FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.PlayerController")
                ?? throw new TypeLoadException("找不到 DR 已加载的移动控制类型（PlayerController / FFXIVClientStructs.Expansion）");
        }
        var walk = controlType.GetField("MoveControllerWalk") ?? throw new MissingFieldException(controlType.FullName, "MoveControllerWalk");
        var input = walk.FieldType.GetField("IsMovementInputLocked") ?? throw new MissingFieldException(walk.FieldType.FullName, "IsMovementInputLocked");
        var state = controlType.GetField("ControlStateBitmask") ?? throw new MissingFieldException(controlType.FullName, "ControlStateBitmask");
        var instance = controlType.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
            ?? throw new MissingMethodException(controlType.FullName, "Instance");
        if (!controlType.IsExplicitLayout || !walk.FieldType.IsExplicitLayout ||
            input.FieldType != typeof(bool) || state.FieldType != typeof(uint) ||
            instance.ReturnType != controlType.MakePointerType())
            throw new InvalidOperationException("DR 移动控制结构或指针接口与已核对的国服布局不匹配");
        var lockOffset = checked((int)Marshal.OffsetOf(controlType, walk.Name) + (int)Marshal.OffsetOf(walk.FieldType, input.Name));
        var stateOffset = (int)Marshal.OffsetOf(controlType, state.Name);
        if (lockOffset != 0x134 || stateOffset != 0x580)
            throw new InvalidOperationException($"DR 移动控制结构与已核对的国服布局不匹配（输入 0x{lockOffset:X}，状态 0x{stateOffset:X}）");
        return new(instance, lockOffset, stateOffset);
    }
}
