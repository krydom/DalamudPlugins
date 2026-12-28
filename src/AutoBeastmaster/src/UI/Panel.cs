using System.Numerics;
using AutoBeastmaster.Core;
using Dalamud.Bindings.ImGui;

namespace AutoBeastmaster.UI;

internal sealed class Panel(Plugin plugin)
{
    public bool Open;
    private string query = "";
    private bool missing = true, fieldOnly, payForHunts;
    private ulong confirmed, buyer;
    private World Frame => plugin.Frame;
    private Options O => plugin.Config.Options;
    private bool Running => plugin.Running;
    private static readonly Vector4 Mint = new(.40f, .90f, .76f, 1f);
    private static readonly Vector4 Gold = new(1f, .79f, .42f, 1f);
    private static readonly Vector4 Soft = new(.72f, .79f, .87f, 1f);
    private static void Gap() => ImGui.Spacing();
    private static void Line() => ImGui.SameLine();
    private static void Hint(string msg)
    {
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(msg);
    }
    private void Status()
    {
        ImGui.TextColored(Running && !plugin.Paused ? Mint : Gold, plugin.Status);
        if (plugin.Detail.Length != 0)
            ImGui.TextDisabled(plugin.Detail);
    }
    private void StopButtons()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.70f, .12f, .15f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(.87f, .20f, .22f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.56f, .08f, .10f, 1));
        bool stop;
        try { stop = ImGui.Button("停止", new Vector2(105, ImGui.GetFrameHeight())); }
        finally { ImGui.PopStyleColor(3); }
        Hint("停止本插件的任务、寻路和脱困，快捷命令 /abm stop。");
        if (stop)
            plugin.ManualStop();
        if (plugin.Task != null)
        {
            Line();
            if (ImGui.Button(plugin.Paused ? "继续" : "暂停"))
                plugin.Pause(!plugin.Paused);
        }
    }
    private void CombatStatus()
    {
        if (plugin.Task is not { Mode: Mode.Level or Mode.Together or Mode.Collect })
            return;
        var g = Frame.Gauge;
        var recent = string.IsNullOrEmpty(plugin.LastSkill) ? "—" : plugin.LastSkill;
        ImGui.TextDisabled($"技力 {g.TP}     魔兽技力 {(Frame.Pet ? g.PetTP.ToString() : "—")}     最近发出 {recent}");
    }
    public void Draw()
    {
        if (!Open)
        {
            if (!O.Overlay || !Running)
                return;
            ImGui.SetNextWindowBgAlpha(.93f);
            var show = ImGui.Begin("驯兽师 · 自动任务###ABMOverlay", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!show)
                    return;
                ImGui.TextUnformatted($"{plugin.Task?.Purpose}     Lv.{Frame.Level}     {plugin.Count}");
                Status();
                CombatStatus();
                StopButtons();
                Line();
                if (ImGui.Button("面板"))
                    Open = true;
            }
            finally { ImGui.End(); }
            return;
        }
        ImGui.SetNextWindowSize(new(758, 576), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new(575, 410), new(1800, 1500));
        var visible = ImGui.Begin("AutoBeastmaster   ·   驯兽师###ABM", ref Open,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (!visible)
                return;
            StopButtons();
            Line();
            ImGui.TextColored(Soft, $"国服   /   {Plugin.DisplayVersion}     ");
            Line();
            if (Frame.Job == 43)
                ImGui.TextUnformatted($"Lv.{Frame.Level}     生命 {Frame.Hp}%     魔兽图鉴 {plugin.Count}");
            else
                ImGui.TextColored(Gold, "切换到驯兽师后启动");
            if (ImGui.GetWindowWidth() > 690)
            {
                Line();
                ImGui.TextColored(plugin.MovingReady ? Mint : Gold, plugin.MovingReady ? "    寻路就绪" : "    寻路待加载");
            }
            ImGui.ProgressBar(Frame.BookReady ? Frame.Count / 50f : 0, new(-1, 5), "");
            Gap();
            Status();
            if (plugin.Task is { } run)
            {
                var dt = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - run.Started));
                ImGui.TextDisabled($"{run.Purpose}    用时 {dt:hh\\:mm\\:ss}    起始 Lv.{run.InitialLevel}    新增 {run.Added} 种    传送 {run.Transfers}/{O.MaxTransfers}");
            }
            Gap();
            CombatStatus();
            if (!Running)
            {
                if (ImGui.Button("练到 50 并补图鉴"))
                    plugin.Start(Mode.Together);
                Line();
                if (ImGui.Button($"只练级至 {O.TargetLevel}"))
                    plugin.Start(Mode.Level);
                Line();
                if (ImGui.Button("补所选图鉴"))
                    plugin.Start(Mode.Collect);
                Line();
                if (ImGui.Button("副本捕获辅助"))
                    plugin.Start(Mode.Duty);
                Hint("进入副本后启动。只给射程内已经接战的图鉴目标施加捕获，不会移动或开怪。");
            }
            Gap();
            ImGui.BeginChild("ABMContent", new Vector2(0, 0), false);
            try
            {
                if (ImGui.BeginTabBar("ABMTabs"))
                {
                    try
                    {
                        Tab("运行设置", Settings);
                        Tab("魔兽图鉴", Book);
                        Tab("科纳格壶", Jars);
                        Tab("运行记录", History);
                    }
                    finally { ImGui.EndTabBar(); }
                }
            }
            finally { ImGui.EndChild(); }
        }
        finally { ImGui.End(); }
    }
    private static void Tab(string title, Action draw)
    {
        if (!ImGui.BeginTabItem(title))
            return;
        try
        {
            draw();
        }
        finally { ImGui.EndTabItem(); }
    }
    private void Settings()
    {
        Gap();
        ImGui.TextColored(Mint, "野外练级");
        bool changed = false;
        ImGui.BeginDisabled(Running);
        changed |= ImGui.Checkbox("智能战斗循环", ref O.SmartRotation);
        Hint("普通战斗结合有效等级、技力、魔兽和兽心属性穿插技能。关闭时仅用基础连击。图鉴目标剩余生命降至 40% 或已标记时停止爆发。");
        Line();
        changed |= ImGui.Checkbox("允许最后一击（会收回魔兽）", ref O.PartingBlow);
        Hint("需同时开启智能战斗和一号兽笛。仅在低等级或有多只敌人已接战、周围没有其他目标时尝试。");
        changed |= ImGui.Checkbox("参加适级临危受命", ref O.Fates);
        Hint("练级时优先本图同级或低 1～4 级的合适场次。没有合适场次时，联动模式会先补图鉴，再打普通野怪。筛选原因见运行记录。");
        Line();
        changed |= ImGui.Checkbox("练级时吹一号兽笛", ref O.Horn);
        Line();
        changed |= ImGui.Checkbox("升级时穿推荐装备", ref O.Gear);
        Hint("启动练级及每次升级后尝试穿戴已有推荐装备，不买装备。");
        changed |= ImGui.Checkbox("无适级场次时跨图找临危受命（间隔 5 分钟，单次最多 6 次）", ref O.Scout);
        changed |= Slider("单独练级目标", ref O.TargetLevel, 2, 50);
        changed |= Slider("脱战恢复到此生命百分比", ref O.RecoveryHp, 30, 100);
        Gap();
        ImGui.Separator();
        Gap();
        ImGui.TextColored(Mint, "图鉴与捕获");
        changed |= ImGui.Checkbox("捕获前回收同行魔兽", ref O.RecallPet);
        Hint("自动回收后，击杀目标并脱战时会按原魔兽召回。若已有其他同行魔兽，不会替换。");
        changed |= ImGui.Checkbox("搜索 B 级狩猎怪", ref O.Hunts);
        Line();
        changed |= ImGui.Checkbox("搜索奇美拉、贝希摩斯临危受命", ref O.SpecialFates);
        changed |= ImGui.Checkbox("自动使用已持有的所选科纳格壶（会消耗道具）", ref O.UseJars);
        changed |= Slider("开始捕获的血量百分比", ref O.CaptureHp, 5, 80);
        Hint("野外默认在 40% 时停爆发，20% 时使用捕获，确认自己的标记后单体收尾。基础连击提前击杀后，同种目标改用捕获压至 1 点生命。可在魔兽图鉴中单独调整。");
        changed |= Slider("每种最多尝试次数", ref O.CaptureAttempts, 1, 20);
        changed |= Slider("每种最多巡回轮数", ref O.Patrols, 1, 4);
        Gap();
        ImGui.Separator();
        Gap();
        ImGui.TextColored(Mint, "移动与传送");
        ImGui.TextDisabled("自动脱困 · 停滞后先跳跃，仍受阻再尝试骑乘或绕行");
        changed |= ImGui.Checkbox("随机坐骑", ref O.Ride);
        Hint("远距离赶路可自动骑乘。短途步行卡住且跳跃无效时，也会尝试上坐骑。");
        Line();
        changed |= ImGui.Checkbox("解锁后飞行", ref O.Fly);
        Hint("在可飞行区域，长途骑乘或脱困时会尝试起飞，确认离地后才计算飞行路线。无法降落时会更换落点。");
        Line();
        changed |= ImGui.Checkbox("跨图传送", ref O.Teleport);
        changed |= Slider("单次运行传送上限", ref O.MaxTransfers, 0, 200);
        ImGui.SetNextItemWidth(206);
        changed |= ImGui.InputInt("传送后保留金币", ref O.ReserveGil, 500, 5000);
        ImGui.EndDisabled();
        changed |= ImGui.Checkbox("关闭面板后显示运行悬浮窗", ref O.Overlay);
        if (changed)
            plugin.Save();
        ImGui.TextWrapped("开始前请结束其他导航、自动战斗和跟随。联动模式固定练到 50 级。职业任务和排本由玩家安排，兽核晶兑换须在科纳格壶页单独启用。首次使用建议全程观察。");
        ImGui.TextDisabled("/abm   start  /  level  /  catch [编号]  /  duty  /  pause  /  resume  /  stop");
    }
    private static bool Slider(string label, ref int v, int lo, int hi)
    {
        ImGui.SetNextItemWidth(206);
        return ImGui.SliderInt(label, ref v, lo, hi);
    }
    private void Book()
    {
        Gap();
        ImGui.SetNextItemWidth(168);
        ImGui.InputTextWithHint("##find", "编号、魔兽、区域", ref query, 80);
        Line();
        ImGui.Checkbox("仅未解锁", ref missing);
        Line();
        ImGui.Checkbox("野外常驻来源", ref fieldOnly);
        var rows = Catalog.Book.Where(b => (!missing || !Frame.BookReady || !Frame.Has(b)) && (!fieldOnly || b.Sites.Length > 0) &&
            $"{b.Title} {b.Source} {b.Target} {string.Join(' ', b.Duties.Select(d => d.Target))}".Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        ImGui.BeginDisabled(Running);
        if (ImGui.Button("勾选当前列表"))
            Select(rows, true);
        Line();
        if (ImGui.Button("取消当前列表"))
            Select(rows, false);
        Line();
        if (ImGui.Button("全选 50 种"))
            Select(Catalog.Book, true);
        ImGui.EndDisabled();
        Line();
        ImGui.TextDisabled($"已选 {50 - plugin.Config.Skip.Count}    当前 {rows.Length}");
        ImGui.TextDisabled("悬停来源可查看目标名、点位数、替代副本和兑换条件。等级为参考，实际按怪物等级判断。");
        if (!ImGui.BeginTable("ABMBook", 6, ImGuiTableFlags.Resizable | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV, new(0, -2)))
            return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            foreach (var (title, width) in new[] { ("选", 34), ("编号 · 魔兽", 154), ("等级", 46), ("状态", 72), ("来源", 0), ("操作", 156) })
                ImGui.TableSetupColumn(title, width > 0 ? ImGuiTableColumnFlags.WidthFixed : ImGuiTableColumnFlags.WidthStretch, width);
            ImGui.TableHeadersRow();
            foreach (var b in rows)
            {
                ImGui.PushID(b.Id);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                bool on = !plugin.Config.Skip.Contains(b.Id);
                ImGui.BeginDisabled(Running);
                if (ImGui.Checkbox("##pick", ref on))
                    Select([b], on);
                ImGui.EndDisabled();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(b.Title);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(b.Level.ToString());
                ImGui.TableNextColumn();
                ImGui.TextColored(Frame.Has(b) ? Mint : Gold, !Frame.BookReady ? "待加载" : Frame.Has(b) ? "已解锁" : plugin.Task?.Focus == b.Id ? "进行中" : "未收集");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(b.Source);
                Hint(string.Join("\n", new[]{b.Source,b.Target.Length>0?$"{b.Target}  ·  {b.Sites.Length} 个巡查点":"",
                    string.Join("\n",b.Duties.Select(d=>$"{d.Place} · {d.Target}")),b.Cost>0?$"{b.Price} · {b.Requirement}":""}.Where(s => s.Length > 0)));
                ImGui.TableNextColumn();
                ImGui.BeginDisabled(Running || Frame.Has(b));
                if (ImGui.SmallButton("单抓"))
                    plugin.Start(Frame.Duty ? Mode.Duty : Mode.Collect, b.Id);
                if (!Frame.Duty && Frame.BookReady && !Frame.Has(b) && b.Sites.Length != 0)
                {
                    Line();
                    ulong mask = plugin.Config.CaptureOnlyByCharacter.GetValueOrDefault(Frame.Owner);
                    bool only = (mask & b.Bit) != 0;
                    if (ImGui.Checkbox("只用捕获", ref only))
                        plugin.SaveCaptureOnly(Frame.Owner, only ? mask | b.Bit : mask & ~b.Bit);
                    Hint("只用捕获压至 1 点生命，补标后单体击杀。基础连击提前击杀时自动勾选，解锁后清除。");
                }
                ImGui.EndDisabled();
                ImGui.PopID();
            }
        }
        finally { ImGui.EndTable(); }
    }
    private void Select(IEnumerable<Beast> rows, bool on)
    {
        foreach (var b in rows)
            if (on)
                plugin.Config.Skip.Remove(b.Id);
            else
                plugin.Config.Skip.Add(b.Id);
        plugin.Save();
    }
    private void Jars()
    {
        Gap();
        ImGui.TextColored(Mint, $"低纯度兽核晶  {Frame.Low}          高纯度兽核晶  {Frame.High}");
        ImGui.TextWrapped("科纳格流派商人 · 黑衣森林中央林区 (21.9, 22.6)。以下仅列所选缺项。用壶按钮只消耗背包已有的壶。下方可单次授权使用兽核晶，按已完成职业任务兑换缺少的壶。");
        var todo = Catalog.Book.Where(b => b.Jar != 0 && !plugin.Config.Skip.Contains(b.Id) && !Frame.Has(b)).ToList();
        int ready = todo.Count(b => (Frame.OwnedJars & b.Bit) != 0);
        ImGui.BeginDisabled(Running || !Frame.BookReady || ready == 0 || Frame.Duty);
        if (ImGui.Button($"消耗已持有的 {ready} 个壶补图鉴"))
            plugin.Start(Mode.Jars);
        ImGui.EndDisabled();
        var needed = todo.Where(b => b.Sites.Length == 0 && (Frame.OwnedJars & b.Bit) == 0);
        ImGui.TextDisabled($"只算无常驻野外来源的缺项，兑换需要低纯度 {needed.Where(b => b.Crystal == 51734).Sum(b => b.Cost)}，高纯度 {needed.Where(b => b.Crystal == 51735).Sum(b => b.Cost)}");
        if (!Running && ImGui.Checkbox("把 B 级狩猎怪也列入可兑换范围", ref payForHunts))
            confirmed = 0;
        var mask = Exchange.Eligible(Frame, plugin.Config.Selection, payForHunts);
        if (Running || confirmed != mask || buyer != Frame.Owner)
            confirmed = 0;
        if (!Running && mask != 0)
        {
            ImGui.TextWrapped("本次兑换范围  " + string.Join("、", Catalog.Book.Where(b => (mask & b.Bit) != 0).Select(b => b.Name)));
            var price = $"最多消耗低纯度 {Exchange.Total(mask, 51734)}，高纯度 {Exchange.Total(mask, 51735)}";
            if (!Exchange.Funded(Frame, mask))
                ImGui.TextColored(Gold, "兽核晶不足，取消部分图鉴勾选后可缩小范围");
            ImGui.BeginDisabled(!Exchange.Funded(Frame, mask));
            bool allow = confirmed == mask && buyer == Frame.Owner;
            if (ImGui.Checkbox($"仅本次允许兑换并用壶（{price}）", ref allow))
            {
                confirmed = allow ? mask : 0;
                buyer = Frame.Owner;
            }
            ImGui.BeginDisabled(!allow);
            if (ImGui.Button("现在前往商人并兑换"))
            {
                plugin.RequestExchange(mask, false);
                confirmed = 0;
            }
            Line();
            if (ImGui.Button("练级补图鉴后兑换剩余缺项"))
            {
                plugin.RequestExchange(mask, true);
                confirmed = 0;
            }
            ImGui.EndDisabled();
            ImGui.EndDisabled();
        }
        if (!ImGui.BeginTable("ABMJars", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable, new(0, -2)))
            return;
        foreach (string h in new[] { "编号 · 魔兽", "背包", "兑换价格", "前置任务" })
            ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var b in todo)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(b.Title);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted((Frame.OwnedJars & b.Bit) != 0 ? "已持有" : "未持有");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(b.Id == 1 ? "职业任务" : b.Price);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(b.Cost > 0 && (Frame.CanTrade & b.Bit) == 0 ? b.Requirement + " · 未完成" : b.Requirement);
        }
        ImGui.EndTable();
    }
    private void History()
    {
        if (ImGui.Button("复制记录"))
            ImGui.SetClipboardText(string.Join("\n", plugin.History));
        Line();
        ImGui.TextDisabled("最近 220 条 · 最新在上");
        ImGui.BeginChild("ABMLog", new Vector2(0, 0), true);
        for (int i = plugin.History.Count - 1; i >= 0; i--)
            ImGui.TextWrapped(plugin.History[i]);
        ImGui.EndChild();
    }
}
