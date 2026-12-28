using System.Numerics;
using World = AutoBeastmaster.Core.World;
using AutoBeastmaster.Core;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using Flag = Dalamud.Game.ClientState.Conditions.ConditionFlag;
using FateState = Dalamud.Game.ClientState.Fates.FateState;
using Native = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using JobAction = Lumina.Excel.Sheets.Action;
using Event = AutoBeastmaster.Core.Event;
using Control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;

namespace AutoBeastmaster.Game;

// All live reads and commands execute on Framework.Update. Retain only value
// snapshots across ticks, never an object-table wrapper or client pointer.
internal sealed unsafe class Client
{
    private long travelCheck, bookCheck, bagCheck, mountedAt;
    private ulong owner, known, jars, canTrade;
    private int low, high;
    private uint area;
    private Crystal[] destinations = [];
    private static bool Empty(ulong id) => id is 0 or 0xE0000000;
    private static bool Flagged(Flag f) => S.Flags[f];
    public static bool Loading => Flagged(Flag.BetweenAreas) || Flagged(Flag.BetweenAreas51);
    private static bool Occupied => Flagged(Flag.Occupied) || Flagged(Flag.OccupiedInQuestEvent) ||
        Flagged(Flag.OccupiedInEvent) || Flagged(Flag.OccupiedInCutSceneEvent) || Flagged(Flag.WatchingCutscene) ||
        Flagged(Flag.WatchingCutscene78) || Flagged(Flag.TradeOpen) || Flagged(Flag.MountOrOrnamentTransition) ||
        Flagged(Flag.Mounting) || Flagged(Flag.Mounting71) || Flagged(Flag.OccupiedSummoningBell) ||
        Flagged(Flag.Occupied30) || Flagged(Flag.Occupied33) || Flagged(Flag.Occupied38) || Flagged(Flag.Occupied39);
    public static void Verify()
    {
        var job = S.Data.GetExcelSheet<ClassJob>().GetRow(43);
        if (job.Abbreviation.ToString() != "BST" && job.Name.ToString() != "驯兽师")
            throw new InvalidOperationException("国服职业数据未匹配");
        foreach (uint id in new[] { Skill.Smash, Skill.Bite, Skill.Split, Skill.Capture, 44881u })
            if (!S.Data.GetExcelSheet<JobAction>().TryGetRow(id, out var row) || row.ClassJob.RowId != 43 || row.IsPvP)
                throw new InvalidOperationException($"驯兽师技能表不匹配 · {id}");
        var pets = S.Data.GetExcelSheet<XBMPet>();
        var species = S.Data.GetExcelSheet<Pet>();
        foreach (var b in Catalog.Book)
        {
            if (!pets.TryGetRow((uint)b.Id, out var p) || !species.TryGetRow((uint)p.Unknown4, out var pet) ||
                pet.Name.ToString() != b.Name)
                throw new InvalidOperationException($"国服图鉴数据不匹配 · {b.Title}");
            if (b.Jar != 0 && S.Data.GetExcelSheet<Item>().GetRow(b.Jar).Name.ToString() != "科纳格壶：" + b.Name)
                throw new InvalidOperationException($"科纳格壶数据不匹配 · {b.Title}");
        }
    }
    public void RefreshBag() => bagCheck = bookCheck = 0;
    public World Read(bool active, ulong watchedTarget)
    {
        long now = Environment.TickCount64;
        if (Loading)
            return new()
            {
                Now = now,
                Loading = true
            };
        if (!S.Client.IsLoggedIn || !S.Player.IsLoaded || S.Objects.LocalPlayer is not { } pc)
            return new()
            {
                Now = now
            };
        uint zone = S.Client.TerritoryType;
        if (owner != S.Player.ContentId || area != zone)
        {
            owner = S.Player.ContentId;
            area = zone;
            known = jars = 0;
            bookCheck = bagCheck = travelCheck = 0;
        }
        var w = new World
        {
            Now = now,
            Owner = owner,
            Zone = zone,
            Job = S.Player.ClassJob.RowId,
            Level = S.Player.Level,
            Effective = S.Player.EffectiveLevel,
            Hp = pc.MaxHp == 0 ? 0 : (int)Math.Ceiling(100d * pc.CurrentHp / pc.MaxHp),
            Position = pc.Position,
            Blocked = S.Client.IsPvP || S.Client.IsGPosing || Flagged(Flag.LoggingOut) || Flagged(Flag.RidingPillion) ||
                Flagged(Flag.Diving) || Flagged(Flag.UsingChocoboTaxi) || Flagged(Flag.DutyRecorderPlayback),
            Duty = Flagged(Flag.BoundByDuty) || Flagged(Flag.BoundByDuty56) || Flagged(Flag.BoundByDuty95),
            Mounted = Flagged(Flag.Mounted),
            Flying = Flagged(Flag.InFlight),
            Busy = Occupied,
            Casting = pc.IsCasting || Flagged(Flag.Casting),
            Combat = Flagged(Flag.InCombat),
            Dead = pc.IsDead || Flagged(Flag.Unconscious),
            Selected = S.Targets.Target?.GameObjectId ?? 0,
        };
        if (w.Mounted)
            mountedAt = now;
        else if (w.Flying || (now - mountedAt < 2500 && (Flagged(Flag.Jumping) || Flagged(Flag.Jumping61))))
            w.Busy = true;
        if (w.Job != 43 || w.Blocked || w.Dead || w.Owner == 0)
            return w;
        var inv = InventoryManager.Instance();
        var ui = UIState.Instance();
        if (inv == null || ui == null)
            return w with
            {
                Busy = true
            };
        w = w with
        {
            Exp = S.Player.GetClassJobExperience(S.Player.ClassJob.Value),
            EmptySlots = (int)inv->GetEmptySlotsInBag(),
            Gil = inv->GetGil()
        };
        // A dead NPC is deliberately absent from the attackable list below.
        // Preserve its identity even if it dies during an animation lock.
        if (active && watchedTarget != 0 && S.Objects.SearchById(watchedTarget) is IBattleNpc watched &&
            watched.GameObjectId == watchedTarget && (watched.IsDead || (watched.MaxHp > 0 && watched.CurrentHp == 0)))
            w.DefeatedTarget = watchedTarget;
        ReadBook(w);
        if (now >= bagCheck)
        {
            jars = canTrade = 0;
            foreach (var b in Catalog.Book)
            {
                if (b.Jar > 0 && inv->GetInventoryItemCount(b.Jar) > 0)
                    jars |= b.Bit;
                if (b.Cost > 0 && S.Unlocks.IsQuestCompleted(S.Data.GetExcelSheet<Quest>().GetRow(b.Quest)))
                    canTrade |= b.Bit;
            }
            low = inv->GetInventoryItemCount(51734);
            high = inv->GetInventoryItemCount(51735);
            bagCheck = now + 1300;
        }
        w.OwnedJars = jars;
        w.CanTrade = canTrade;
        w.Low = low;
        w.High = high;
        if (w.Busy || w.Casting || !active)
            return w;
        if (w.Mounted && w.Flying && !w.Duty)
        {
            // This probes the player's actual position, not a proposed destination.
            w.AirProbeMissing = UIState.MemberFunctionPointers.GetIsAirDismountable == null;
            FFXIVClientStructs.FFXIV.Common.Math.Vector3 ground = default;
            if (!w.AirProbeMissing && ui->GetIsAirDismountable(&ground))
                w.AirGround = ground;
        }
        if (now >= travelCheck && !w.Duty)
        {
            destinations = S.Aetherytes.Where(c => c.Ward == 0 && c.SubIndex == 0 && c.AetheryteId > 0)
                .Select(c => new Crystal(c.TerritoryId, c.AetheryteId, c.GilCost)).ToArray();
            travelCheck = now + 5000;
        }
        w.Crystals = destinations;
        var ps = PlayerState.Instance();
        if (w.Mounted && !w.Duty && Control.MemberFunctionPointers.GetFlightAllowedStatus != null)
            w.CanFly = w.Flying || Control.GetFlightAllowedStatus() == Control.FlightAllowedStatus.CanFly;
        else if (!w.Duty && ps != null && S.Data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var territory))
        {
            var currents = territory.AetherCurrentCompFlgSet.RowId;
            w.CanFly = ps->CanFly || (currents > 0 && ps->IsAetherCurrentZoneComplete(currents));
        }
        var act = ActionManager.Instance();
        if (act != null && !w.Mounted && !w.Duty)
        {
            if (w.Combat && act->IsRecastTimerActive(ActionType.Action, Skill.Smash))
                w.GcdRemaining = act->GetRecastTime(ActionType.Action, Skill.Smash) -
                    act->GetRecastTimeElapsed(ActionType.Action, Skill.Smash);
            if (act->Combo.Timer > 0)
                w.Combo = act->Combo.Action;
            if (w.Combat && w.Combo is not (Skill.Smash or Skill.Bite))
            {
                if (w.Effective >= 12 && act->IsActionHighlighted(ActionType.Action, Skill.Split))
                    w.Combo = Skill.Bite;
                else if (w.Effective >= 2 && act->IsActionHighlighted(ActionType.Action, Skill.Bite))
                    w.Combo = Skill.Smash;
            }
        }
        if (!w.Duty)
            ReadFates(w);
        var pet = ui->Buddy.PetInfo.Pet;
        var chocobo = ui->Buddy.CompanionInfo.Companion;
        uint petId = pet != null && pet->CurrentHealth > 0 ? pet->EntityId : 0;
        uint buddyId = chocobo != null && chocobo->CurrentHealth > 0 ? chocobo->EntityId : 0;
        w.Pet = !Empty(petId);
        var gauges = JobGaugeManager.Instance();
        if (!w.Mounted && !w.Duty && gauges != null && gauges->ClassJobId == 43 && act != null)
        {
            var g = gauges->Beastmaster;
            w.ActiveHorn = g.ActiveBattlehorn;
            w.HornPets = act->BeastmasterPets.ToArray();
            w.Pet |= w.ActiveHorn is >= 1 and <= 3;
            bool attuned = false;
            foreach (var buff in pc.StatusList)
                if (buff.StatusId == 4601)
                {
                    attuned = true;
                    break;
                }
            w.Gauge = new(g.TPGauge, g.PetTPGauge, (int)g.CurrentAffinity, attuned,
                w.Effective >= 22 ? act->GetAdjustedActionId(Skill.BeastMode) : 0,
                w.Effective >= 18 ? act->GetAdjustedActionId(Skill.Release) : 0,
                g.MasteredInstinct, g.NaturalInstinct);
        }
        Span<uint> hate = stackalloc uint[32];
        int count = 0;
        if (w.Combat)
        {
            var list = ui->Hater.Haters;
            count = Math.Clamp(ui->Hater.HaterCount, 0, Math.Min(list.Length, hate.Length));
            for (int i = 0; i < count; i++)
                hate[i] = list[i].EntityId;
        }
        var bases = S.Data.GetExcelSheet<BNpcBase>();
        foreach (var obj in S.Objects)
        {
            if (obj is not IBattleNpc m || m.BattleNpcKind != BattleNpcSubKind.Combatant || m.IsDead || m.CurrentHp == 0 ||
                !m.IsTargetable || !Empty(m.OwnerId) || m.Level == 0 || m.MaxHp == 0 || m.Address == 0 || m.NameId == 541 ||
                Vector3.DistanceSquared(pc.Position, m.Position) > 110 * 110)
                continue;
            var native = (BattleChara*)m.Address;
            if (!ActionManager.CanUseActionOnTarget(Skill.Smash, (Native*)m.Address))
                continue;
            ushort fate = native->FateId;
            bool ordinary = fate == 0 && native->EventId.Id == 0 && m.BaseId != 19456 && bases.TryGetRow(m.BaseId, out var row) &&
                row.Rank == 0 && row.Special == 0;
            var tag = native->CombatTaggerId.ObjectId;
            var t = m.TargetObjectId;
            bool fighting = (m.StatusFlags & StatusFlags.InCombat) != 0;
            bool aggro = (!Empty(t) && (t == pc.GameObjectId || t == petId || t == buddyId)) ||
                (w.Combat && (hate[..count].Contains(m.EntityId) || tag == pc.EntityId));
            bool free = Empty(tag) && Empty(t) && !fighting && m.CurrentHp == m.MaxHp && native->EventId.Id == 0 &&
                (ordinary || (Catalog.Wild.TryGetValue((w.Zone, m.NameId), out var entry) && entry.Hunt));
            bool marked = false;
            if (fighting || aggro || w.Selected == m.GameObjectId)
                foreach (var status in m.StatusList)
                    if (status.StatusId == 4626 && status.SourceId == pc.EntityId)
                    {
                        marked = true;
                        break;
                    }
            bool close = Vector3.Distance(pc.Position, m.Position) < 16 + m.HitboxRadius;
            bool melee = close && ActionManager.GetActionInRangeOrLoS(Skill.Smash, (Native*)pc.Address, (Native*)m.Address) == 0;
            bool reach = close && ActionManager.GetActionInRangeOrLoS(Skill.Capture, (Native*)pc.Address, (Native*)m.Address) == 0;
            w.Enemies.Add(new(m.GameObjectId, m.NameId, m.Name.TextValue, m.Level, m.Position, m.HitboxRadius,
                m.CurrentHp, m.MaxHp, free, aggro, fighting, ordinary, fate, melee, reach, marked));
        }
        return w;
    }
    private void ReadBook(World w)
    {
        var manager = XBMManager.Instance();
        if (manager == null || manager->State != XBMManager.DataState.Received || manager->NumUnlockedPets is < 0 or > 50)
        {
            bookCheck = 0;
            return;
        }
        if (w.Now >= bookCheck || BitOperations.PopCount(known) != manager->NumUnlockedPets)
        {
            ulong next = 0;
            for (int n = 1; n <= 50; n++)
                if (manager->IsPetUnlocked((uint)n))
                    next |= 1UL << n;
            if (BitOperations.PopCount(next) != manager->NumUnlockedPets)
                return;
            known = next;
            bookCheck = w.Now + 2300;
        }
        w.BookReady = true;
        w.Known = known;
    }
    private static void ReadFates(World w)
    {
        var fm = FateManager.Instance();
        if (fm == null)
            return;
        if (fm->CurrentFate != null)
            w.Inside = fm->CurrentFate->FateId;
        w.Synced = fm->SyncedFateId;
        foreach (var f in S.Fates)
        {
            if (f.State != FateState.Running || f.Progress >= 100 || f.TimeRemaining <= 0 || f.Radius <= 0 || f.Level == 0 ||
                (f.TerritoryType.RowId != 0 && f.TerritoryType.RowId != w.Zone) ||
                !S.Data.GetExcelSheet<Fate>().TryGetRow(f.FateId, out var data))
                continue;
            var normal = data.Icon is 60721 or 60722 or 60724 && !data.SpecialFate && !data.AdventEvent && !data.MoonFaireEvent &&
                data.EventItem.RowId == 0 && data.ReqEventItem.RowId == 0 && data.TurnInEventItem.RowId == 0;
            w.Events.Add(new Event(f.FateId, f.Name.TextValue, f.Level, f.MaxLevel, (int)f.TimeRemaining, f.Progress,
                f.Position, f.Radius, data.Icon == 60722, normal && !Catalog.Special.ContainsKey(f.FateId)));
        }
    }
}
