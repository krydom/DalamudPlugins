using System.Numerics;
using AutoCarrot.Core;
using Dalamud.Bindings.ImGui;

namespace AutoCarrot.UI;

internal sealed class MainWindow(Plugin plugin)
{
    public bool IsOpen;
    private HuntEngine Engine => plugin.Engine;
    private string TreasureSurvey => plugin.Treasures.Survey?.ToString() ??
        (plugin.Treasures.Phase is TreasurePhase.Preparing or TreasurePhase.Surveying ? "等待本次结果" : "未检查数量");
    public void Draw()
    {
        if (!IsOpen)
        {
            if (plugin.Config.ShowOverlay && plugin.Running) DrawOverlay();
            return;
        }
        ImGui.SetNextWindowSize(new(680, 540), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("AutoCarrot · 新月岛寻宝###AutoCarrot", ref IsOpen)) { ImGui.End(); return; }
        ImGui.TextDisabled("v1.3.11 · 南岛寻宝 / 北岛联动");
        ImGui.TextColored(plugin.Running ? new(1, .8f, .3f, 1) : new Vector4(.5f, 1, .7f, 1), plugin.Status);
        var s = plugin.Snapshot;
        if (plugin.ShowingTreasures)
            ImGui.TextUnformatted($"探宝：{TreasureSurvey}    已开：银 {plugin.Treasures.OpenedSilver} / 铜 {plugin.Treasures.OpenedBronze}");
        else ImGui.TextUnformatted($"好运胡萝卜：{(s.InventoryReady ? s.Carrots.ToString() : "未加载")}    已使用：{Engine.Used}    已开箱：{Engine.Opened}    已巡查：{Engine.Rounds} 轮");
        ImGui.TextWrapped($"移动：{plugin.MovementDescription}");
        if (plugin.ShowingTreasures)
            ImGui.TextUnformatted($"已巡查：{plugin.Treasures.RouteIndex}/{plugin.Treasures.Route.Count} 个点    开箱未确认：{plugin.Treasures.Skipped}");
        else ImGui.TextUnformatted($"接口：{(plugin.NavReady ? "就绪" : "待就绪")}    点位：{Math.Min(Engine.RouteIndex + 1, Engine.RouteCount)}/{Engine.RouteCount}    异常跳过：{Engine.Skipped}");
        Controls();
        ImGui.Separator();
        if (ImGui.BeginTabBar("CarrotTabs"))
        {
            if (ImGui.BeginTabItem("银铜箱跑刀")) { Treasures(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("设置")) { Settings(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("巡查路线")) { Route(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("运行记录"))
            {
                if (ImGui.Button("复制记录")) ImGui.SetClipboardText(string.Join(Environment.NewLine, plugin.History));
                ImGui.BeginChild("Log", new Vector2(0, 0), true);
                foreach (var line in plugin.History) ImGui.TextWrapped(line);
                ImGui.EndChild(); ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.End();
    }
    private void Controls()
    {
        ImGui.BeginDisabled(plugin.Running);
        if (ImGui.Button("开始南岛跑刀")) plugin.StartTreasures(TreasureStartMode.DirectPatrol);
        ImGui.SameLine();
        if (ImGui.Button("开始：用完背包胡萝卜")) plugin.Start();
        ImGui.EndDisabled(); ImGui.SameLine();
        ImGui.BeginDisabled(!plugin.Running);
        ImGui.BeginDisabled(plugin.EntryRunning);
        if (ImGui.Button(plugin.Paused ? "继续" : "暂停")) plugin.SetPaused(!plugin.Paused);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("停止")) plugin.Stop();
        ImGui.EndDisabled();
    }
    private void Treasures()
    {
        var engine = plugin.Treasures;
        ImGui.TextWrapped(engine.Status);
        ImGui.TextWrapped("点击面板上方「开始南岛跑刀」即可直接出发，无需切换自由人或检查满箱；按设置自动上坐骑，沿南岛路线巡查开箱，完成后亚返回。");
        ImGui.TextWrapped("启用入场检查后，每次进入南征之章会自动下坐骑、切换自由人并使用探宝技能。读到数量后先切回辅助武士，确认成功再继续。银箱达到 8 个或铜箱达到 30 个，就开始 DR 遁地跑刀。");
        var enabled = plugin.Config.CheckTreasuresOnEntry;
        if (ImGui.Checkbox("每次进南岛自动检查宝箱", ref enabled))
        { plugin.Config.CheckTreasuresOnEntry = enabled; plugin.Save(); }
        ImGui.BeginDisabled(plugin.Running);
        if (ImGui.Button("现在检查，满箱后跑刀")) plugin.StartTreasures();
        ImGui.EndDisabled();
        ImGui.TextUnformatted($"本次探宝：{TreasureSurvey}");
        ImGui.TextUnformatted($"已确认开启：银 {engine.OpenedSilver} / 铜 {engine.OpenedBronze}；未确认：{engine.Skipped}");
        ImGui.TextUnformatted($"已巡查：{engine.RouteIndex}/{engine.Route.Count} 个点");
        ImGui.Spacing();
        ImGui.TextWrapped($"南岛共 68 个候选点（8 个银箱点、60 个铜箱点）。完整 TSP 闭合路线约 {TreasureRoute.CycleLength(plugin.TreasurePoints):F0} 米；按当前位置选择接入位置和方向，巡查一遍后亚返回。");
        ImGui.TextWrapped("空点直接前往下一点；骑乘在地下开箱。满箱检查需解锁自由人的探宝技能和辅助武士；两类都未满也会切回辅助武士。开启撒娇罐时同步启用检查；北岛检查后同样先切回辅助武士，满箱则传送腐坏的街道前跑 DR 外环，再传送妖火渔村跑内环，完成后恢复撒娇罐。联动期间可以停止。");
        ImGui.TextWrapped("已在岛内加载插件时可手动开始；热重载不会自动重复跑刀。胡萝卜与银铜箱任务同时只运行一个。");
        ImGui.TextDisabled("命令：/autocarrot treasure");
    }
    private void Settings()
    {
        ImGui.TextWrapped("从最近的启用点开始，空点立即前往下一个。发现地面胡萝卜后靠近、下坐骑、使用好运胡萝卜并打开兔子宝箱；最后一根开箱完成后自动亚返回。");
        ImGui.Spacing();
        ImGui.BeginDisabled(plugin.Running);
        var o = plugin.Config.Options;
        var underground = o.PreferUnderground;
        if (ImGui.Checkbox("优先使用 DR 遁地跑刀", ref underground)) { o.PreferUnderground = underground; plugin.Save(); }
        ImGui.TextWrapped("地下巡查需启用 Daily Routines，接口不可用时使用 vnavmesh 地面寻路。发现 15 号点的胡萝卜时，原地施放亚返回，经营地魔路传送到最近的可用站点，再上坐骑用 vnavmesh 跑到胡萝卜旁。");
        ImGui.TextWrapped("遁地速度与 DR 一致：骑乘 24、步行 12；卡顿后不补移。");
        var mount = o.AutoMount;
        if (ImGui.Checkbox("长距离移动自动上坐骑", ref mount)) { o.AutoMount = mount; plugin.Save(); }
        var mountId = (int)Math.Min(o.MountId, int.MaxValue);
        ImGui.SetNextItemWidth(150);
        if (ImGui.InputInt("坐骑 ID（0 = 随机坐骑）", ref mountId)) { o.MountId = (uint)Math.Max(0, mountId); plugin.Save(); }
        var settle = o.CarrotGroundWaitMilliseconds;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderInt("使用胡萝卜前额外等待（毫秒）", ref settle, 0, 5000))
        { o.CarrotGroundWaitMilliseconds = settle; plugin.Save(); }
        ImGui.TextWrapped("默认 0：下坐骑、落地站稳且道具可用后立即使用。设为非零时额外等待指定时间，再次移动会重新计时。游戏自身的后摇和读条仍需结束。");
        var wait = o.RespawnWaitSeconds;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderInt("每轮等待秒数（0 = 连续巡查）", ref wait, 0, 300)) { o.RespawnWaitSeconds = wait; plugin.Save(); }
        var stuck = o.StuckSeconds;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderInt("卡路判定秒数", ref stuck, 10, 90)) { o.StuckSeconds = stuck; plugin.Save(); }
        var timeout = o.TravelTimeoutSeconds;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderInt("单点寻路超时秒数", ref timeout, 30, 600)) { o.TravelTimeoutSeconds = timeout; plugin.Save(); }
        ImGui.EndDisabled();
        var overlay = plugin.Config.ShowOverlay;
        if (ImGui.Checkbox("运行时显示快捷悬浮窗", ref overlay)) { plugin.Config.ShowOverlay = overlay; plugin.Save(); }
        ImGui.Spacing();
        ImGui.TextWrapped("战斗中暂停，脱战后继续；倒地、离岛或断线后停止。点位未刷新时会继续巡查；已扣道具但找不到宝箱时会停在原地并记录原因。");
        ImGui.TextWrapped("开始前关闭 Daily Routines、BOCCHI 等插件中的同类自动寻宝/自动移动任务，避免争用导航和宝箱交互。");
        ImGui.TextDisabled("命令：/autocarrot start | pause | resume | stop | status");
    }
    private void Route()
    {
        ImGui.TextWrapped("内置 25 个南征胡萝卜候选位置，完整路线已预先求解，水平闭合距离约 8113 米。从最近的启用点接入，再按固定顺序循环；运行时下表显示实际巡查顺序。");
        ImGui.TextWrapped("禁用部分点位后会在开始时重新优化顺序，子路线不保证最短。发现胡萝卜时前往处理，开箱后接回当前进度。地面模式仍由导航网格绕行。");
        if (Engine.Running) ImGui.TextUnformatted($"本次路线：{Engine.RouteCount} 个点，闭合水平约 {Engine.RouteLength:F1} 米");
        var displayedPoints = Engine.Running ? Engine.PatrolRoute : plugin.Points;
        ImGui.BeginDisabled(Engine.Running);
        if (ImGui.Button("启用全部点位")) { plugin.Config.DisabledPoints.Clear(); plugin.Save(); }
        if (ImGui.BeginTable("RouteTable", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, new(0, 310)))
        {
            ImGui.TableSetupColumn("启用"); ImGui.TableSetupColumn("顺序 / ID"); ImGui.TableSetupColumn("地图 X / Y");
            ImGui.TableSetupColumn("高度"); ImGui.TableSetupColumn("附近怪物等级"); ImGui.TableHeadersRow();
            for (var i = 0; i < displayedPoints.Count; i++)
            {
                var p = displayedPoints[i];
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                var enabled = !plugin.Config.DisabledPoints.Contains(p.Id);
                if (ImGui.Checkbox($"##point{p.Id}", ref enabled))
                {
                    if (enabled) plugin.Config.DisabledPoints.Remove(p.Id); else plugin.Config.DisabledPoints.Add(p.Id);
                    plugin.Save();
                }
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{i + 1} / #{p.Id}");
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{ToMap(p.Position.X):F1}, {ToMap(p.Position.Z):F1}");
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{p.Position.Y:F1}");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Level.ToString());
            }
            ImGui.EndTable();
        }
        ImGui.EndDisabled();
        ImGui.TextDisabled("地图坐标按南征之章 100% 比例换算；等级为公开数据的区域参考值。");
    }
    private static float ToMap(float world) => (world + 1024f) * 41f / 2048f + 1f;
    private void DrawOverlay()
    {
        ImGui.SetNextWindowSize(new(360, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("AutoCarrot 寻宝", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped(plugin.Status);
            ImGui.TextUnformatted(plugin.Treasures.Running
                ? $"银 {plugin.Treasures.OpenedSilver} / 铜 {plugin.Treasures.OpenedBronze} · 巡查 {plugin.Treasures.RouteIndex}/{plugin.Treasures.Route.Count}"
                : $"剩余 {plugin.Snapshot.Carrots} 根 · 已开 {Engine.Opened} 箱");
            if (ImGui.Button("打开面板")) IsOpen = true;
            ImGui.SameLine();
            ImGui.BeginDisabled(plugin.EntryRunning);
            if (ImGui.Button(plugin.Paused ? "继续" : "暂停")) plugin.SetPaused(!plugin.Paused);
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("停止")) plugin.Stop();
        }
        ImGui.End();
    }
}
