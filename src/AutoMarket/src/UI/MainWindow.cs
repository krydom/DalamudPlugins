using System.Numerics;
using AutoMarket.Core;
using AutoMarket.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using Action = System.Action;

namespace AutoMarket.UI;

internal sealed class MainWindow(Plugin plugin)
{
    private const string CrystalPriceRule = "碎晶、水晶、晶簇始终在市场出售，不受税后差额阈值、价格上下限或降价保护限制；本服最低在售价为 1 时按 1 金币上架。新出售、缓存定价和原地改价均适用，主动出售每次仍只处理一组 3000 个。";
    private const string RoseGoldQuantityRule = "玫瑰金锭：数量 = 1+n×s+r，分别在 12～20 中选择使 s-r 最小的 s，相同选更大的 s。NQ/HQ 各自选 s 后比较余数，余数较大的一边单独出售最后 1 个，相等选 NQ，另一边将 1 并入余数。顺序为整组 s、余数组、最后 1；开始时固定两边计划。新出售与改价收回重卖都使用此规则。";
    private const string Single99InventoryRule = "焦炭、树汁块、天水、彩蝶鳞粉从背包出售时只处理背包库存，不收回当前雇员已有的在售商品。";
    private const string TwentyMaterialQuantityRule = "乳齿象的粗皮、图莱尤拉染料、永护塔人工树脂、绝缘涂料、覆膜成型液、尤拉精华属于单组例外，每次只出售一组 20 个。不足时按可售数量出售，超过的保留，不追加余数或最后 1 个，也不联动另一品质。同一批任务每个雇员每种品质只处理一组，再次主动出售可继续一组。";
    public bool IsOpen;
    private readonly Dictionary<ushort, (ItemKey Key, int Quantity)> selectedSlots = [];
    private ulong selectedRetainer;
    private string filter = "";
    private string itemSearch = "";
    private List<(uint Id, string Name)> searchResults = [];
    private string searchError = "";
    private ItemRule? editing;
    private bool switchToRules;
    private bool newRuleHq;
    private bool retainerBags;
    private bool manualOpen;
    private ItemKey manualKey;
    private ulong manualRetainer;
    private int manualPrice;
    private Action? vendorAction;
    private string vendorSummary = "";
    private bool vendorOpen;
    private Configuration C => plugin.Config;
    private MarketAutomation A => plugin.Automation;
    private static readonly string[] ActionNames = ["跳过", "改至最低价", "改至预期价", "改至最高价", "收回至雇员", "收回至玩家", "出售至系统商店"];
    private static readonly string[] ConditionNames = ["低于最低价", "低于预期价", "不高于系统收购价", "超过可接受降价", "高于预期价", "高于最高价"];

    public void EditRule(ItemKey key)
    {
        if (!C.Rules.TryGetValue(key.ToString(), out editing))
        {
            editing = RuleSerializer.Clone(C.Rule(key));
            editing.ItemId = key.Id; editing.Hq = key.Hq; editing.Name = GameAccess.ItemName(key.Id);
            editing.AutoList = false;
            C.Rules[key.ToString()] = editing;
            plugin.Save();
        }
        IsOpen = true; switchToRules = true;
    }
    public void ManualPrice(ItemKey key, uint current)
    {
        manualKey = key; manualRetainer = GameAccess.ActiveRetainer; manualPrice = (int)current;
        manualOpen = true; IsOpen = true;
    }
    public void Draw()
    {
        if (C.ShowOverlay && GameAccess.AtBell) DrawOverlay();
        if (!IsOpen) return;
        ImGui.SetNextWindowSize(new(930, 650), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("AutoMarket · 雇员交易", ref IsOpen)) { ImGui.End(); return; }
        ImGui.TextDisabled($"AutoMarket v{DiagnosticLog.Version}");
        ImGui.TextColored(A.Busy ? new Vector4(1, .8f, .3f, 1) : new Vector4(.5f, 1, .7f, 1), A.Status);
        ImGui.SameLine();
        if (ImGui.Button("停止当前任务")) A.Stop();
        ImGui.Separator();
        if (ImGui.BeginTabBar("MarketTabs"))
        {
            Tab("出售品", DrawListings);
            Tab("背包与上架", DrawBags);
            if (ImGui.BeginTabItem("价格规则", switchToRules ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            { switchToRules = false; DrawRules(); ImGui.EndTabItem(); }
            Tab("雇员与设置", DrawSettings);
            Tab("运行记录", DrawLog);
            ImGui.EndTabBar();
        }
        DrawPopups();
        ImGui.End();
    }
    private static void Tab(string title, Action draw)
    { if (ImGui.BeginTabItem(title)) { draw(); ImGui.EndTabItem(); } }
    private void DrawOverlay()
    {
        ImGui.SetNextWindowSize(new(300, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("AutoMarket 快捷操作", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
        {
            ImGui.TextWrapped(A.Status);
            if (ImGui.Button("打开交易面板")) IsOpen = true;
            ImGui.SameLine();
            if (ImGui.Button("停止")) A.Stop();
            ImGui.BeginDisabled(A.Busy || !GameAccess.MarketLoaded);
            if (ImGui.Button("当前雇员改价")) A.Reprice(GameAccess.Listings());
            ImGui.SameLine();
            if (ImGui.Button("规则上架")) A.AutoList();
            ImGui.EndDisabled();
            ImGui.BeginDisabled(A.Busy || !GameAccess.Ready("RetainerList"));
            if (ImGui.Button("全部雇员改价")) A.AllRetainers();
            ImGui.EndDisabled();
        }
        ImGui.End();
    }
    private void DrawListings()
    {
        if (!GameAccess.MarketLoaded)
        {
            ImGui.TextWrapped("打开雇员 → 出售玩家所持物品，即可查看和操作出售品。全部雇员任务请从传唤铃的雇员列表开始。");
            ImGui.BeginDisabled(A.Busy || !GameAccess.Ready("RetainerList"));
            if (ImGui.Button("全部雇员改价")) A.AllRetainers();
            ImGui.SameLine();
            if (ImGui.Button("全部雇员改价并按规则上架")) A.AllRetainers(true);
            ImGui.EndDisabled();
            return;
        }
        var listings = GameAccess.Listings();
        if (selectedRetainer != GameAccess.ActiveRetainer) { selectedSlots.Clear(); selectedRetainer = GameAccess.ActiveRetainer; }
        foreach (var entry in selectedSlots.ToArray())
            if (!listings.Any(x => x.Slot == entry.Key && x.Key == entry.Value.Key && x.Quantity == entry.Value.Quantity)) selectedSlots.Remove(entry.Key);
        var selected = listings.Where(x => selectedSlots.ContainsKey(x.Slot)).ToArray();
        ImGui.TextUnformatted($"在售 {listings.Count}/20 · 已选 {selected.Length} · 行情缓存 {plugin.Data.CacheCount} 个物品");
        ImGui.SetNextItemWidth(250);
        ImGui.InputTextWithHint("##MarketFilter", "筛选名称或物品 ID", ref filter, 120);
        ImGui.SameLine();
        if (ImGui.Button("全选")) foreach (var x in listings.Where(MatchesFilter)) selectedSlots[x.Slot] = (x.Key, x.Quantity);
        ImGui.SameLine();
        if (ImGui.Button("清空选择")) selectedSlots.Clear();
        ImGui.BeginDisabled(A.Busy);
        if (DrawListingSort()) plugin.Save();
        ImGui.EndDisabled();
        ImGui.BeginDisabled(A.Busy);
        if (ImGui.Button("批量改价（当前雇员全部）")) A.Reprice(listings);
        ImGui.SameLine();
        if (ImGui.Button("全部收回给自己")) A.Return(listings, RuleAction.ReturnToPlayer);
        ImGui.SameLine();
        if (ImGui.Button("全部收回给雇员")) A.Return(listings, RuleAction.ReturnToRetainer);
        ImGui.BeginDisabled(selected.Length == 0);
        if (ImGui.Button("改价所选")) A.Reprice(selected);
        ImGui.SameLine();
        if (ImGui.Button("所选收回背包")) A.Return(selected, RuleAction.ReturnToPlayer);
        ImGui.SameLine();
        if (ImGui.Button("所选卖给系统")) ConfirmVendor(string.Join("、", selected.Select(x => $"{x.Name} ×{x.Quantity}")), () => A.Return(selected, RuleAction.Vendor));
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        ImGui.TextWrapped("自动改价时，普通可堆叠物品在玩家背包已有同物品、同品质库存时，会先收回当前雇员全部同类商品，再合并拆分出售。碎晶、水晶、晶簇和不可堆叠物品直接改价，跳过背包数量和组合检查，不因数量整理收回重卖。普通可堆叠物品同时规划 NQ/HQ，余数较大的一边拆出最后 1 个（相等选 NQ），另一边把 1 加进余数组；焦炭、树汁块、天水、彩蝶鳞粉只出售一组 99，水晶只出售一组 3000，不足时按可售数量出售，其余保留。");
        if (ImGui.BeginTable("Listings", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable, new(0, -20)))
        {
            foreach (var c in new[] { "选择", "物品", "数量", "单价", "参考价", "操作" }) ImGui.TableSetupColumn(c);
            ImGui.TableHeadersRow();
            var ordered = ListingSorter.Order(listings, C.Sort, plugin.EquipmentSets.Get);
            var ownRetainers = GameAccess.Retainers().Select(x => x.Id).ToHashSet();
            Dictionary<uint, (string Text, MarketQuote? Quote)> references = [];
            foreach (var item in ordered.Where(MatchesFilter))
            {
                ImGui.PushID(item.Slot); ImGui.TableNextRow(); ImGui.TableNextColumn();
                var chosen = selectedSlots.ContainsKey(item.Slot);
                if (ImGui.Checkbox("##Select", ref chosen)) { if (chosen) selectedSlots[item.Slot] = (item.Key, item.Quantity); else selectedSlots.Remove(item.Slot); }
                ImGui.TableNextColumn(); ImGui.TextUnformatted(item.Name + (item.Key.Hq ? " HQ" : ""));
                if (ImGui.IsItemHovered())
                {
                    var gear = C.Sort == ListingSort.EquipmentSet ? plugin.EquipmentSets.Get(item.Key.Id) : null;
                    ImGui.SetTooltip($"ID {item.Key.Id} · 槽位 {item.Slot + 1}\n系统收购单价 {item.VendorPrice:N0}" +
                        (gear == null ? "" : $"\n{gear.GroupName} · {ListingSorter.PartName(gear.Part)}"));
                }
                ImGui.TableNextColumn(); ImGui.TextUnformatted(item.Quantity.ToString());
                ImGui.TableNextColumn(); ImGui.TextUnformatted(item.Price.ToString("N0"));
                ImGui.TableNextColumn();
                if (!references.TryGetValue(item.Key.Id, out var reference))
                {
                    var snapshot = plugin.Data.Get(item.Key.Id);
                    var quote = snapshot == null ? null : PricingEngine.Quote(snapshot, item.Key, ownRetainers);
                    var text = quote == null ? snapshot == null ? "未查询" : "无可用行情" :
                        quote.Price.ToString("N0") + (quote.Kind == MarketQuoteKind.LastSale ? "（最近成交）" : "") + (plugin.Data.HasFresh(item.Key.Id) ? "" : "（已过期）");
                    references[item.Key.Id] = reference = (text, quote);
                }
                var referenceText = reference.Text;
                var referenceSource = reference.Quote?.Source;
                if (reference.Quote is { Kind: MarketQuoteKind.LastSale } historyQuote)
                {
                    var decision = PricingEngine.DecideAutomatic(C.Rule(item.Key), item.Price, historyQuote,
                        item.VendorPrice, C.GetLowProfitPolicy(), item.IsCrystal);
                    referenceText = decision.ReferencePrice is { } price
                        ? price.ToString("N0") + "（成交参考）" + (plugin.Data.HasFresh(item.Key.Id) ? "" : "（已过期）")
                        : "规则已停用";
                    referenceSource = decision.Reason;
                }
                ImGui.TextUnformatted(referenceText);
                if (referenceSource != null && ImGui.IsItemHovered()) ImGui.SetTooltip(referenceSource);
                ImGui.TableNextColumn();
                ImGui.BeginDisabled(A.Busy);
                if (ImGui.SmallButton("改价")) A.Reprice([item]);
                ImGui.SameLine();
                if (ImGui.SmallButton("更多")) ImGui.OpenPopup("RowActions");
                if (ImGui.BeginPopup("RowActions"))
                {
                    if (ImGui.MenuItem("同类自动改价（含 NQ/HQ）")) A.Reprice(listings.Where(x => x.Key.Id == item.Key.Id));
                    if (ImGui.MenuItem("同类手动定价（同品质）")) ManualPrice(item.Key, item.Price);
                    if (ImGui.MenuItem("只查询参考价")) A.InspectPrice(item.Key);
                    if (ImGui.MenuItem("编辑规则")) EditRule(item.Key);
                    if (ImGui.MenuItem("打开 Universalis")) Util.OpenLink($"https://universalis.app/market/{item.Key.Id}");
                    if (ImGui.MenuItem("收回至玩家")) A.Return([item], RuleAction.ReturnToPlayer);
                    if (ImGui.MenuItem("收回至雇员")) A.Return([item], RuleAction.ReturnToRetainer);
                    if (ImGui.MenuItem("收回并卖给系统")) ConfirmVendor($"{item.Name} ×{item.Quantity}", () => A.Return([item], RuleAction.Vendor));
                    ImGui.EndPopup();
                }
                ImGui.EndDisabled(); ImGui.PopID();
            }
            ImGui.EndTable();
        }
    }
    private bool MatchesFilter(MarketItem x) => x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || x.Key.Id.ToString().Contains(filter);
    private void DrawBags()
    {
        ImGui.Checkbox("显示雇员背包", ref retainerBags);
        ImGui.SameLine();
        ImGui.BeginDisabled(A.Busy || !GameAccess.MarketLoaded);
        if (ImGui.Button("按物品规则自动上架")) A.AutoList(retainerBags);
        ImGui.EndDisabled();
        ImGui.TextWrapped("自动上架只处理单独规则中勾选的物品。普通物品按来源背包总量拆分；两种品质都勾选自动上架时联合规划，先 99 组、再余数，仅余数较大的一边追加 1 个（相等选 NQ）；焦炭、树汁块、天水、彩蝶鳞粉每种只出售一组 99；每种碎晶、水晶、晶簇只出售一组 3000。不足时按可售数量出售，其余保留。保留数量和同类上架条数上限仍生效。");
        ImGui.TextWrapped(Single99InventoryRule);
        ImGui.SetNextItemWidth(300);
        ImGui.InputTextWithHint("##BagFilter", "筛选名称或物品 ID", ref filter, 120);
        if (!GameAccess.AtBell) { ImGui.TextUnformatted("请打开雇员界面。"); return; }
        if (ImGui.BeginTable("Bags", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable, new(0, -10)))
        {
            foreach (var c in new[] { "物品", "数量", "规则上架", "系统单价", "操作" }) ImGui.TableSetupColumn(c);
            ImGui.TableHeadersRow();
            foreach (var item in GameAccess.Bags(retainerBags).Where(x => x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || x.Key.Id.ToString().Contains(filter)))
            {
                ImGui.PushID($"{item.Container}_{item.Slot}"); ImGui.TableNextRow(); ImGui.TableNextColumn();
                ImGui.TextUnformatted(item.Name + (item.Key.Hq ? " HQ" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(item.Quantity.ToString());
                ImGui.TableNextColumn(); ImGui.TextUnformatted(C.Rule(item.Key).AutoList ? "已启用" : "未启用");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(item.VendorPrice.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.BeginDisabled(A.Busy);
                if (ImGui.SmallButton("规则")) EditRule(item.Key);
                ImGui.SameLine(); ImGui.BeginDisabled(!item.Marketable || !GameAccess.MarketLoaded);
                if (ImGui.SmallButton("自动上架")) A.ListOne(item, true);
                ImGui.SameLine();
                if (ImGui.SmallButton("手动上架")) A.ListOne(item, false);
                ImGui.EndDisabled();
                ImGui.SameLine(); ImGui.BeginDisabled(item.VendorPrice == 0 || !GameAccess.MarketLoaded);
                if (ImGui.SmallButton("系统出售")) ConfirmVendor($"{item.Name} ×{item.Quantity}", () => A.SellToVendor(item, item.Quantity));
                ImGui.EndDisabled(); ImGui.EndDisabled(); ImGui.PopID();
            }
            ImGui.EndTable();
        }
    }
    private void DrawRules()
    {
        ImGui.BeginDisabled(A.Busy);
        if (ImGui.Button("导入剪贴板规则"))
        {
            try
            {
                var rule = RuleSerializer.Import(ImGui.GetClipboardText());
                if (rule.ItemId != 0 && Services.Data.GetExcelSheet<Item>().GetRowOrDefault(rule.ItemId) == null) throw new InvalidOperationException("本地数据中不存在此物品");
                C.Rules[rule.Key.ToString()] = rule; editing = rule; plugin.Save(); searchError = "已导入规则";
            }
            catch (Exception e) { searchError = "导入失败：" + e.Message; }
        }
        ImGui.SameLine();
        ImGui.TextUnformatted("支持 AutoMarket / Daily Routines 单物品配置 JSON");
        ImGui.SetNextItemWidth(280);
        var search = ImGui.InputTextWithHint("##ItemSearch", "物品名或 ID（按回车搜索）", ref itemSearch, 120, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine(); if (ImGui.Button("搜索物品")) search = true;
        ImGui.SameLine(); ImGui.Checkbox("HQ##NewRule", ref newRuleHq);
        if (search)
        {
            searchResults = Services.Data.GetExcelSheet<Item>().Where(x => x.RowId > 0 && x.ItemSearchCategory.RowId > 0 && !x.IsUntradable &&
                (x.Name.ToString().Contains(itemSearch, StringComparison.OrdinalIgnoreCase) || x.RowId.ToString() == itemSearch))
                .Take(80).Select(x => (x.RowId, x.Name.ToString())).ToList();
        }
        if (!string.IsNullOrEmpty(searchError)) ImGui.TextWrapped(searchError);
        if (searchResults.Count > 0)
        {
            if (ImGui.BeginCombo("搜索结果", "选择物品以创建独立规则"))
            {
                foreach (var x in searchResults)
                    if (ImGui.Selectable($"{x.Name} ({x.Id})")) EditRule(new(x.Id, newRuleHq));
                ImGui.EndCombo();
            }
        }
        ImGui.Separator();
        ImGui.BeginChild("RuleList", new(230, 0), true);
        foreach (var rule in C.Rules.Values.OrderBy(x => x.ItemId).ThenBy(x => x.Hq).ToArray())
        {
            var label = $"{(rule.ItemId == 0 ? "通用规则" : rule.Name)} {(rule.Hq ? "HQ" : "NQ")}##{rule.Key}";
            if (ImGui.Selectable(label, ReferenceEquals(editing, rule))) editing = rule;
        }
        ImGui.EndChild(); ImGui.SameLine(); ImGui.BeginChild("RuleEditor", new(0, 0), true);
        if (editing != null) DrawRuleEditor(editing);
        else ImGui.TextWrapped("选择通用规则，或通过名称搜索、背包/出售品的“规则”按钮创建物品配置。");
        ImGui.EndChild(); ImGui.EndDisabled();
    }
    private void DrawRuleEditor(ItemRule r)
    {
        ImGui.TextUnformatted($"{(r.ItemId == 0 ? "通用规则" : r.Name)} · {(r.Hq ? "HQ" : "NQ")} · ID {r.ItemId}");
        if (ImGui.Button("导出到剪贴板")) ImGui.SetClipboardText(RuleSerializer.Export(r));
        ImGui.SameLine();
        if (ImGui.Button("复制当前规则到搜索物品"))
        {
            if (searchResults.Count == 1)
            {
                var copy = RuleSerializer.Clone(r); copy.ItemId = searchResults[0].Id; copy.Name = searchResults[0].Name; copy.Hq = newRuleHq;
                C.Rules[copy.Key.ToString()] = copy; editing = copy; plugin.Save();
            }
            else searchError = "请用准确名称或 ID 搜索到唯一物品后复制";
        }
        if (r.ItemId != 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("删除独立规则")) { C.Rules.Remove(r.Key.ToString()); editing = null; plugin.Save(); return; }
        }
        var dirty = false;
        dirty |= Check("启用自动改价", r.Enabled, x => r.Enabled = x);
        ImGui.TextWrapped("自动定价取本服 NQ/HQ 合并最低在售价减 1；无有效在售报价时，历史由新到旧逐条先最多末 4 位改为 9，万位及以上不变（如 123456 → 129999），不足 5 位保留首位，不再减 1；再检查价格条件，选择最新符合条件的一条。全部不符合时按最新记录执行原来的处理规则，没有成交记录则跳过。");
        dirty |= UInt("最低可接受单价", r.Minimum, x => r.Minimum = x);
        dirty |= UInt("最高可接受单价", r.Maximum, x => r.Maximum = x);
        dirty |= UInt("预期单价", r.Expected, x => r.Expected = x);
        dirty |= UInt("最大可接受降价（0 不检查）", r.MaxReduction, x => r.MaxReduction = x);
        ImGui.TextWrapped(CrystalPriceRule);
        dirty |= Int("每组数量上限（0 使用默认）", r.StackSize, x => r.StackSize = x);
        ImGui.TextWrapped("普通物品单品质默认按 99、余数、1 拆分；同时出售 NQ/HQ 时，仅余数较大的一边拆出最后 1 个（相等选 NQ），另一边并入余数；焦炭、树汁块、天水、彩蝶鳞粉每次只出售一组 99；碎晶、水晶、晶簇每次只出售一组 3000。不足时按可售数量出售，其余保留。较小的数量上限和保留数量仍生效。");
        ImGui.TextWrapped(RoseGoldQuantityRule);
        ImGui.TextWrapped(TwentyMaterialQuantityRule);
        if (r.ItemId != 0)
        {
            dirty |= Check("规则批量上架时包含此物品", r.AutoList, x => r.AutoList = x);
            dirty |= Int("在来源背包保留数量", r.KeepQuantity, x => r.KeepQuantity = x);
            dirty |= Int("每个雇员最多同类条数", r.MaxListings, x => r.MaxListings = x);
        }
        if (ImGui.Button("填入系统收购价") && r.ItemId != 0) { r.Minimum = Math.Max(1, GameAccess.VendorPrice(r.Key)); dirty = true; }
        ImGui.Separator(); ImGui.TextUnformatted("异常价格规则");
        ImGui.TextWrapped("同一条规则的勾选条件按“任一满足”匹配。自动报价若不符合价格边界，或保护规则要求改为其他价格，则跳过该物品。收回、系统出售动作仍按明确配置执行。");
        if (ImGui.Button("添加异常规则")) { r.Guards.Add(new() { Conditions = PriceCondition.BelowMinimum }); dirty = true; }
        for (var i = 0; i < r.Guards.Count; i++)
        {
            var guard = r.Guards[i]; ImGui.PushID(i);
            for (var j = 0; j < ConditionNames.Length; j++)
            {
                var flag = (PriceCondition)(1 << j); var value = (guard.Conditions & flag) != 0;
                if (ImGui.Checkbox(ConditionNames[j], ref value)) { guard.Conditions = value ? guard.Conditions | flag : guard.Conditions & ~flag; dirty = true; }
                if (j % 2 == 0) ImGui.SameLine();
            }
            var action = (int)guard.Action;
            if (ImGui.Combo("处理动作", ref action, string.Join('\0', ActionNames) + '\0')) { guard.Action = (RuleAction)action; dirty = true; }
            if (ImGui.Button("删除此规则")) { r.Guards.RemoveAt(i--); dirty = true; }
            ImGui.Separator(); ImGui.PopID();
        }
        if (dirty) plugin.Save();
    }
    private void DrawSettings()
    {
        ImGui.BeginDisabled(A.Busy);
        var dirty = false;
        dirty |= Check("在雇员界面显示快捷面板", C.ShowOverlay, x => C.ShowOverlay = x);
        dirty |= Check("出售时打开 Daily Routines 市场布告板", C.OpenDailyRoutinesMarketBoard, x => C.OpenDailyRoutinesMarketBoard = x);
        dirty |= Check("新上架窗口自动查询并填写价格", C.AutoPriceNew, x => C.AutoPriceNew = x);
        dirty |= Check("自动确认新物品上架", C.AutoConfirmNew, x => C.AutoConfirmNew = x);
        ImGui.TextWrapped("开启自动确认后，点击普通可堆叠物品任一品质的出售，会汇总同一来源背包中 NQ/HQ 各自的可售数量，先卖所选品质，再处理另一品质。各自扣除保留量后，以（数量－1）%99 比较余数：较大的一边单独卖最后 1 个，相等选 NQ；另一边把 1 加到余数组。两边仍按 99 组、余数、最后 1 的顺序执行，0 数量跳过。例如 110 NQ、200 HQ → NQ 99、10、1；HQ 99、99、2。只有一种品质时保持原规则。");
        ImGui.TextWrapped(RoseGoldQuantityRule);
        ImGui.TextWrapped(TwentyMaterialQuantityRule);
        ImGui.TextWrapped("焦炭、树汁块、天水、彩蝶鳞粉每次只出售一组 99；碎晶、水晶、晶簇每次只出售一组 3000。不足时按可售数量出售，其余保留；这些单组例外不联动另一品质。不可堆叠装备只处理所选一件。保留数量、较小单组上限和同类上架条数限制仍生效；货架满或物品变化时停止剩余组。");
        ImGui.TextWrapped(Single99InventoryRule);
        ImGui.TextWrapped("自动改价：有在售时取 min(NQ 最低价, HQ 最低价) - 1；无有效在售时按本服成交时间由新到旧，逐条先最多末 4 位改为 9（万位及以上不变，不足 5 位保留首位），再判断税后阈值及价格保护，使用最新符合条件的一条。全部不符合时按最新记录决定委托出售、收回或跳过。按游戏列表从上到下逐件处理，无成交记录或超时跳过并继续。");
        ImGui.TextWrapped("自动改价会核对当前雇员同物品的 NQ/HQ 在售数量组合。普通可堆叠物品即使背包没有同类库存，组合不符合拆分规则也会先全部收回，再重新出售；背包已有的同类库存一并计算。两种品质只要规则启用即可一起处理，无需都在背包。数量组合正确且没有新增库存时只改价，列表显示顺序不影响判断。碎晶、水晶、晶簇与不可堆叠物品跳过背包数量和组合检查，直接改价；背包有同类库存也不触发收回重卖。主动出售只处理本次库存，保留已有货架商品。单组例外材料仍只由背包同品质库存触发重卖。不可堆叠物品的低利润处理和主动收回仍有效。全部收回到账后才上架，保留数量和上架条数限制仍生效，剩余物品留在背包。完成后继续原列表的下一种商品。");
        ImGui.TextWrapped(CrystalPriceRule);
        dirty |= Check("税后差额过低时委托雇员出售", C.AutoVendorLowProfit, x => C.AutoVendorLowProfit = x);
        ImGui.BeginDisabled(!C.AutoVendorLowProfit);
        dirty |= Int("税后差额阈值（金币）", C.VendorProfitThreshold, x => C.VendorProfitThreshold = x);
        dirty |= Int("卖出税率（%，0～5）", C.SellingTaxPercent, x => C.SellingTaxPercent = x);
        ImGui.TextWrapped("目标单价 ×（1－税率）≤ 系统收购单价＋阈值时：在售物品先收回，再委托雇员出售；新物品直接委托出售。只比较单价，保留小数，数量不参与比较。阈值默认 10，税率默认 5%，有减税时请按实际税率调整。");
        ImGui.TextWrapped("收回后委托出售会识别普通背包和对应兵装栏，只出售本次收回新增的数量。不可出售的物品按收购价 0 比较：在售的收回后保留，新物品留在原背包。处理结果始终以亮紫色聊天消息提示。自动改价查不到行情或规则停用时跳过；插件手动改价也使用此阈值，手动上架按钮不受影响。");
        ImGui.TextWrapped("自动操作优先使用本服有效缓存，命中后不重复打开、切换 DR 或查价。低利润物品按背包原堆叠直接委托出售，不再为了市场数量合堆、拆分或打开上架窗口；保留数量仍生效。缓存过期或缺失时重新查价，主动查看行情仍会定位布告板。");
        ImGui.EndDisabled();
        dirty |= Check("在聊天中输出处理详情", C.Notify, x => C.Notify = x);
        dirty |= Int("操作间隔（毫秒）", C.ActionDelayMs, x => C.ActionDelayMs = x);
        ImGui.TextWrapped("收到改价确认的同一帧继续下一件；已就绪的检查和缓存读取不再逐帧等待，新查询仍遵守查询最小间隔。同一批次中，同物品相同结果只提示一次；查询失败或报价未确认仍逐件提示。");
        dirty |= Int("市场查询最小间隔（毫秒）", C.SearchIntervalMs, x => C.SearchIntervalMs = x);
        dirty |= Int("单步超时（秒）", C.TimeoutSeconds, x => C.TimeoutSeconds = x);
        ImGui.TextWrapped("缓存按当前服务器和物品匹配；在售报价和最近成交价均只使用本服数据。");
        dirty |= Int("行情缓存有效期（分钟，0 禁用）", C.CacheMinutes, x => C.CacheMinutes = x);
        dirty |= DrawListingSort();
        dirty |= Check("套装排序同时应用到游戏原生出售列表", C.SortNativeListings, x => C.SortNativeListings = x);
        ImGui.TextWrapped("套装内按头、身体、手、腿、脚排列，武器在前、首饰在后。同物品的 NQ/HQ 和重复条目相邻，普通材料放在装备之后。优先使用游戏幻化套装数据，未收录的装备按相同模型、等级和职业归组。自动改价继续按游戏列表显示顺序执行。");
        if (ImGui.Button("清空价格缓存")) { plugin.Data.Clear(); plugin.WriteLog("已清除行情缓存"); }
        ImGui.Separator(); ImGui.TextUnformatted("全部雇员任务包含的雇员");
        var retainers = GameAccess.Retainers();
        if (retainers.Count == 0) ImGui.TextUnformatted("在传唤铃打开雇员列表后会显示。");
        foreach (var retainer in retainers)
        {
            var enabled = !C.ExcludedRetainers.Contains(retainer.Id);
            if (ImGui.Checkbox($"{retainer.Name} · {retainer.MarketCount}/20 · {retainer.Gil:N0} 金币##{retainer.Id}", ref enabled))
            { if (enabled) C.ExcludedRetainers.Remove(retainer.Id); else C.ExcludedRetainers.Add(retainer.Id); dirty = true; }
        }
        ImGui.TextWrapped("NQ/HQ 使用同一个在售最低价，排除当前角色所有雇员及成套出售的衣装报价。除水晶类外，最低价为 1 时优先检查税后差额，未触发则跳过。规则批量上架需要单独勾选物品。");
        ImGui.EndDisabled();
        if (dirty) plugin.Save();
    }
    private void DrawLog()
    {
        if (ImGui.Button("复制日志")) ImGui.SetClipboardText(string.Join(Environment.NewLine, plugin.History));
        ImGui.SameLine(); if (ImGui.Button("清空日志")) plugin.History.Clear();
        ImGui.BeginChild("Log", new(0, 0));
        foreach (var line in plugin.History.AsEnumerable().Reverse()) ImGui.TextWrapped(line);
        ImGui.EndChild();
    }
    private bool DrawListingSort()
    {
        var sort = (int)C.Sort;
        ImGui.SetNextItemWidth(240);
        if (!ImGui.Combo("出售列表排序", ref sort, "上架槽位\0物品 ID\0物品类型\0套装优先，再按部位\0")) return false;
        C.Sort = (ListingSort)sort;
        return true;
    }
    private void ConfirmVendor(string summary, Action action)
    {
        var owner = GameAccess.ActiveRetainer;
        vendorSummary = summary;
        vendorAction = () =>
        {
            if (owner == 0 || owner != GameAccess.ActiveRetainer) { plugin.WriteLog("雇员已改变，请重新选择待出售物品"); return; }
            action();
        };
        vendorOpen = true;
    }
    private void DrawPopups()
    {
        if (manualOpen) { ImGui.OpenPopup("同类手动定价"); manualOpen = false; }
        if (ImGui.BeginPopupModal("同类手动定价", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted(GameAccess.ItemName(manualKey.Id) + (manualKey.Hq ? " HQ" : " NQ"));
            ImGui.InputInt("每件金币", ref manualPrice);
            ImGui.TextWrapped("应用到当前雇员的全部同品质同类物品，并遵循所设价格边界和异常规则。");
            ImGui.BeginDisabled(A.Busy || manualPrice < 1 || manualPrice > 999_999_999 || manualRetainer != GameAccess.ActiveRetainer);
            if (ImGui.Button("应用价格")) { A.Reprice(GameAccess.Listings().Where(x => x.Key == manualKey), (uint)manualPrice); ImGui.CloseCurrentPopup(); }
            ImGui.EndDisabled(); ImGui.SameLine(); if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        if (vendorOpen) { ImGui.OpenPopup("出售至系统商店"); vendorOpen = false; }
        if (ImGui.BeginPopupModal("出售至系统商店", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped(vendorSummary);
            ImGui.TextUnformatted("以上物品将按游戏系统收购价出售。");
            ImGui.BeginDisabled(A.Busy);
            if (ImGui.Button("确认出售")) { vendorAction?.Invoke(); vendorAction = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndDisabled(); ImGui.SameLine();
            if (ImGui.Button("取消")) { vendorAction = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
    }
    private static bool Check(string label, bool value, Action<bool> set)
    { if (!ImGui.Checkbox(label, ref value)) return false; set(value); return true; }
    private static bool Int(string label, int value, Action<int> set)
    { if (!ImGui.InputInt(label, ref value)) return false; set(value); return true; }
    private static bool UInt(string label, uint value, Action<uint> set)
    { var n = (int)value; if (!ImGui.InputInt(label, ref n)) return false; set((uint)Math.Max(0, n)); return true; }
}
