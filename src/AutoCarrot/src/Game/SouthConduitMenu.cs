using System.Numerics;
using AutoCarrot.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AutoCarrot.Game;

internal sealed unsafe class SouthConduitMenu : ISouthConduitActions
{
    private readonly HashSet<string> sourceNames = new(new[] { 2006473u, 2014664u }
        .Select(id => Services.Data.GetExcelSheet<EObjName>().GetRow(id).Singular.ToString()), StringComparer.OrdinalIgnoreCase);

    private bool IsCampSource(IGameObject obj) => obj.ObjectKind == ObjectKind.EventObj &&
        obj.IsValid() && SouthConduit.Camp.Near(obj.Position, 25) &&
        (obj.BaseId is 2006473 or 2014664 || sourceNames.Contains(obj.Name.TextValue));

    public WorldObject? FindCampSource()
    {
        if (Services.ClientState.TerritoryType != Ids.Territory || Services.Objects.LocalPlayer is not { } player) return null;
        var source = Services.Objects.Where(o => o.IsTargetable && IsCampSource(o))
            .MinBy(o => Vector3.DistanceSquared(player.Position, o.Position));
        return source == null ? null : new(source.GameObjectId, source.BaseId, source.Position, true);
    }

    private static bool CanInteract() => Services.ClientState.TerritoryType == Ids.Territory &&
        Services.Objects.LocalPlayer is { IsDead: false, IsCasting: false } &&
        !Services.Condition[ConditionFlag.Mounted] && !Services.Condition[ConditionFlag.InCombat] &&
        !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

    public bool OpenCampSource(ulong id)
    {
        if (!CanInteract()) return false;
        var source = Services.Objects.FirstOrDefault(o => o.GameObjectId == id && o.IsTargetable && IsCampSource(o));
        var player = Services.Objects.LocalPlayer;
        var targets = TargetSystem.Instance();
        if (source == null || player == null || targets == null ||
            !AetheryteApproach.InRange(player.Position, source.Position)) return false;
        targets->InteractWithObject((NativeObject*)source.Address, false);
        return true;
    }

    public SouthConduit? SelectNearest(WorldObject source, Vector3 target)
    {
        if (!CanInteract() || !SouthConduit.Camp.Near(source.Position, 25) ||
            Services.Objects.LocalPlayer is not { } player || !AetheryteApproach.InRange(player.Position, source.Position)) return null;
        var agent = AgentTelepotTown.Instance();
        if (agent == null || !agent->IsAgentActive() || !agent->IsAddonReady() || agent->Data == null) return null;
        var data = agent->Data;
        var rows = data->Entries;
        var count = data->AetheryteCount;
        if (count == 0) return null;
        if (count > rows.Length) throw new InvalidOperationException("营地魔路目的地列表无效");
        var available = new Dictionary<ushort, byte>();
        for (byte i = 0; i < count; i++)
        {
            ref var row = ref rows[i];
            if (row.IsLocked || row.IsUnusable || row.IsCurrent || i == data->CurrentAetheryte) continue;
            if (row.PlaceNameId != 0) available.TryAdd(row.PlaceNameId, i);
            if (row.PlaceNameId2 != 0) available.TryAdd(row.PlaceNameId2, i);
        }
        var destination = SouthConduit.NearestAvailable(target, available) ??
            throw new InvalidOperationException($"营地魔路菜单中没有可用的南岛目的地（共 {count} 项，可选地名 ID：{string.Join(", ", available.Keys)}）");
        agent->TeleportToAetheryte(available[destination.PlaceNameId]);
        return destination;
    }
}
