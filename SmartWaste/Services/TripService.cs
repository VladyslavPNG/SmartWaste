using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartWaste.Data;
using SmartWaste.Models;

namespace SmartWaste.Services;

/// <summary>
/// Маршрутний лист: депо → майданчики (max% ≥ порогу) → звалище → депо.
/// Позиція — GPS водія (або симуляція за часом, якщо GPS ще не надійшов).
/// </summary>
public class TripService
{
    public static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly SmartWasteContext _db;
    private readonly RoutingOptions _opt;
    private readonly IConfiguration _cfg;

    public TripService(SmartWasteContext db, IOptions<RoutingOptions> opt, IConfiguration cfg)
    {
        _db = db;
        _opt = opt.Value;
        _cfg = cfg;
    }

    /// <summary>Основні депо й звалище з таблиці Points (інакше — fallback з appsettings).</summary>
    public readonly record struct Bases(
        double DepotLat, double DepotLng, string DepotTitle,
        double DumpLat, double DumpLng, string DumpTitle);

    public async Task<Bases> GetBasesAsync()
    {
        var points = await _db.Points.AsNoTracking()
            .Where(p => p.IsActive && (p.Kind == "Depot" || p.Kind == "Dump"))
            .OrderByDescending(p => p.IsDefault).ThenBy(p => p.PointId)
            .ToListAsync();
        var depot = points.FirstOrDefault(p => p.Kind == "Depot");
        var dump = points.FirstOrDefault(p => p.Kind == "Dump");
        return new Bases(
            depot is null ? _opt.DepotLatitude : (double)depot.Latitude,
            depot is null ? _opt.DepotLongitude : (double)depot.Longitude,
            depot?.Title ?? "Депо",
            dump is null ? _opt.DumpLatitude : (double)dump.Latitude,
            dump is null ? _opt.DumpLongitude : (double)dump.Longitude,
            dump?.Title ?? "Сміттєзвалище");
    }

    private IQueryable<Trip> ActiveTrips() => _db.Trips
        .Include(t => t.Stops).Include(t => t.Driver).Include(t => t.Loader)
        .Where(t => t.Status == "Active");

    public Task<List<Trip>> GetActiveAsync() => ActiveTrips().OrderBy(t => t.TripId).ToListAsync();

    public static TripStop? Current(Trip t) => t.Stops
        .Where(s => s.Status is "Pending" or "Arrived").OrderBy(s => s.SequenceOrder).FirstOrDefault();

    private double LegMinutes(double lat1, double lng1, double lat2, double lng2) =>
        Geo.HaversineKm(lat1, lng1, lat2, lng2) * _opt.RoadFactor / _opt.AverageSpeedKmh * 60 / Math.Max(0.1, _opt.TimeScale);

    /// <summary>Є свіжий GPS-сигнал від водія (не старіший за 90 с).</summary>
    public bool IsLive(Trip t) =>
        t.LastLatitude != null && t.LastLongitude != null &&
        t.LastSeenAt is DateTime seen && (DateTime.Now - seen).TotalSeconds < 90;

    /// <summary>Поточні координати: свіжий GPS водія, інакше інтерполяція від From* за часом.</summary>
    public (double lat, double lng) Position(Trip t, TripStop? target)
    {
        if (IsLive(t))
            return ((double)t.LastLatitude!.Value, (double)t.LastLongitude!.Value);
        if (target is null)
            return ((double)(t.LastLatitude ?? t.FromLatitude), (double)(t.LastLongitude ?? t.FromLongitude));
        var p = Progress(t, target);
        var lat = (double)t.FromLatitude + ((double)target.Latitude - (double)t.FromLatitude) * p;
        var lng = (double)t.FromLongitude + ((double)target.Longitude - (double)t.FromLongitude) * p;
        return (lat, lng);
    }

    public double Progress(Trip t, TripStop target)
    {
        if (target.Status == "Arrived") return 1;
        // Свіжий GPS: частка шляху за залишковою відстанню до цілі; прибуття — ближче за ArrivalRadiusMeters
        if (IsLive(t))
        {
            var total = Geo.HaversineKm((double)t.FromLatitude, (double)t.FromLongitude,
                (double)target.Latitude, (double)target.Longitude);
            var left = Geo.HaversineKm((double)t.LastLatitude!.Value, (double)t.LastLongitude!.Value,
                (double)target.Latitude, (double)target.Longitude);
            if (left <= _opt.ArrivalRadiusMeters / 1000.0 || total <= 0.01) return 1;
            return Math.Clamp(1 - left / total, 0, 0.99);
        }
        var mins = LegMinutes((double)t.FromLatitude, (double)t.FromLongitude,
            (double)target.Latitude, (double)target.Longitude);
        if (mins <= 0) return 1;
        return Math.Clamp((DateTime.Now - t.LegStartedAt).TotalMinutes / mins, 0, 1);
    }

    public Dictionary<int, double> Etas(Trip t)
    {
        var result = new Dictionary<int, double>();
        var service = _opt.ServiceMinutesPerSite / Math.Max(0.1, _opt.TimeScale);
        var (lat, lng) = Position(t, Current(t));
        double minutes = 0;
        var first = true;
        foreach (var s in t.Stops.Where(s => s.Status is "Pending" or "Arrived").OrderBy(s => s.SequenceOrder))
        {
            var leg = LegMinutes(lat, lng, (double)s.Latitude, (double)s.Longitude);
            if (first && s.Status == "Pending") leg *= 1 - Progress(t, s);
            if (s.Status == "Arrived") leg = 0;
            minutes += leg;
            result[s.StopId] = Math.Round(minutes, 1);
            minutes += service;
            lat = (double)s.Latitude; lng = (double)s.Longitude;
            first = false;
        }
        return result;
    }

    /// <summary>Майданчики з max(fill) ≥ порогу, крім уже відвіданих.</summary>
    private async Task<List<PlanSite>> CandidatesAsync(ICollection<int> exclude, double minPct)
    {
        var sites = await _db.ContainerSites.Include(s => s.Street).Include(s => s.Bins).ToListAsync();
        return sites
            .Where(s => !exclude.Contains(s.SiteId) && s.Bins.Any(b => b.Kind == "Bin"))
            .Select(s => new { s, max = s.Bins.Where(b => b.Kind == "Bin").Select(b => (double)(b.FillLevelPct ?? 0)).DefaultIfEmpty(0).Max() })
            .Where(x => x.max >= minPct)
            .Select(x => new PlanSite(x.s.SiteId, x.s.Address, (double)x.s.Latitude, (double)x.s.Longitude, x.max))
            .ToList();
    }

    private static TripStop SiteStop(PlanSite p, int order) => new()
    {
        SequenceOrder = order, Kind = "Site", SiteId = p.SiteId, Title = p.Title,
        Latitude = (decimal)p.Lat, Longitude = (decimal)p.Lng
    };

    private static TripStop DumpStop(int order, Bases b) => new()
    {
        SequenceOrder = order, Kind = "Dump", Title = b.DumpTitle,
        Latitude = (decimal)b.DumpLat, Longitude = (decimal)b.DumpLng
    };

    private static TripStop DepotStop(int order, Bases b) => new()
    {
        SequenceOrder = order, Kind = "Depot", Title = b.DepotTitle,
        Latitude = (decimal)b.DepotLat, Longitude = (decimal)b.DepotLng
    };

    /// <summary>Розрахунковий час: дорога за середньою швидкістю + обслуговування кожної точки.</summary>
    private double ModelMinutes(double km, int sites) =>
        km / Math.Max(1, _opt.AverageSpeedKmh) * 60 + sites * _opt.ServiceMinutesPerSite;

    /// <summary>Підсумок рейсу при завершенні: точки, час, економія проти об'їзду всіх майданчиків.</summary>
    private void FinalizeStats(Trip trip)
    {
        var end = trip.FinishedAt ?? DateTime.Now;
        trip.StopsVisited = trip.Stops.Count(s => s.Kind == "Site" && s.Status == "Done");
        trip.DurationMin = Math.Round((decimal)(end - trip.StartedAt).TotalMinutes, 1);
        if (trip.BaselineKm is decimal bk && trip.BaselineMin is decimal bm)
        {
            trip.SavedKm = Math.Round(bk - trip.DistanceKm, 3);
            trip.SavedMin = Math.Round(bm - (decimal)ModelMinutes((double)trip.DistanceKm, trip.StopsVisited), 1);
        }
    }

    /// <summary>Еталон: депо → ВСІ майданчики з баками → звалище → депо (кілометри з коефіцієнтом доріг, час за моделлю).</summary>
    public async Task<(int stops, decimal km, decimal min)> ComputeBaselineAsync(Bases bases)
    {
        var all = await CandidatesAsync(Array.Empty<int>(), 0);
        var plan = RoutePlanner.Build(bases.DepotLat, bases.DepotLng, all, bases.DumpLat, bases.DumpLng);
        var km = (RoutePlanner.LengthKm(plan, bases.DepotLat, bases.DepotLng, bases.DumpLat, bases.DumpLng)
                  + Geo.HaversineKm(bases.DumpLat, bases.DumpLng, bases.DepotLat, bases.DepotLng)) * _opt.RoadFactor;
        return (plan.Count, Math.Round((decimal)km, 3), Math.Round((decimal)ModelMinutes(km, plan.Count), 1));
    }

    /// <summary>Завершені рейси без еталона (зроблені до появи обліку економії): рахуємо еталон за поточним набором майданчиків.</summary>
    public async Task BackfillBaselinesAsync()
    {
        var missing = await _db.Trips.Include(t => t.Stops)
            .Where(t => t.Status == "Completed" && t.BaselineKm == null).ToListAsync();
        if (missing.Count == 0) return;
        var (stops, km, min) = await ComputeBaselineAsync(await GetBasesAsync());
        foreach (var t in missing)
        {
            t.BaselineStops = stops; t.BaselineKm = km; t.BaselineMin = min;
            FinalizeStats(t);
        }
        await _db.SaveChangesAsync();
    }

    public async Task<(Trip? trip, string? error)> StartAsync(int driverId, int? loaderId)
    {
        var driver = await _db.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.UserId == driverId);
        if (driver is null) return (null, "Водія не знайдено");
        if (driver.Role.RoleName != RoleNames.Driver) return (null, "Почати рейс може лише водій");
        if (await _db.Trips.AnyAsync(t => t.DriverId == driverId && t.Status == "Active"))
            return (null, "У водія вже є активний маршрутний лист");

        if (loaderId is int lid)
        {
            var loader = await _db.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.UserId == lid);
            if (loader is null) return (null, "Вантажника не знайдено");
            if (loader.Role.RoleName != RoleNames.Loader) return (null, "Обраний користувач не вантажник");
            if (await _db.Trips.AnyAsync(t => t.LoaderId == lid && t.Status == "Active"))
                return (null, "Вантажник уже в іншому рейсі");
        }

        var bases = await GetBasesAsync();
        var candidates = await CandidatesAsync(Array.Empty<int>(), _opt.FillThresholdPct);
        var plan = RoutePlanner.Build(bases.DepotLat, bases.DepotLng, candidates,
            bases.DumpLat, bases.DumpLng);
        if (plan.Count == 0) return (null, "Немає майданчиків, що потребують вивезення (заповненість ≥ порогу)");

        var trip = new Trip
        {
            DriverId = driverId,
            LoaderId = loaderId,
            StartedAt = DateTime.Now,
            LegStartedAt = DateTime.Now,
            FromLatitude = (decimal)bases.DepotLat,
            FromLongitude = (decimal)bases.DepotLng,
            LastLatitude = (decimal)bases.DepotLat,
            LastLongitude = (decimal)bases.DepotLng
            // LastSeenAt лишаємо порожнім: це не справжній GPS, тож рух симулюється за часом
        };
        // Еталон для порівняння: об'їзд усіх майданчиків
        (trip.BaselineStops, trip.BaselineKm, trip.BaselineMin) = await ComputeBaselineAsync(bases);
        // Депо як перша «пройдена» логічно — стартуємо з депо, перша Pending = перший майданчик
        trip.Stops.AddRange(plan.Select((p, i) => SiteStop(p, i + 1)));
        trip.Stops.Add(DumpStop(plan.Count + 1, bases));
        trip.Stops.Add(DepotStop(plan.Count + 2, bases));
        _db.Trips.Add(trip);
        await MarkShiftsAsync(trip, "Active");
        await _db.SaveChangesAsync();
        return (trip, null);
    }

    private async Task ReplanAsync(Trip trip, bool keepCurrent)
    {
        var current = Current(trip);
        if (current is null) return;
        if (current.Kind != "Site" && keepCurrent) return;

        var kept = trip.Stops.Where(s => s.Status is "Done" or "Skipped" || keepCurrent && s == current).ToList();
        var removed = trip.Stops.Except(kept).ToList();

        var from = keepCurrent ? current : null;
        var lat = (double)(from?.Latitude ?? trip.FromLatitude);
        var lng = (double)(from?.Longitude ?? trip.FromLongitude);
        if (!keepCurrent && trip.LastLatitude is decimal la && trip.LastLongitude is decimal lo)
        {
            lat = (double)la; lng = (double)lo;
        }

        var visited = kept.Where(s => s.SiteId != null).Select(s => s.SiteId!.Value).ToHashSet();
        // На перебудову беремо ≥ порогу; критичні підхопить InsertCritical
        var bases = await GetBasesAsync();
        var plan = RoutePlanner.Build(lat, lng, await CandidatesAsync(visited, _opt.FillThresholdPct),
            bases.DumpLat, bases.DumpLng);

        _db.TripStops.RemoveRange(removed);
        foreach (var s in removed) trip.Stops.Remove(s);
        var order = kept.Count == 0 ? 0 : kept.Max(s => s.SequenceOrder);
        foreach (var p in plan) trip.Stops.Add(SiteStop(p, ++order));
        trip.Stops.Add(DumpStop(++order, bases));
        trip.Stops.Add(DepotStop(++order, bases));
    }

    /// <summary>Вставляє критичні майданчики (≥ CriticalFillPct), яких ще немає в активних листах.</summary>
    public async Task InsertCriticalAsync()
    {
        var active = await GetActiveAsync();
        if (active.Count == 0) return;

        var plannedSites = active.SelectMany(t => t.Stops)
            .Where(s => s.SiteId != null && s.Status is not ("Done" or "Skipped"))
            .Select(s => s.SiteId!.Value).ToHashSet();

        var critical = await CandidatesAsync(plannedSites, _opt.CriticalFillPct);
        if (critical.Count == 0) return;

        // Розподіляємо критичні по найближчому активному рейсу
        foreach (var site in critical)
        {
            var best = active
                .Select(t =>
                {
                    var (la, lo) = Position(t, Current(t));
                    return (t, d: Geo.HaversineKm(la, lo, site.Lat, site.Lng));
                })
                .MinBy(x => x.d).t;
            var visited = best.Stops.Where(s => s.SiteId != null && s.Status is "Done" or "Skipped" or "Arrived")
                .Select(s => s.SiteId!.Value).ToHashSet();
            if (visited.Contains(site.SiteId)) continue;
            // Перебудова хвоста цього рейсу з урахуванням нового кандидата
            await ReplanAsync(best, keepCurrent: true);
        }
        await _db.SaveChangesAsync();
    }

    public async Task TickAsync()
    {
        foreach (var trip in await GetActiveAsync())
        {
            var target = Current(trip);
            if (target is null || target.Status != "Pending" || Progress(trip, target) < 1) continue;
            // Прибуття за симуляцією/GPS — чекаємо підтвердження
            target.Status = "Arrived";
            if (target.Kind != "Site") continue;
            // Сміттєвоз заїхав на майданчик — баки вигребено, показуємо 0%.
            // Якщо водій позначить «не вивезено», попередні значення повернуться (RestoreAsync).
            var bins = await _db.Points.Where(b => b.Kind == "Bin" && b.SiteId == target.SiteId).ToListAsync();
            target.FillSnapshot = string.Join(";", bins.Select(b =>
                string.Format(CultureInfo.InvariantCulture, "{0}:{1}", b.PointId, b.FillLevelPct ?? 0m)));
            EmptyBins(bins);
        }
        // Спочатку зберігаємо прибуття й обнулені баки — навіть якщо перебудова маршруту нижче впаде, показання не загубляться
        await _db.SaveChangesAsync();
        await InsertCriticalAsync();
    }

    public async Task<string?> ConfirmAsync(int tripId, int stopId, bool collected)
    {
        var trip = await ActiveTrips().FirstOrDefaultAsync(t => t.TripId == tripId);
        if (trip is null) return "Активний рейс не знайдено";
        var stop = Current(trip);
        if (stop is null || stop.StopId != stopId) return "Це не поточна зупинка";
        if (stop.Status != "Arrived") return "Ще не прибули на зупинку";

        var wasLive = IsLive(trip);
        // Без GPS кілометраж оцінюємо за відстанню плеча (з поправкою на дороги)
        if (!wasLive)
            trip.DistanceKm += (decimal)(Geo.HaversineKm((double)trip.FromLatitude, (double)trip.FromLongitude,
                (double)stop.Latitude, (double)stop.Longitude) * _opt.RoadFactor);

        stop.Status = collected || stop.Kind != "Site" ? "Done" : "Skipped";
        stop.ConfirmedAt = DateTime.Now;
        trip.FromLatitude = stop.Latitude;
        trip.FromLongitude = stop.Longitude;
        trip.LegStartedAt = DateTime.Now;
        trip.LastLatitude = stop.Latitude;
        trip.LastLongitude = stop.Longitude;
        trip.LastSeenAt = wasLive ? DateTime.Now : null;

        if (stop.Kind == "Site" && collected)
        {
            var reports = await _db.BinReports
                .Where(r => r.Bin.SiteId == stop.SiteId && (r.Status == "New" || r.Status == "Accepted")).ToListAsync();
            foreach (var r in reports) r.Status = "Resolved";
            // Обнуляємо ще раз: за час очікування підтвердження показання могли змінитися (телеметрія, симуляція)
            EmptyBins(await _db.Points.Where(b => b.Kind == "Bin" && b.SiteId == stop.SiteId).ToListAsync());
        }
        else if (stop.Kind == "Site")
        {
            await RestoreAsync(stop);
        }

        if (stop.Kind == "Site") await ReplanAsync(trip, keepCurrent: false);
        else if (stop.Kind == "Depot")
        {
            trip.Status = "Completed";
            trip.FinishedAt = DateTime.Now;
            FinalizeStats(trip);
            await MarkShiftsAsync(trip, "Completed");
        }
        await _db.SaveChangesAsync();
        // Рейс завершено — до наступного датчики надсилають нові, щоразу інші показання
        if (trip.Status == "Completed" && _cfg.GetValue("Simulation:Enabled", false) && _cfg.GetValue("Simulation:RandomizeAfterTrip", true))
            await RandomizeBinsAsync();
        return null;
    }

    /// <summary>«Їду розвантажуватись» — наступна ціль звалище, далі депо; Pending-майданчики перебудуються після звалища при Confirm.</summary>
    public async Task<string?> GoUnloadAsync(int tripId)
    {
        var trip = await ActiveTrips().FirstOrDefaultAsync(t => t.TripId == tripId);
        if (trip is null) return "Активний рейс не знайдено";
        var current = Current(trip);
        if (current is null) return "Немає поточної зупинки";
        if (current.Status == "Arrived") return "Спочатку підтвердіть поточну зупинку";

        // Нове плече починається там, де бригада зараз, а не на попередній зупинці — інакше позиція «стрибне»
        var (curLat, curLng) = Position(trip, current);
        trip.FromLatitude = (decimal)curLat;
        trip.FromLongitude = (decimal)curLng;

        var done = trip.Stops.Where(s => s.Status is "Done" or "Skipped").ToList();
        var pendingSites = trip.Stops.Where(s => s.Kind == "Site" && s.Status == "Pending").ToList();
        var remove = trip.Stops.Except(done).ToList();
        _db.TripStops.RemoveRange(remove);
        foreach (var s in remove) trip.Stops.Remove(s);

        var bases = await GetBasesAsync();
        var order = done.Count == 0 ? 0 : done.Max(s => s.SequenceOrder);
        // Звалище зараз
        trip.Stops.Add(DumpStop(++order, bases));
        // Решта майданчиків після розвантаження — найкоротший шлях від звалища
        var visited = done.Where(s => s.SiteId != null).Select(s => s.SiteId!.Value).ToHashSet();
        foreach (var s in pendingSites) if (s.SiteId is int id) { /* will re-add via planner */ }
        var plan = RoutePlanner.Build(bases.DumpLat, bases.DumpLng,
            await CandidatesAsync(visited, _opt.FillThresholdPct),
            bases.DumpLat, bases.DumpLng);
        // Після звалища — майданчики, знову звалище не дублюємо в кінці плану з From=dump;
        // фінал: депо
        foreach (var p in plan) trip.Stops.Add(SiteStop(p, ++order));
        if (plan.Count > 0) trip.Stops.Add(DumpStop(++order, bases));
        trip.Stops.Add(DepotStop(++order, bases));

        trip.LegStartedAt = DateTime.Now;
        await _db.SaveChangesAsync();
        return null;
    }

    public async Task<string?> UpdateGpsAsync(int tripId, double lat, double lng)
    {
        var trip = await ActiveTrips().FirstOrDefaultAsync(t => t.TripId == tripId);
        if (trip is null) return "Активний рейс не знайдено";
        if (IsLive(trip))
        {
            var d = Geo.HaversineKm((double)trip.LastLatitude!.Value, (double)trip.LastLongitude!.Value, lat, lng);
            if (d * 1000 >= 20) // накопичуємо км лише при зміщенні ≥ 20 м
                trip.DistanceKm += (decimal)d;
        }
        trip.LastLatitude = (decimal)lat;
        trip.LastLongitude = (decimal)lng;
        trip.LastSeenAt = DateTime.Now;
        await _db.SaveChangesAsync();
        return null;
    }

    public async Task<bool> CancelAsync(int tripId)
    {
        var trip = await ActiveTrips().FirstOrDefaultAsync(t => t.TripId == tripId);
        if (trip is null) return false;
        foreach (var s in trip.Stops.Where(s => s.Status == "Arrived" && s.Kind == "Site")) await RestoreAsync(s);
        trip.Status = "Cancelled";
        trip.FinishedAt = DateTime.Now;
        await MarkShiftsAsync(trip, "Scheduled");
        await _db.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Нові випадкові показання всіх баків (крім майданчиків, де бригада зараз працює або щойно вивезла).
    /// Повертає кількість оновлених баків. Потім додає критичні майданчики в активні рейси.
    /// </summary>
    public async Task<int> RandomizeBinsAsync()
    {
        var held = await _db.TripStops
            .Where(s => (s.Status == "Arrived" || s.Status == "Done") && s.Trip.Status == "Active" && s.SiteId != null)
            .Select(s => s.SiteId!.Value).ToListAsync();
        var bins = (await _db.Points.Where(b => b.Kind == "Bin" && b.SiteId != null).ToListAsync())
            .Where(b => !held.Contains(b.SiteId!.Value)).ToList();
        var values = FillGenerator.Randomize(bins.Select(b => (b.PointId, b.SiteId!.Value)), _opt.FillThresholdPct);
        foreach (var b in bins) { b.FillLevelPct = values[b.PointId]; b.UpdatedAt = DateTime.Now; }
        await _db.SaveChangesAsync();
        await InsertCriticalAsync();
        return bins.Count;
    }

    private static void EmptyBins(IEnumerable<Point> bins)
    {
        foreach (var b in bins) { b.FillLevelPct = 0; b.UpdatedAt = DateTime.Now; }
    }

    private async Task RestoreAsync(TripStop stop)
    {
        var before = (stop.FillSnapshot ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split(':'))
            .ToDictionary(x => int.Parse(x[0]), x => decimal.Parse(x[1], CultureInfo.InvariantCulture));
        var bins = await _db.Points.Where(b => b.Kind == "Bin" && b.SiteId == stop.SiteId).ToListAsync();
        foreach (var b in bins) if (before.TryGetValue(b.PointId, out var v)) { b.FillLevelPct = v; b.UpdatedAt = DateTime.Now; }
    }

    private async Task MarkShiftsAsync(Trip trip, string status)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var ids = new List<int> { trip.DriverId };
        if (trip.LoaderId is int l) ids.Add(l);
        foreach (var id in ids)
        {
            var shifts = await _db.WorkSchedules
                .Where(s => s.UserId == id && s.WorkDate == today && s.Status != "Cancelled").ToListAsync();
            if (shifts.Count == 0)
                _db.WorkSchedules.Add(new WorkSchedule
                {
                    UserId = id, WorkDate = today, ShiftStart = new TimeOnly(7, 0), ShiftEnd = new TimeOnly(16, 0),
                    Status = status, Note = "Рейс"
                });
            else foreach (var s in shifts) s.Status = status;
        }
    }
}

public class TripTicker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<TripTicker> _log;

    public TripTicker(IServiceScopeFactory scopes, ILogger<TripTicker> log)
    {
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await TripService.Gate.WaitAsync(stop);
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TripService>().TickAsync();
            }
            catch (Exception ex) { _log.LogError(ex, "Не вдалося оновити рейси"); }
            finally { TripService.Gate.Release(); }
            await Task.Delay(TimeSpan.FromSeconds(2), stop);
        }
    }
}
