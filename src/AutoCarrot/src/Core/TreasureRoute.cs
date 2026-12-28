using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AutoCarrot.Core;

internal static class TreasureRoute
{
    public static IReadOnlyList<TreasurePoint> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoCarrot.treasures.json")
            ?? throw new InvalidOperationException("南岛银铜箱点位缺失");
        using var buffer = new MemoryStream(); stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        using var source = JsonDocument.Parse(bytes);
        using var route = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoCarrot.treasure-route.json")
            ?? throw new InvalidOperationException("银铜箱优化路线缺失");
        using var report = JsonDocument.Parse(route);
        var r = report.RootElement;
        if (source.RootElement.GetProperty("territoryId").GetUInt32() != Ids.Territory ||
            r.GetProperty("territory_id").GetUInt32() != Ids.Territory ||
            r.GetProperty("schema_version").GetInt32() != 1 || !r.GetProperty("closed_cycle").GetBoolean() ||
            !string.Equals(r.GetProperty("source_sha256").GetString(), Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("银铜箱路线与点位数据不一致");
        var points = source.RootElement.GetProperty("treasures").EnumerateArray().Select(p => new TreasurePoint(
            p.GetProperty("id").GetInt32(), p.GetProperty("dataId").GetUInt32(),
            new(p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle(), p.GetProperty("z").GetSingle()),
            p.GetProperty("sgbId").GetUInt32() switch { 1596 => CofferKind.Bronze, 1597 => CofferKind.Silver,
                _ => throw new InvalidOperationException("路线含非银铜箱点位") })).ToDictionary(p => p.Id);
        var order = r.GetProperty("order").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        if (points.Count != 68 || points.Values.Count(x => x.Kind == CofferKind.Silver) != 8 ||
            order.Length != points.Count || order.Distinct().Count() != points.Count || order.Any(x => !points.ContainsKey(x)) ||
            points.Values.Any(x => !float.IsFinite(x.Position.LengthSquared())))
            throw new InvalidOperationException("银铜箱点位或顺序无效");
        var cycle = order.Select(x => points[x]).ToArray();
        var length = r.GetProperty("length").GetDouble();
        if (!double.IsFinite(length) || Math.Abs(CycleLength(cycle) - length) > 1e-6)
            throw new InvalidOperationException("银铜箱路线距离校验失败");
        return cycle;
    }
    public static double Distance(Vector3 a, Vector3 b) => Math.Sqrt(Math.Pow((double)a.X - b.X, 2) + Math.Pow((double)a.Z - b.Z, 2));
    public static double CycleLength(IReadOnlyList<TreasurePoint> points) =>
        points.Select((p, i) => Distance(p.Position, points[(i + 1) % points.Count].Position)).Sum();
    public static IReadOnlyList<TreasurePoint> From(IReadOnlyList<TreasurePoint> cycle, Vector3 origin)
    {
        if (cycle.Count == 0) return [];
        // All cycle rotations and both directions; omit the closing edge because
        // the run ends with Demi Return. No optimizer runs on the framework thread.
        var best = double.PositiveInfinity; var start = 0; var direction = 1;
        for (var i = 0; i < cycle.Count; i++)
            foreach (var d in new[] { 1, -1 })
            {
                var last = (i - d + cycle.Count) % cycle.Count;
                var score = Distance(origin, cycle[i].Position) - Distance(cycle[last].Position, cycle[i].Position);
                if (score < best) { best = score; start = i; direction = d; }
            }
        return Enumerable.Range(0, cycle.Count).Select(i => cycle[(start + i * direction + cycle.Count) % cycle.Count]).ToArray();
    }
}
