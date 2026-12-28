using Lumina;
using Lumina.Excel;
using Lumina.Data;
using Lumina.Excel.Sheets;
using AutoBeastmaster.Core;
using System.Reflection;
using System.Text.Json;

using var game = new GameData(args[0], new LuminaOptions
{
    DefaultExcelLanguage = Language.ChineseSimplified,
    PanicOnSheetChecksumMismatch = false,
    LoadMultithreaded = true
});
ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => game.GetExcelSheet<T>()!;
var failures = 0;
void Check(bool ok, string label)
{
    if (ok)
        return;
    ++failures;
    Console.WriteLine("FAIL  " + label);
}
Catalog.Validate();
var job = Sheet<ClassJob>().GetRow(43);
Console.WriteLine($"CN 43 {job.Abbreviation}  {job.Name}");
Check(job.Abbreviation.ToString() == "BST" || job.Name.ToString() == "驯兽师", "job");
var actions = Sheet<Lumina.Excel.Sheets.Action>();
foreach (var (id, skill) in Skill.Book)
{
    var a = actions.GetRow(id);
    var button = actions.GetRow(Skill.Button(id));
    Check(button.ClassJob.RowId == 43 && a.ClassJobLevel == skill.Level &&
        a.Name.ToString() == skill.Name && !a.IsPvP && !a.TargetArea, $"skill {id} {a.Name} Lv.{a.ClassJobLevel}");
    Check(Skill.OnSelf(id) ? a.CanTargetSelf : a.CanTargetHostile, $"target {id}");
    bool gcd = id is Skill.Smash or Skill.Bite or Skill.Split or Skill.Capture;
    Check((a.CooldownGroup == 58) == gcd, $"cooldown group {id}");
}
Check(actions.GetRow(Skill.Bite).ActionCombo.RowId == Skill.Smash &&
    actions.GetRow(Skill.Split).ActionCombo.RowId == Skill.Bite, "combo prerequisites");
foreach (var (action, level) in new[] { (Skill.Horn, 1), (Skill.HornTwo, 10), (Skill.HornThree, 20) })
{
    var h = actions.GetRow(action);
    Check(h.ClassJob.RowId == 43 && !h.IsPvP && h.ClassJobLevel == level && h.Name.ToString() == Skill.HornName(action),
        $"horn {action}");
}
Check(Sheet<GeneralAction>().GetRow(2).Name.ToString() == "跳跃", "jump");
Check(Sheet<GeneralAction>().GetRow(9).Name.ToString() == "随机坐骑", "mount");
Check(Sheet<GeneralAction>().GetRow(23).Name.ToString() == "跳下", "dismount");
Check(Sheet<Status>().GetRow(4601).Name.ToString() == "人兽同调", "kinship");
Console.WriteLine($"CN actions · {Skill.Book.Count} combat actions / 3 horns / jump / mount / dismount / kinship");
Check(Sheet<PetAction>().GetRow(1).Name.ToString() == "回收", "回收");
Check(Sheet<Status>().GetRow(4626).Name.ToString() == "待捕获", "捕获标记");
var vendor = Sheet<ENpcBase>().GetRow(1059408);
Check(Sheet<ENpcResident>().GetRow(1059408).Singular.ToString() == "科纳格流派商人" && vendor.ENpcData.Any(a => a.RowId == 1771019) && vendor.ENpcData.Any(a => a.RowId == 1771020), "merchant");
var place = Sheet<Level>().GetRow(12564691);
Check(place.Object.RowId == 1059408 && place.Territory.RowId == 148 && Math.Abs(place.X - 21.3157) < .01 && Math.Abs(place.Z - 59.8646) < .01, "vendor position");
foreach (var b in Catalog.Book)
{
    var p = Sheet<XBMPet>().GetRow((uint)b.Id);
    string name = Sheet<Pet>().GetRow((uint)p.Unknown4).Name.ToString();
    Check(name == b.Name, $"{b.Id} {name} != {b.Name}");
    if (b.Jar != 0)
        Check(Sheet<Item>().GetRow(b.Jar).Name.ToString() == "科纳格壶：" + name, $"jar {name}");
    if (b.Cost > 0)
    {
        var shop = Sheet<SpecialShop>().GetRow(b.Crystal == 51734 ? 1771019u : 1771020u);
        Check(shop.Item.Any(row => row.ReceiveItems.Any(i => i.Item.RowId == b.Jar && i.ReceiveCount == 1) &&
            row.Quest.RowId == b.Quest && row.ItemCosts.Any(c => c.ItemCost.RowId == b.Crystal && c.CurrencyCost == b.Cost)), $"shop {b.Id}");
        Check(Sheet<Quest>().GetRow(b.Quest).Name.ToString() == b.Requirement, $"quest {b.Id}");
    }
    foreach (var n in b.NameIds)
        Check(b.Target.Contains(Sheet<BNpcName>().GetRow(n).Singular.ToString()), $"source {b.Id}/{n}");
    foreach (var d in b.Duties)
    {
        Check(Sheet<BNpcName>().GetRow(d.NameId).Singular.ToString() == d.Target, $"duty name {d.Zone}/{d.NameId}");
        Check(Sheet<TerritoryType>().GetRow(d.Zone).ContentFinderCondition.RowId > 0, $"duty zone {d.Zone}");
    }
    foreach (var id in b.Fates)
        Check(Sheet<Fate>().GetRow(id).ClassJobLevel == b.Level, $"FATE {id}");
}
foreach (var z in Catalog.Camps.Select(c => c.Zone).Union(Catalog.Book.Where(b => b.Zone != 0).Select(b => b.Zone)))
{
    var t = Sheet<TerritoryType>().GetRow(z);
    var m = t.Map.Value;
    Check(t.PlaceName.Value.Name.ToString() == Catalog.Place(z) && m.SizeFactor == 100 && m.OffsetX == 0 && m.OffsetY == 0, $"zone {z}");
    Check(Sheet<Aetheryte>().Any(a => a.Territory.RowId == z && a.IsAetheryte), $"teleport {z}");
}
foreach (var n in Catalog.Camps.Select(c => c.NameId).Distinct())
    Check(Sheet<BNpcName>().GetRow(n).Singular.ToString().Length != 0 && n != 541, $"camp {n}");
Console.WriteLine($"CN data · {Catalog.Book.Length} species / {Catalog.Camps.Length} camps / {Catalog.Book.Sum(b => b.Duties.Length)} duty targets / {Catalog.Book.Count(b => b.Jar > 0)} jars / {failures} errors");
if (args.Length > 1)
{
    var dir = args[1];
    Directory.CreateDirectory(dir);
    File.WriteAllLines(Path.Combine(dir, "names.tsv"), Sheet<BNpcName>().Select(x => $"{x.RowId}\t{x.Singular}"));
    File.WriteAllLines(Path.Combine(dir, "extra.txt"), Sheet<XBMPet>().Where(x => x.RowId is >= 1 and <= 50).Select(x => $"B {x.RowId} {Sheet<Pet>().GetRow((uint)x.Unknown4).Name}"));
}
return failures > 0 ? 1 : 0;
