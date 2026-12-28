using System.Numerics;
using System.Text.Json;

namespace AutoBeastmaster.Core;

internal record Site(float X, float Y)
{
    // All ARR outdoor maps in this pack use factor 100 and zero offsets.
    public Vector3 World => new((X - 1) * 2048 / 41 - 1024, 0, (Y - 1) * 2048 / 41 - 1024);
    public static float Distance(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
    public bool Valid => X is > 1 and < 42 && Y is > 1 and < 42;
}
internal sealed record Camp(int Level, uint Zone, float X, float Y, uint NameId) : Site(X, Y);
internal sealed record Encounter(uint Zone, uint NameId, string Place, string Target);
internal sealed class Beast
{
    public int Id
    {
        get; init;
    }
    public string Name { get; init; } = "";
    public int Level
    {
        get; init;
    }
    public uint Zone
    {
        get; init;
    }
    public string Target { get; init; } = "";
    public uint[] NameIds { get; init; } = [];
    public Site[] Sites { get; init; } = [];
    public ushort[] Fates { get; init; } = [];
    public Encounter[] Duties { get; init; } = [];
    public uint Jar
    {
        get; init;
    }
    public uint Crystal
    {
        get; init;
    }
    public int Cost
    {
        get; init;
    }
    public uint Quest
    {
        get; init;
    }
    public ulong Bit => 1UL << Id;
    public bool Hunt => Id is 17 or 44 or 46;
    public string Title => $"#{Id:00} {Name}";
    public string Requirement => Quest switch { 71030 => "奇盘上的战斗", 71032 => "同门较量", 71034 => "贪食无厌加特勒", _ => "初始职业任务" };
    public string Price => Cost == 0 ? "" : $"{(Crystal == 51734 ? "低" : "高")}纯度兽核晶 × {Cost}";
    public string Source => Id == 1 ? "初始搭档 · 使用库西壶" :
        string.Join(" / ", (Zone == 0 ? Array.Empty<string>() : new[] { Catalog.Place(Zone) + (Fates.Length != 0 ? " · 临危受命" : Hunt ? " · B 级狩猎" : "") })
            .Concat(Duties.Select(d => d.Place)));
}

internal static class Catalog
{
    private static T[] Read<T>(string name)
    {
        using var s = typeof(Catalog).Assembly.GetManifestResourceStream($"ABM.{name}.json")
            ?? throw new InvalidDataException(name);
        return JsonSerializer.Deserialize<T[]>(s) ?? throw new InvalidDataException(name);
    }

    public const ulong All = (1UL << 51) - 2;
    public static readonly Beast[] Book = Read<Beast>("Bestiary");
    public static readonly Camp[] Camps = Read<Camp>("Camps");
    public static readonly ILookup<int, Camp> Routes = Camps.ToLookup(c => c.Level);
    public static readonly Dictionary<(uint, uint), Beast> Wild = Book.Where(b => b.Sites.Length > 0)
        .SelectMany(b => b.NameIds.Select(id => (Key: (b.Zone, id), Value: b))).ToDictionary(t => t.Key, t => t.Value);
    public static readonly Dictionary<(uint, uint), Beast> Duty = Book
        .SelectMany(b => b.Duties.Select(d => (Key: (d.Zone, d.NameId), Value: b))).ToDictionary(t => t.Key, t => t.Value);
    public static readonly Dictionary<ushort, Beast> Special = Book.SelectMany(b => b.Fates.Select(f => (f, b))).ToDictionary(t => t.f, t => t.b);
    public static string Place(uint zone) => zone switch
    {
        134 => "中拉诺西亚",
        135 => "拉诺西亚低地",
        137 => "东拉诺西亚",
        138 => "西拉诺西亚",
        139 => "拉诺西亚高地",
        140 => "西萨纳兰",
        141 => "中萨纳兰",
        145 => "东萨纳兰",
        146 => "南萨纳兰",
        147 => "北萨纳兰",
        148 => "黑衣森林中央林区",
        152 => "黑衣森林东部林区",
        153 => "黑衣森林南部林区",
        154 => "黑衣森林北部林区",
        155 => "库尔札斯中央高地",
        156 => "摩杜纳",
        180 => "拉诺西亚外地",
        _ => $"区域 {zone}"
    };
    public static Beast Entry(int i) => Book[i - 1];
    public static void Validate()
    {
        if (Book.Length != 50 || Book.Where((b, i) => b.Id != i + 1 || b.Name.Length == 0 || b.Level is < 1 or > 50 ||
            (b.Sites.Length == 0 && b.Jar == 0) || b.Sites.Any(s => !s.Valid)).Any() ||
            Enumerable.Range(1, 49).Any(i => !Routes[i].Any()) || Camps.Any(c => !c.Valid || c.NameId == 0))
            throw new InvalidDataException("图鉴或练级数据不完整");
    }
}
