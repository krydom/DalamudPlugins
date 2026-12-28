using System.Numerics;
using AutoRetainerCollect.Core;
using Dalamud.Bindings.ImGui;

namespace AutoRetainerCollect.UI;

internal sealed class MainWindow(Plugin plugin)
{
    public bool IsOpen;
    public void Draw()
    {
        if (plugin.Config.ShowOverlay && plugin.Frame.AtBell && !IsOpen) DrawOverlay();
        if (!IsOpen) return;
        ImGui.SetNextWindowSize(new(680, 490), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("自动收放雇员 · AutoRetainerCollect", ref IsOpen)) { ImGui.End(); return; }
        ImGui.TextDisabled($"v{Plugin.Version} · 领取探险奖励并重新派遣原任务");
        Status();
        Controls();
        ImGui.Separator();
        if (ImGui.BeginTabBar("CollectTabs"))
        {
            if (ImGui.BeginTabItem("雇员")) { Retainers(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("设置")) { Settings(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("运行记录")) { Log(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
        ImGui.End();
    }

    private void DrawOverlay()
    {
        ImGui.SetNextWindowSize(new(340, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("雇员收放", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
        {
            Status();
            Controls();
            if (ImGui.Button("查看雇员与设置")) IsOpen = true;
        }
        ImGui.End();
    }

    private void Status()
    {
        ImGui.PushStyleColor(ImGuiCol.Text, plugin.Engine.Suspended ? new Vector4(1, .65f, .3f, 1) :
            plugin.Engine.Busy ? new Vector4(.6f, .85f, 1, 1) : new Vector4(.55f, .9f, .65f, 1));
        ImGui.TextWrapped(plugin.Engine.Status);
        ImGui.PopStyleColor();
        var f = plugin.Frame;
        ImGui.TextUnformatted($"本轮已收放 {plugin.Engine.Completed} 名  ·  探险币 {(f.InventoryReady ? f.Ventures.ToString() : "—")}  ·  背包空格 {(f.InventoryReady ? f.FreeSlots.ToString() : "—")}");
    }

    private void Controls()
    {
        ImGui.BeginDisabled(plugin.Engine.Busy || !plugin.Frame.CanStart);
        if (ImGui.Button("收放一次")) plugin.Start();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("停止收放")) plugin.Stop();
        var auto = plugin.Config.Options.Automatic;
        if (ImGui.Checkbox("自动收放（停留在雇员列表时循环）", ref auto)) plugin.SetAutomatic(auto);
        if (auto && plugin.Engine.Suspended && ImGui.Button("恢复自动收放")) plugin.SetAutomatic(true);
    }

    private void Retainers()
    {
        var f = plugin.Frame;
        if (!f.RetainersReady)
        {
            ImGui.TextWrapped("请手动打开传唤铃，等待雇员列表加载。已有探险完成的雇员才会参与收放；首次派遣请在游戏中设置。");
            return;
        }
        ImGui.TextWrapped("勾选参与收放的雇员。每次都重复该雇员当前的探险任务。");
        if (!ImGui.BeginTable("Retainers", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn("参与", ImGuiTableColumnFlags.WidthFixed, 45);
        ImGui.TableSetupColumn("雇员", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("当前任务", ImGuiTableColumnFlags.WidthStretch, 1.6f);
        ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableHeadersRow();
        foreach (var r in f.Retainers)
        {
            ImGui.PushID(r.Id.ToString());
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            var enabled = !plugin.Config.Options.ExcludedRetainers.Contains(r.Id);
            ImGui.BeginDisabled(plugin.Engine.Busy);
            if (ImGui.Checkbox("##Enabled", ref enabled))
            {
                var selected = enabled;
                plugin.Request(() =>
                {
                    if (selected) plugin.Config.Options.ExcludedRetainers.Remove(r.Id);
                    else plugin.Config.Options.ExcludedRetainers.Add(r.Id);
                    plugin.Save();
                });
            }
            ImGui.EndDisabled();
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{r.Name} · {r.Level}");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(r.VentureName);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(RetainerStatus(r, f.ServerTime));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private static string RetainerStatus(RetainerInfo r, long now)
    {
        if (!r.Available) return "不可用";
        if (r.VentureId == 0) return "未派遣";
        if (r.CompleteAt <= 0) return "等待数据";
        if (r.IsComplete(now)) return "已完成";
        if (r.CompleteAt <= now) return "即将完成";
        var t = TimeSpan.FromSeconds(r.CompleteAt - now);
        return $"剩余 {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private void Settings()
    {
        ImGui.BeginDisabled(plugin.Engine.Busy);
        var delay = plugin.Config.Options.ActionDelayMs;
        if (ImGui.SliderInt("额外操作间隔（毫秒）", ref delay, 0, 2000))
        { var value = delay; plugin.Request(() => { plugin.Config.Options.ActionDelayMs = value; plugin.Save(); }); }
        ImGui.TextWrapped("默认 0 毫秒：界面和按钮就绪后立即继续，仍等待每次领取、派遣的结果。需要放慢时可增加间隔。");
        var timeout = plugin.Config.Options.StepTimeoutSeconds;
        if (ImGui.SliderInt("单步超时（秒）", ref timeout, 10, 120))
        { var value = timeout; plugin.Request(() => { plugin.Config.Options.StepTimeoutSeconds = value; plugin.Save(); }); }
        var slots = plugin.Config.Options.MinimumFreeSlots;
        if (ImGui.SliderInt("领取前至少保留背包空格", ref slots, 1, 20))
        { var value = slots; plugin.Request(() => { plugin.Config.Options.MinimumFreeSlots = value; plugin.Save(); }); }
        ImGui.EndDisabled();
        var overlay = plugin.Config.ShowOverlay;
        if (ImGui.Checkbox("在传唤铃显示快捷面板", ref overlay))
        { var value = overlay; plugin.Request(() => { plugin.Config.ShowOverlay = value; plugin.Save(); }); }
        var chat = plugin.Config.ChatNotifications;
        if (ImGui.Checkbox("在聊天栏显示进度", ref chat))
        { var value = chat; plugin.Request(() => { plugin.Config.ChatNotifications = value; plugin.Save(); }); }
        ImGui.Separator();
        ImGui.TextWrapped("自动收放仅在已打开的雇员列表中运行。背包空格或探险币不足、超时或遇到额外确认窗口时停止，处理后点击收放一次或恢复自动收放。");
        ImGui.TextWrapped("请关闭 DR 的自动收放及其他插件正在执行的雇员任务，避免争用同一界面。");
    }

    private void Log()
    {
        string[] lines;
        lock (plugin.History) lines = plugin.History.ToArray();
        if (ImGui.Button("复制记录")) ImGui.SetClipboardText(string.Join(Environment.NewLine, lines));
        ImGui.BeginChild("CollectLog", new(0, 0), false);
        foreach (var line in lines) ImGui.TextUnformatted(line);
        ImGui.EndChild();
    }
}
