using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket.Game;

/// <summary>Block early confirmation callbacks only for new sale windows owned by AutoMarket.</summary>
internal sealed unsafe class NativeSaleGuard : IDisposable
{
    private readonly Func<bool> blockConfirmation;
    private Hook<AtkUnitBase.Delegates.FireCallback>? callback;
    private Hook<AtkUnitBase.Delegates.FireCallbackInt>? callbackInt;
    public bool Available => callback is { IsEnabled: true } && callbackInt is { IsEnabled: true };

    public NativeSaleGuard(Func<bool> blockConfirmation)
    {
        this.blockConfirmation = blockConfirmation;
        try
        {
            if (AtkUnitBase.Addresses.FireCallback.Value == 0 || AtkUnitBase.Addresses.FireCallbackInt.Value == 0)
                throw new InvalidOperationException("上架确认保护的原生地址不可用");
            callback = Services.Interop.HookFromAddress<AtkUnitBase.Delegates.FireCallback>(AtkUnitBase.Addresses.FireCallback.Value, OnCallback);
            callbackInt = Services.Interop.HookFromAddress<AtkUnitBase.Delegates.FireCallbackInt>(AtkUnitBase.Addresses.FireCallbackInt.Value, OnCallbackInt);
            callback.Enable(); callbackInt.Enable();
        }
        catch (Exception e)
        {
            Dispose();
            Services.Log.Error(e, "AutoMarket sale confirmation guard unavailable");
        }
    }

    private bool ShouldBlock(AtkUnitBase* addon)
    {
        if (addon == null || addon != GameAccess.Addon("RetainerSell")) return false;
        try { return blockConfirmation(); }
        catch (Exception e)
        {
            Services.Log.Error(e, "AutoMarket blocked sale because confirmation validation failed");
            return true;
        }
    }

    private bool OnCallback(AtkUnitBase* addon, uint count, AtkValue* values, bool updateState)
    {
        if (NativeSaleDialog.IsConfirmation(count, values) && ShouldBlock(addon)) return false;
        return callback!.Original(addon, count, values, updateState);
    }

    private bool OnCallbackInt(AtkUnitBase* addon, int value) =>
        value == 0 && ShouldBlock(addon) ? false : callbackInt!.Original(addon, value);

    public void Dispose()
    {
        callbackInt?.Dispose(); callbackInt = null;
        callback?.Dispose(); callback = null;
    }
}
