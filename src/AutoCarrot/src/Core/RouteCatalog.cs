using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AutoCarrot.Core;

internal static class RouteCatalog
{
    // The complete cycle is solved OFFLINE, including its closing edge. Keep
    // the optimizer and its dependencies out of the game's framework thread.
    private const int FullPointCount = 25;
    public static IReadOnlyList<Waypoint> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoCarrot.carrots.json")
            ?? throw new InvalidOperationException("内置点位数据缺失");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var source = bytes.ToArray();
        using var json = JsonDocument.Parse(source);
        if (json.RootElement.GetProperty("territoryId").GetUInt32() != Ids.Territory)
            throw new InvalidOperationException("点位区域不匹配");
        using var routeStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoCarrot.route.json")
            ?? throw new InvalidOperationException("内置优化路线缺失");
        using var routeJson = JsonDocument.Parse(routeStream);
        var report = routeJson.RootElement;
        if (report.GetProperty("schema_version").GetInt32() != 1 ||
            report.GetProperty("territory_id").GetUInt32() != Ids.Territory ||
            !report.GetProperty("closed_cycle").GetBoolean() ||
            !string.Equals(report.GetProperty("source_sha256").GetString(), Convert.ToHexString(SHA256.HashData(source)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("优化路线与点位数据不匹配，请重新生成路线");
        var order = report.GetProperty("order").EnumerateArray().Select(id => id.GetInt32()).ToArray();
        var points = json.RootElement.GetProperty("carrots").EnumerateArray().Select(p => new Waypoint(
            p.GetProperty("id").GetInt32(),
            new(p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle(), p.GetProperty("z").GetSingle()),
            p.GetProperty("level").GetInt32())).ToDictionary(p => p.Id);
        if (points.Count != FullPointCount || order.Length != points.Count || order.Distinct().Count() != points.Count ||
            order.Any(id => !points.ContainsKey(id)) ||
            points.Values.Any(p => !float.IsFinite(p.Position.LengthSquared())))
            throw new InvalidOperationException("点位数据无效");
        var cycle = order.Select(id => points[id]).ToArray();
        var expectedLength = report.GetProperty("length").GetDouble();
        if (!double.IsFinite(expectedLength) || Math.Abs(CycleLength(cycle) - expectedLength) > 1e-6)
            throw new InvalidOperationException("优化路线距离校验失败");
        return cycle;
    }

    public static IReadOnlyList<Waypoint> CreateRoute(IReadOnlyList<Waypoint> points, Vector3 origin, bool horizontalEntry)
    {
        // Removing vertices can change the optimal order. Improve that subset
        // once at Start, with bounded multi-start nearest-neighbor + 2-opt.
        // This is a heuristic; only the full embedded cycle has an optimality bound.
        var cycle = points.Count is >= 4 and < FullPointCount ? ImproveSubset(points) : points;
        return RotateToNearest(cycle, origin, horizontalEntry);
    }

    public static IReadOnlyList<Waypoint> RotateToNearest(IReadOnlyList<Waypoint> points, Vector3 origin, bool horizontal = false)
    {
        if (points.Count == 0) return [];
        var start = Enumerable.Range(0, points.Count).MinBy(i => horizontal
            ? HorizontalDistanceSquared(origin, points[i].Position)
            : Vector3.DistanceSquared(origin, points[i].Position));
        return Enumerable.Range(0, points.Count).Select(i => points[(start + i) % points.Count]).ToArray();
    }

    public static double CycleLength(IReadOnlyList<Waypoint> points)
    {
        double length = 0;
        for (var i = 0; i < points.Count; i++)
            length += Math.Sqrt(HorizontalDistanceSquared(points[i].Position, points[(i + 1) % points.Count].Position));
        return length;
    }

    private static double HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        var dx = (double)a.X - b.X;
        var dz = (double)a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    private static IReadOnlyList<Waypoint> ImproveSubset(IReadOnlyList<Waypoint> points)
    {
        var n = points.Count;
        var distances = new double[n, n];
        for (var a = 0; a < n; a++)
            for (var b = 0; b < a; b++)
                distances[a, b] = distances[b, a] = Math.Sqrt(HorizontalDistanceSquared(points[a].Position, points[b].Position));
        double Length(int[] cycle)
        {
            double total = 0;
            for (var i = 0; i < n; i++) total += distances[cycle[i], cycle[(i + 1) % n]];
            return total;
        }
        void Improve(int[] cycle)
        {
            // Hard bound keeps Start predictable, even for degenerate inputs.
            for (var pass = 0; pass < 64; pass++)
            {
                var bestGain = 1e-8;
                var from = -1; var to = -1;
                for (var i = 0; i < n - 2; i++)
                    for (var j = i + 2; j < n; j++)
                    {
                        if (i == 0 && j == n - 1) continue; // These edges share a vertex.
                        var a = cycle[i]; var b = cycle[i + 1];
                        var c = cycle[j]; var d = cycle[(j + 1) % n];
                        var gain = distances[a, b] + distances[c, d] - distances[a, c] - distances[b, d];
                        if (gain > bestGain) { bestGain = gain; from = i + 1; to = j; }
                    }
                if (from < 0) return;
                Array.Reverse(cycle, from, to - from + 1);
            }
        }
        var best = Enumerable.Range(0, n).ToArray();
        Improve(best);
        var bestLength = Length(best);
        for (var seed = 0; seed < n; seed++)
        {
            var candidate = new int[n];
            var used = new bool[n];
            candidate[0] = seed; used[seed] = true;
            for (var i = 1; i < n; i++)
            {
                var nearest = -1;
                for (var j = 0; j < n; j++)
                    if (!used[j] && (nearest < 0 || distances[candidate[i - 1], j] < distances[candidate[i - 1], nearest])) nearest = j;
                candidate[i] = nearest; used[nearest] = true;
            }
            Improve(candidate);
            var candidateLength = Length(candidate);
            if (candidateLength < bestLength - 1e-8) { best = candidate; bestLength = candidateLength; }
        }
        return best.Select(i => points[i]).ToArray();
    }
}
