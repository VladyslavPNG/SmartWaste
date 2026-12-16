using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartWaste.Data;
using SmartWaste.Models;
using SmartWaste.Services;

namespace SmartWaste.Endpoints;

public record ReportRequest(int BinId, string? Comment);

/// <summary>Публічні дані: мапа, ETA, контакти, повідомлення.</summary>
public static class PublicEndpoints
{
    public static void MapPublicEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/public");

        g.MapGet("/map", async (HttpContext http, SmartWasteContext db, TripService trips, IOptions<RoutingOptions> opt) =>
        {
            var isStaff = http.User.Identity?.IsAuthenticated == true;
            var o = opt.Value;
            var bases = await trips.GetBasesAsync();
            var districts = await db.Districts
                .Include(d => d.Streets).ThenInclude(st => st.Sites).ThenInclude(s => s.Bins)
                .AsNoTracking().OrderBy(d => d.DistrictId).ToListAsync();
            var active = await trips.GetActiveAsync();
            var points = await db.Points.AsNoTracking().Where(p => p.IsActive && (p.Kind == "Depot" || p.Kind == "Dump"))
                .OrderBy(p => p.Kind).ThenByDescending(p => p.IsDefault).ThenBy(p => p.Title)
                .Select(p => new { p.PointId, p.Kind, p.Title, lat = p.Latitude, lng = p.Longitude, p.IsDefault })
                .ToListAsync();

            return Results.Ok(new
            {
                isStaff,
                thresholds = new { fill = o.FillThresholdPct, critical = o.CriticalFillPct },
                depot = new { lat = bases.DepotLat, lng = bases.DepotLng, title = bases.DepotTitle },
                dump = new { lat = bases.DumpLat, lng = bases.DumpLng, title = bases.DumpTitle },
                points,
                binsTotal = districts.SelectMany(d => d.Streets).SelectMany(st => st.Sites).Sum(s => s.Bins.Count(b => b.Kind == "Bin")),
                districts = districts.Select(d => new
                {
                    d.DistrictId,
                    d.DistrictName,
                    d.Population,
                    sites = d.Streets.SelectMany(st => st.Sites.Select(s => new { st, s })).OrderBy(x => x.s.SiteId).Select(x => new
                    {
                        x.s.SiteId,
                        address = x.st.StreetName + ", " + x.s.Building,
                        street = x.st.StreetName,
                        lat = x.s.Latitude,
                        lng = x.s.Longitude,
                        bins = x.s.Bins.Where(b => b.Kind == "Bin").OrderBy(b => b.PointId).Select(b => new
                        {
                            binId = b.PointId,
                            b.WasteType,
                            b.VolumeCapacity,
                            b.FillLevelPct,
                            lat = b.Latitude,
                            lng = b.Longitude,
                            updatedAt = b.UpdatedAt,
                            sensor = isStaff
                                ? new { b.SerialNumber, b.BatteryLevel, Status = b.SensorStatus }
                                : null
                        })
                    })
                }),
                trips = active.Select(t => TripView.Make(t, trips, isStaff))
            });
        });

        g.MapGet("/bins/{id:int}/eta", async (int id, SmartWasteContext db, TripService trips) =>
        {
            var bin = await db.Points.Include(b => b.Site).AsNoTracking().FirstOrDefaultAsync(b => b.PointId == id);
            if (bin is null) return Results.NotFound();
            var trip = (await trips.GetActiveAsync())
                .FirstOrDefault(t => t.Stops.Any(s => s.SiteId == bin.SiteId && s.Status is not ("Done" or "Skipped")));
            var stop = trip?.Stops.FirstOrDefault(s => s.SiteId == bin.SiteId && s.Status is not ("Done" or "Skipped"));
            string state;
            double? minutes = null;
            if (trip is null) state = "noTrip";
            else if (stop is null) state = "notPlanned";
            else if (stop.Status == "Done") state = "done";
            else if (stop.Status == "Skipped") state = "skipped";
            else if (stop.Status == "Arrived") { state = "here"; minutes = 0; }
            else { state = "coming"; minutes = trips.Etas(trip).GetValueOrDefault(stop.StopId); }
            return Results.Ok(new
            {
                state,
                minutes,
                driver = trip?.Driver.FullName
            });
        });

        g.MapPost("/reports", async (ReportRequest req, SmartWasteContext db, IOptions<RoutingOptions> opt) =>
        {
            var bin = await db.Points.FindAsync(req.BinId);
            if (bin is null || bin.Kind != "Bin") return Results.NotFound();
            if ((double)(bin.FillLevelPct ?? 0) >= opt.Value.FillThresholdPct)
                return Results.BadRequest(new { error = "Датчик уже показує, що бак треба вивезти" });
            if (req.Comment?.Length > 300) return Results.BadRequest(new { error = "Коментар задовгий (до 300 символів)" });
            if (await db.BinReports.AnyAsync(r => r.BinId == req.BinId && (r.Status == "New" || r.Status == "Accepted")))
                return Results.BadRequest(new { error = "Про цей бак уже повідомили, дякуємо" });
            if (await db.BinReports.CountAsync(r => r.Status == "New") >= 100)
                return Results.BadRequest(new { error = "Забагато нерозглянутих повідомлень, зателефонуйте нам" });
            db.BinReports.Add(new BinReport { BinId = req.BinId, Comment = req.Comment?.Trim(), CreatedAt = DateTime.Now });
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapGet("/contacts", (IConfiguration cfg) => Results.Ok(new
        {
            name = cfg["Company:Name"],
            phone = cfg["Company:Phone"],
            email = cfg["Company:Email"],
            address = cfg["Company:Address"],
            hours = cfg["Company:Hours"]
        }));
    }
}

public static class TripView
{
    public static object Make(Trip t, TripService trips, bool isStaff)
    {
        var etas = trips.Etas(t);
        var current = TripService.Current(t);
        var (lat, lng) = trips.Position(t, current);
        return new
        {
            t.TripId,
            driver = isStaff ? t.Driver.FullName : null,
            loader = isStaff ? t.Loader?.FullName : null,
            driverId = isStaff ? t.DriverId : (int?)null,
            loaderId = isStaff ? t.LoaderId : null,
            distanceKm = isStaff ? t.DistanceKm : (decimal?)null,
            startedAt = isStaff ? t.StartedAt : (DateTime?)null,
            legStartedAt = isStaff ? t.LegStartedAt : (DateTime?)null,
            live = trips.IsLive(t),
            lastSeenAt = isStaff ? t.LastSeenAt : null,
            from = new { lat = t.FromLatitude, lng = t.FromLongitude },
            position = new { lat, lng },
            // progress 0..1 уздовж поточного плеча (симуляція або оцінка за GPS)
            progress = current is null ? 1 : trips.Progress(t, current),
            // серверний час знімку — клієнт домальовує рух між опитуваннями
            serverNow = DateTime.Now,
            stops = t.Stops.OrderBy(s => s.SequenceOrder).Select(s => new
            {
                s.StopId,
                s.SequenceOrder,
                s.Kind,
                s.SiteId,
                s.Title,
                lat = s.Latitude,
                lng = s.Longitude,
                s.Status,
                etaMinutes = etas.TryGetValue(s.StopId, out var m) ? m : (double?)null
            })
        };
    }
}
