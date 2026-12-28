using System.Numerics;
using AutoCarrot.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeTreasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;
using TreasureSheet = Lumina.Excel.Sheets.Treasure;

namespace AutoCarrot.Game;

internal sealed unsafe class TreasureGameAccess : ITreasureActions, IDisposable
{
    private readonly DailyRoutinesMovement movement;
    private readonly Dictionary<uint, CofferKind?> kinds = [];
    private readonly TreasureSightText textParser;
    private readonly uint sightAction;
    private readonly byte sightLevel;
    private long revision, surveyUntil;
    private ulong surveyCharacter;
    private uint surveyTerritory;
    private TreasureCount? count;
    private string? previousWideText;
    private bool sawHidden, wideTextFailed;

    public TreasureGameAccess(DailyRoutinesMovement movement)
    {
        this.movement = movement;
        var freelancer = Services.Data.GetExcelSheet<MKDSupportJob>().GetRow(0);
        sightAction = freelancer.Actions[1].Action.RowId;
        sightLevel = freelancer.Actions[1].LevelUnlock;
        if (sightAction == 0 || sightLevel == 0) throw new InvalidOperationException("无法读取自由人的探宝技能");
        var messages = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.LogMessage>();
        textParser = new(messages.GetRow(10965).Text.ToMacroString(), messages.GetRow(10966).Text.ToMacroString());
        Services.Chat.LogMessage += OnLogMessage;
        Services.Addons.RegisterListener(AddonEvent.PostDraw, "_WideText", OnWideText);
    }
    public TreasureSnapshot Read(WorldSnapshot world, bool scanCoffers)
    {
        if (!world.LoggedIn || !Ids.IsIsland(world.Territory) || world.BetweenAreas)
        { surveyUntil = 0; count = null; return new() { World = world, SurveyRevision = revision }; }
        var state = PublicContentOccultCrescent.GetState();
        var actions = ActionManager.Instance();
        return new()
        {
            World = world, JobReady = state != null, Job = state == null ? byte.MaxValue : state->CurrentSupportJob,
            SamuraiUnlocked = state != null && state->SupportJobLevels[Ids.SupportSamurai] > 0,
            SightUnlocked = state != null && state->SupportJobLevels[0] >= sightLevel,
            SightReady = state != null && state->CurrentSupportJob == 0 && actions != null && actions->GetActionStatus(ActionType.Action, sightAction) == 0,
            SurveyRevision = revision, Count = surveyCharacter == world.CharacterId && surveyTerritory == world.Territory ? count : null,
            Coffers = scanCoffers ? ReadCoffers() : []
        };
    }
    private CofferKind? Kind(uint dataId)
    {
        if (kinds.TryGetValue(dataId, out var kind)) return kind;
        if (Services.Data.GetExcelSheet<TreasureSheet>().TryGetRow(dataId, out var row))
            kind = row.SGB.RowId switch { 1596 => CofferKind.Bronze, 1597 => CofferKind.Silver, _ => null };
        kinds[dataId] = kind;
        return kind;
    }
    private IReadOnlyList<LiveCoffer> ReadCoffers()
    {
        var result = new Dictionary<uint, LiveCoffer>();
        void Add(GameObject* obj)
        {
            if (obj == null || obj->ObjectKind != ObjectKind.Treasure || obj->EntityId is 0 or 0xE0000000 ||
                Kind(obj->BaseId) is not { } kind) return;
            var chest = (NativeTreasure*)obj;
            var position = (Vector3)chest->Position;
            if (!float.IsFinite(position.LengthSquared())) return;
            var opened = (chest->Flags & (NativeTreasure.TreasureFlags.Opened | NativeTreasure.TreasureFlags.FadedOut)) != 0 ||
                chest->State is NativeTreasure.TreasureState.Opened or NativeTreasure.TreasureState.FadingOut or NativeTreasure.TreasureState.FadedOut;
            result[chest->EntityId] = new(chest->EntityId, chest->BaseId, position, kind, opened);
        }
        // DR enumerates EventObjectManager directly; underground rendering can
        // cull these objects, so IsReadyToDraw is not a visibility prerequisite.
        var manager = EventObjectManager.Instance();
        if (manager != null)
            foreach (var entry in manager->EventObjects) Add(entry.Value);
        foreach (var obj in Services.Objects)
            if (obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure && obj.IsValid())
                Add((GameObject*)obj.Address);
        return result.Values.ToArray();
    }
    private static bool CanAct() => Services.ClientState.IsLoggedIn && Ids.IsIsland(Services.ClientState.TerritoryType) &&
        Services.Objects.LocalPlayer is { IsDead: false, IsCasting: false } &&
        !Services.Condition[ConditionFlag.InCombat] && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];
    public bool ChangeToFreelancer()
    {
        if (!CanAct() || Services.Condition[ConditionFlag.Mounted]) return false;
        var state = PublicContentOccultCrescent.GetState();
        var agent = AgentMKDSupportJobList.Instance();
        if (state == null || agent == null) return false;
        if (state->CurrentSupportJob != 0) agent->ChangeSupportJob(0);
        return true;
    }
    public bool ChangeToSamurai()
    {
        if (!CanAct() || Services.Condition[ConditionFlag.Mounted]) return false;
        var state = PublicContentOccultCrescent.GetState();
        var agent = AgentMKDSupportJobList.Instance();
        if (state == null || agent == null || state->SupportJobLevels[Ids.SupportSamurai] == 0) return false;
        if (state->CurrentSupportJob != Ids.SupportSamurai) agent->ChangeSupportJob(Ids.SupportSamurai);
        return true;
    }
    public bool UseSight()
    {
        var actions = ActionManager.Instance();
        var state = PublicContentOccultCrescent.GetState();
        if (!CanAct() || Services.Condition[ConditionFlag.Mounted] || actions == null || state == null ||
            state->CurrentSupportJob != 0 || state->SupportJobLevels[0] < sightLevel ||
            actions->GetActionStatus(ActionType.Action, sightAction) != 0) return false;
        previousWideText = WideText((AtkUnitBase*)Services.GameGui.GetAddonByName("_WideText").Address);
        sawHidden = previousWideText == null;
        wideTextFailed = false;
        surveyCharacter = Services.PlayerState.ContentId; surveyTerritory = Services.ClientState.TerritoryType;
        surveyUntil = Environment.TickCount64 + 15_000;
        return actions->UseAction(ActionType.Action, sightAction);
    }
    public bool OpenCoffer(uint entityId)
    {
        if (!CanAct() || !movement.HasLease) return false;
        // Re-resolve immediately, validating kind and state. Never keep pointers
        // across frames or mistake the carrot EventObj for a Treasure structure.
        var live = ReadCoffers().FirstOrDefault(c => c.EntityId == entityId && !c.Opened);
        return live != null && movement.OpenTreasure(entityId, live.Position);
    }
    private bool AwaitingSurvey => surveyUntil >= Environment.TickCount64 && surveyUntil != 0 &&
        Services.ClientState.IsLoggedIn && Services.ClientState.TerritoryType == surveyTerritory && Ids.IsIsland(surveyTerritory) &&
        Services.PlayerState.ContentId == surveyCharacter && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];
    private void OnLogMessage(ILogMessage message)
    {
        if (!AwaitingSurvey) return;
        if (message.LogMessageId == 10966) Apply(new(0, 0));
        else if (message.LogMessageId == 10965 && message.TryGetIntParameter(0, out var silver) &&
            message.TryGetIntParameter(1, out var bronze)) Apply(new(silver, bronze));
    }
    private void OnWideText(AddonEvent type, AddonArgs args)
    {
        if (!AwaitingSurvey || wideTextFailed) return;
        try
        {
            var text = WideText((AtkUnitBase*)args.Addon.Address);
            if (text == null) { sawHidden = true; return; }
            if (!sawHidden && text == previousWideText) return; // An old visible toast is not this cast's receipt.
            if (textParser.Parse(text) is { } result) Apply(result);
        }
        catch (Exception ex) { Services.Log.Warning(ex, "探宝提示读取失败，继续等待游戏日志回执"); wideTextFailed = true; }
    }
    private static string? WideText(AtkUnitBase* addon)
    {
        if (addon == null || !addon->IsVisible) return null;
        var node = addon->GetNodeById(3);
        var text = node == null ? null : node->GetAsAtkTextNode();
        return text == null ? null : new Lumina.Text.ReadOnly.ReadOnlySeString(text->NodeText.AsSpan().ToArray()).ToString();
    }
    private void Apply(TreasureCount result)
    {
        if (!result.Valid) return;
        count = result; revision++; surveyUntil = 0;
    }
    public void Dispose()
    {
        surveyUntil = 0;
        Services.Chat.LogMessage -= OnLogMessage;
        Services.Addons.UnregisterListener(AddonEvent.PostDraw, "_WideText", OnWideText);
    }
}
