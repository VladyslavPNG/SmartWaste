namespace SmartWaste.Services;

public record PlanSite(int SiteId, string Title, double Lat, double Lng, double MaxFillPct);

/// <summary>
/// Найкоротший обхід майданчиків: жадібно до найближчої точки, потім 2-opt.
/// Обмеження кузова немає — усі кандидати потрапляють у маршрут.
/// </summary>
public static class RoutePlanner
{
    private const int ExactLimit = 12;   // до цієї кількості точок шукаємо точно найкоротший маршрут

    /// <summary>
    /// Найкоротший маршрут: старт → усі кандидати → кінцева точка (звалище).
    /// ≤ 12 точок — точний перебір (динамічне програмування); більше — запуск жадібного
    /// обходу від кожної точки + 2-opt + Or-opt, береться найкращий результат.
    /// </summary>
    public static List<PlanSite> Build(double lat, double lng, IEnumerable<PlanSite> candidates,
        double endLat, double endLng)
    {
        var sites = candidates.ToList();
        if (sites.Count < 2) return sites;
        var d = Matrix(sites, lat, lng, endLat, endLng);
        var order = sites.Count <= ExactLimit ? Exact(sites.Count, d) : Heuristic(sites.Count, d);
        return order.Select(i => sites[i]).ToList();
    }

    // Матриця відстаней: 0..n-1 — майданчики, n — старт, n+1 — кінець
    private static double[,] Matrix(List<PlanSite> s, double lat, double lng, double endLat, double endLng)
    {
        var n = s.Count;
        var pts = s.Select(x => (x.Lat, x.Lng)).Append((lat, lng)).Append((endLat, endLng)).ToArray();
        var d = new double[n + 2, n + 2];
        for (var i = 0; i < n + 2; i++)
        for (var j = i + 1; j < n + 2; j++)
            d[i, j] = d[j, i] = Geo.HaversineKm(pts[i].Item1, pts[i].Item2, pts[j].Item1, pts[j].Item2);
        return d;
    }

    private static double Cost(List<int> t, int n, double[,] d)
    {
        double sum = 0; var prev = n;
        foreach (var i in t) { sum += d[prev, i]; prev = i; }
        return sum + d[prev, n + 1];
    }

    private static List<int> Exact(int n, double[,] d)
    {
        var size = 1 << n;
        var dp = new double[size, n];
        var par = new int[size, n];
        for (var m = 0; m < size; m++) for (var j = 0; j < n; j++) dp[m, j] = double.MaxValue;
        for (var j = 0; j < n; j++) { dp[1 << j, j] = d[n, j]; par[1 << j, j] = -1; }
        for (var m = 1; m < size; m++)
        for (var j = 0; j < n; j++)
        {
            if ((m & (1 << j)) == 0 || dp[m, j] == double.MaxValue) continue;
            for (var k = 0; k < n; k++)
            {
                if ((m & (1 << k)) != 0) continue;
                var nm = m | (1 << k);
                var c = dp[m, j] + d[j, k];
                if (c < dp[nm, k]) { dp[nm, k] = c; par[nm, k] = j; }
            }
        }
        var full = size - 1; var best = -1; var bestC = double.MaxValue;
        for (var j = 0; j < n; j++)
        {
            var c = dp[full, j] + d[j, n + 1];
            if (c < bestC) { bestC = c; best = j; }
        }
        var res = new List<int>(); var mask = full;
        while (best >= 0) { res.Add(best); var p = par[mask, best]; mask &= ~(1 << best); best = p; }
        res.Reverse();
        return res;
    }

    private static List<int> Heuristic(int n, double[,] d)
    {
        List<int>? best = null; var bestC = double.MaxValue;
        for (var first = 0; first < n; first++)
        {
            // жадібний обхід, що починається з точки first
            var left = Enumerable.Range(0, n).Where(i => i != first).ToList();
            var t = new List<int> { first };
            while (left.Count > 0)
            {
                var last = t[^1];
                var nxt = left.MinBy(i => d[last, i]);
                t.Add(nxt); left.Remove(nxt);
            }
            Improve(t, n, d);
            var c = Cost(t, n, d);
            if (c < bestC - 1e-9) { bestC = c; best = t; }
        }
        return best!;
    }

    // 2-opt (разом із першою точкою) + Or-opt (перенесення відрізків 1–3 точок), поки є покращення
    private static void Improve(List<int> t, int n, double[,] d)
    {
        var improved = true; var guard = 0;
        var cur = Cost(t, n, d);
        while (improved && guard++ < 200)
        {
            improved = false;
            for (var i = 0; i < t.Count - 1; i++)
            for (var k = i + 1; k < t.Count; k++)
            {
                t.Reverse(i, k - i + 1);
                var c = Cost(t, n, d);
                if (c + 1e-9 < cur) { cur = c; improved = true; }
                else t.Reverse(i, k - i + 1);
            }
            for (var len = 1; len <= 3; len++)
            for (var i = 0; i + len <= t.Count; i++)
            {
                var seg = t.GetRange(i, len);
                var rest = new List<int>(t); rest.RemoveRange(i, len);
                for (var pos = 0; pos <= rest.Count; pos++)
                {
                    if (pos == i) continue;
                    foreach (var rev in new[] { false, true })
                    {
                        var cand = new List<int>(rest);
                        cand.InsertRange(pos, rev ? Enumerable.Reverse(seg) : seg);
                        var c = Cost(cand, n, d);
                        if (c + 1e-9 < cur) { t.Clear(); t.AddRange(cand); cur = c; improved = true; goto next; }
                    }
                }
            }
            next:;
        }
    }

    public static double LengthKm(List<PlanSite> route, double lat, double lng, double endLat, double endLng)
    {
        double sum = 0;
        foreach (var s in route)
        {
            sum += Geo.HaversineKm(lat, lng, s.Lat, s.Lng);
            lat = s.Lat; lng = s.Lng;
        }
        return sum + Geo.HaversineKm(lat, lng, endLat, endLng);
    }
}

public static class Geo
{
    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371.0;
        double dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Sqrt(a));
    }
}

public static class FillGenerator
{
    /// <summary>Одне випадкове показання (для нового бака).</summary>
    public static decimal Next()
    {
        var r = Random.Shared;
        var g = r.Next(100);
        var (from, width) = g < 45 ? (3.0, 37.0) : g < 78 ? (40.0, 30.0) : g < 94 ? (75.0, 14.0) : (90.0, 10.0);
        return Math.Round((decimal)(from + r.NextDouble() * width), 2);
    }

    /// <summary>
    /// Нові показання для всіх баків: щоразу інша частка «повних» майданчиків (≈15–75 %),
    /// самі майданчики обираються навмання, у повних частина баків може бути не заповнена,
    /// а частина майданчиків — критична (≥ 90 %).
    /// </summary>
    public static Dictionary<int, decimal> Randomize(IEnumerable<(int pointId, int siteId)> bins, double thresholdPct)
    {
        var r = Random.Shared;
        var result = new Dictionary<int, decimal>();
        var sites = bins.GroupBy(b => b.siteId).ToList();
        var share = 0.15 + r.NextDouble() * 0.60;          // скільки майданчиків цього разу потребують вивозу
        var critShare = r.NextDouble() * 0.35;             // з них критичних
        var thr = thresholdPct;
        foreach (var site in sites)
        {
            var full = r.NextDouble() < share;
            var critical = full && r.NextDouble() < critShare;
            var ids = site.Select(b => b.pointId).OrderBy(_ => r.Next()).ToList();
            for (var i = 0; i < ids.Count; i++)
            {
                double v;
                if (full && i == 0)                        // принаймні один бак повний
                    v = critical ? 90 + r.NextDouble() * 10 : thr + r.NextDouble() * (100 - thr);
                else if (full && r.NextDouble() < 0.5)     // решта баків повного майданчика — як пощастить
                    v = r.NextDouble() * 100;
                else
                    v = r.NextDouble() * (thr - 1) * (0.3 + 0.7 * r.NextDouble());   // нижче порогу, більше невеликих значень
                if (!full) v = Math.Min(v, thr - 1);
                result[ids[i]] = Math.Round((decimal)Math.Clamp(v, 0.5, 100), 2);
            }
        }
        return result;
    }
}
