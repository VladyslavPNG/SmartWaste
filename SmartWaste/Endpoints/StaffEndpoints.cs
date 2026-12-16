using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartWaste.Data;
using SmartWaste.Models;
using SmartWaste.Services;

namespace SmartWaste.Endpoints;

public record ScheduleRequest(int UserId, DateOnly WorkDate, TimeOnly ShiftStart, TimeOnly ShiftEnd, string? Status, string? Note);
public record ConfirmRequest(bool Collected);
public record ReviewRequest(bool Accept);
public record StartTripRequest(int? DriverId, int? LoaderId);
public record GpsRequest(double Lat, double Lng);

/// <summary>Службова частина: стан міста, календарі, маршрутні листи, повідомлення.</summary>
public static class StaffEndpoints
{
    private static readonly string[] ScheduleStatuses = { "Scheduled", "Active", "Completed", "DayOff", "Cancelled" };

    private static int UserId(HttpContext http) => int.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static bool IsDispatch(HttpContext http) =>
        http.User.IsInRole(RoleNames.Admin) || http.User.IsInRole(RoleNames.Dispatcher);

    public static void MapStaffEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/staff").RequireAuthorization(Policies.Staff);

        g.MapGet("/stats", async (SmartWasteContext db, IOptions<RoutingOptions> opt) =>
        {
            var thr = (decimal)opt.Value.FillThresholdPct;
            var crit = (decimal)opt.Value.CriticalFillPct;
            return Results.Ok(new
            {
                districts = await db.Districts.CountAsync(),
                sites = await db.ContainerSites.CountAsync(),
                bins = await db.Points.CountAsync(b => b.Kind == "Bin"),
                needCollection = await db.Points.CountAsync(b => b.Kind == "Bin" && b.FillLevelPct >= thr),
                critical = await db.Points.CountAsync(b => b.Kind == "Bin" && b.FillLevelPct >= crit),
                avgFill = Math.Round(await db.Points.Where(b => b.Kind == "Bin").Select(b => (double?)b.FillLevelPct).AverageAsync() ?? 0, 1),
                crewsOnRoute = await db.Trips.CountAsync(t => t.Status == "Active"),
                newReports = await db.BinReports.CountAsync(r => r.Status == "New")
            });
        });

        g.MapGet("/schedules", async (DateOnly from, DateOnly to, int? userId, HttpContext http, SmartWasteContext db) =>
        {
            var only = IsDispatch(http) ? userId : UserId(http);
            var items = await db.WorkSchedules.Include(s => s.User).ThenInclude(u => u.Role).AsNoTracking()
                .Where(s => s.WorkDate >= from && s.WorkDate <= to && (only == null || s.UserId == only))
                .OrderBy(s => s.WorkDate).ThenBy(s => s.ShiftStart).ToListAsync();
            return Results.Ok(items.Select(s => new
            {
                s.ScheduleId, s.UserId, s.User.FullName, role = s.User.Role.RoleName,
                workDate = s.WorkDate,
                shiftStart = s.ShiftStart.ToString("HH:mm"),
                shiftEnd = s.ShiftEnd.ToString("HH:mm"),
                s.Status, s.Note
            }));
        });

        // Завершені рейси за період: хто їхав, скільки точок/км/хв і економія проти об'їзду всіх майданчиків
        g.MapGet("/calendar/trips", async (DateOnly from, DateOnly to, HttpContext http, SmartWasteContext db, TripService trips) =>
        {
            await trips.BackfillBaselinesAsync();
            var start = from.ToDateTime(TimeOnly.MinValue);
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var uid = UserId(http);
            var q = db.Trips.AsNoTracking().Include(t => t.Driver).Include(t => t.Loader).Include(t => t.Stops)
                .Where(t => t.Status == "Completed" && t.StartedAt >= start && t.StartedAt < end);
            if (!IsDispatch(http)) q = q.Where(t => t.DriverId == uid || t.LoaderId == uid);
            var list = await q.OrderBy(t => t.StartedAt).ToListAsync();

            var items = list.Select(t => new
            {
                t.TripId,
                date = t.StartedAt.ToString("yyyy-MM-dd"),
                startedAt = t.StartedAt,
                finishedAt = t.FinishedAt,
                driver = t.Driver.FullName,
                loader = t.Loader?.FullName,
                distanceKm = t.DistanceKm,
                stopsVisited = t.StopsVisited > 0 ? t.StopsVisited : t.Stops.Count(s => s.Kind == "Site" && s.Status == "Done"),
                stopsSkipped = t.Stops.Count(s => s.Kind == "Site" && s.Status == "Skipped"),
                stops = t.Stops.OrderBy(s => s.SequenceOrder).Select(s => new { s.Kind, s.Title, s.Status, s.ConfirmedAt }).ToList(),
                durationMin = t.DurationMin ?? (t.FinishedAt is DateTime fin ? Math.Round((decimal)(fin - t.StartedAt).TotalMinutes, 1) : (decimal?)null),
                t.BaselineStops, t.BaselineKm, t.BaselineMin, t.SavedKm, t.SavedMin
            }).ToList();

            var withBase = items.Where(i => i.SavedKm != null).ToList();
            return Results.Ok(new
            {
                items,
                totals = new
                {
                    trips = items.Count,
                    distanceKm = items.Sum(i => i.distanceKm),
                    stopsVisited = items.Sum(i => i.stopsVisited),
                    durationMin = items.Sum(i => i.durationMin ?? 0m),
                    comparedTrips = withBase.Count,
                    baselineKm = withBase.Sum(i => i.BaselineKm ?? 0m),
                    savedKm = withBase.Sum(i => i.SavedKm ?? 0m),
                    savedMin = withBase.Sum(i => i.SavedMin ?? 0m)
                }
            });
        });

        g.MapPost("/schedules", async (ScheduleRequest req, HttpContext http, SmartWasteContext db) =>
        {
            if (!IsDispatch(http) && req.UserId != UserId(http)) return Results.Forbid();
            var error = await ValidateSchedule(req, db, null);
            if (error != null) return Results.BadRequest(new { error });
            var s = new WorkSchedule();
            Fill(s, req);
            db.WorkSchedules.Add(s);
            await db.SaveChangesAsync();
            return Results.Ok(new { s.ScheduleId });
        });

        g.MapPut("/schedules/{id:int}", async (int id, ScheduleRequest req, HttpContext http, SmartWasteContext db) =>
        {
            var s = await db.WorkSchedules.FindAsync(id);
            if (s is null) return Results.NotFound();
            if (!IsDispatch(http) && (s.UserId != UserId(http) || req.UserId != UserId(http))) return Results.Forbid();
            var error = await ValidateSchedule(req, db, id);
            if (error != null) return Results.BadRequest(new { error });
            Fill(s, req);
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapDelete("/schedules/{id:int}", async (int id, HttpContext http, SmartWasteContext db) =>
        {
            var s = await db.WorkSchedules.FindAsync(id);
            if (s is null) return Results.NotFound();
            if (!IsDispatch(http) && s.UserId != UserId(http)) return Results.Forbid();
            db.WorkSchedules.Remove(s);
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapGet("/users", async (SmartWasteContext db) =>
            Results.Ok(await db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.FullName)
                .Select(u => new { u.UserId, u.FullName, role = u.Role.RoleName }).ToListAsync()))
            .RequireAuthorization(Policies.Dispatch);

        // Картки працівників для диспетчера: контакти, стан зараз, зміна, поточний рейс, статистика, графік на тиждень
        g.MapGet("/workers", async (SmartWasteContext db, TripService trips) =>
        {
            var staff = await db.Users.AsNoTracking()
                .Where(u => u.Role.RoleName == RoleNames.Driver || u.Role.RoleName == RoleNames.Loader)
                .OrderBy(u => u.Role.RoleName).ThenBy(u => u.FullName)
                .Select(u => new { u.UserId, u.FullName, u.Login, u.Email, u.Phone, u.IsActive, role = u.Role.RoleName })
                .ToListAsync();
            var ids = staff.Select(u => u.UserId).ToList();

            var today = DateOnly.FromDateTime(DateTime.Today);
            var weekEnd = today.AddDays(7);
            var shifts = await db.WorkSchedules.AsNoTracking()
                .Where(s => ids.Contains(s.UserId) && s.WorkDate >= today && s.WorkDate <= weekEnd && s.Status != "Cancelled")
                .OrderBy(s => s.WorkDate).ThenBy(s => s.ShiftStart).ToListAsync();

            var finished = await db.Trips.AsNoTracking()
                .Include(t => t.Driver).Include(t => t.Loader).Include(t => t.Stops)
                .Where(t => t.Status == "Completed" &&
                            (ids.Contains(t.DriverId) || (t.LoaderId != null && ids.Contains(t.LoaderId.Value))))
                .OrderByDescending(t => t.FinishedAt)
                .ToListAsync();

            // Графік за останні 14 днів (історія) + наступні 7
            var histFrom = today.AddDays(-14);
            var allShifts = await db.WorkSchedules.AsNoTracking()
                .Where(s => ids.Contains(s.UserId) && s.WorkDate >= histFrom && s.WorkDate <= weekEnd && s.Status != "Cancelled")
                .OrderByDescending(s => s.WorkDate).ThenBy(s => s.ShiftStart)
                .ToListAsync();

            var active = await trips.GetActiveAsync();

            var list = staff.Select(u =>
            {
                var trip = active.FirstOrDefault(t => t.DriverId == u.UserId || t.LoaderId == u.UserId);
                var mineUpcoming = shifts.Where(s => s.UserId == u.UserId).ToList();
                var mineHist = allShifts.Where(s => s.UserId == u.UserId).ToList();
                var todayShift = mineUpcoming.FirstOrDefault(s => s.WorkDate == today)
                    ?? mineHist.FirstOrDefault(s => s.WorkDate == today);
                var past = finished.Where(t => t.DriverId == u.UserId || t.LoaderId == u.UserId).ToList();

                object? tripInfo = null;
                if (trip != null)
                {
                    var cur = TripService.Current(trip);
                    var (lat, lng) = trips.Position(trip, cur);
                    var mate = trip.DriverId == u.UserId ? trip.Loader : trip.Driver;
                    var etas = trips.Etas(trip);
                    tripInfo = new
                    {
                        trip.TripId,
                        asDriver = trip.DriverId == u.UserId,
                        partner = mate?.FullName,
                        partnerPhone = mate?.Phone,
                        startedAt = trip.StartedAt,
                        legStartedAt = trip.LegStartedAt,
                        trip.DistanceKm,
                        live = trips.IsLive(trip),
                        lastSeenAt = trip.LastSeenAt,
                        position = new { lat, lng },
                        current = cur?.Title,
                        currentStatus = cur?.Status,
                        etaMinutes = cur != null && etas.TryGetValue(cur.StopId, out var m) ? m : (double?)null,
                        sitesDone = trip.Stops.Count(s => s.Kind == "Site" && s.Status == "Done"),
                        sitesLeft = trip.Stops.Count(s => s.Kind == "Site" && s.Status is "Pending" or "Arrived"),
                        progress = cur is null ? 1 : trips.Progress(trip, cur),
                        stops = trip.Stops.OrderBy(s => s.SequenceOrder).Select(s => new
                        {
                            s.StopId, s.SequenceOrder, s.Kind, s.Title, s.Status,
                            confirmedAt = s.ConfirmedAt,
                            etaMinutes = etas.TryGetValue(s.StopId, out var em) ? em : (double?)null
                        })
                    };
                }

                var status = trip != null ? "OnRoute"
                    : !u.IsActive ? "Inactive"
                    : todayShift?.Status == "DayOff" ? "DayOff"
                    : todayShift != null ? "Available"
                    : "NoShift";

                // Останні завершені рейси (до 12) — детальна історія
                var recentTrips = past.Take(12).Select(t =>
                {
                    var asDriver = t.DriverId == u.UserId;
                    var partner = asDriver ? t.Loader?.FullName : t.Driver.FullName;
                    return new
                    {
                        t.TripId,
                        asDriver,
                        partner,
                        startedAt = t.StartedAt,
                        finishedAt = t.FinishedAt,
                        distanceKm = t.DistanceKm,
                        sitesDone = t.Stops.Count(s => s.Kind == "Site" && s.Status == "Done"),
                        sitesSkipped = t.Stops.Count(s => s.Kind == "Site" && s.Status == "Skipped"),
                        durationMin = t.FinishedAt is DateTime fin
                            ? Math.Round((fin - t.StartedAt).TotalMinutes, 0)
                            : (double?)null
                    };
                }).ToList();

                return new
                {
                    u.UserId, u.FullName, u.role, u.Login, u.Email, u.Phone, u.IsActive,
                    status,
                    todayShift = todayShift == null ? null : new
                    {
                        start = todayShift.ShiftStart.ToString("HH:mm"),
                        end = todayShift.ShiftEnd.ToString("HH:mm"),
                        todayShift.Status, todayShift.Note
                    },
                    trip = tripInfo,
                    stats = new
                    {
                        tripsCompleted = past.Count,
                        totalKm = Math.Round(past.Sum(t => (double)t.DistanceKm), 1),
                        sitesServed = past.Sum(t => t.Stops.Count(s => s.Kind == "Site" && s.Status == "Done")),
                        lastTripAt = past.Count > 0 ? past.Max(t => t.FinishedAt) : null
                    },
                    upcoming = mineUpcoming.Select(s => new
                    {
                        workDate = s.WorkDate,
                        start = s.ShiftStart.ToString("HH:mm"),
                        end = s.ShiftEnd.ToString("HH:mm"),
                        s.Status, s.Note
                    }),
                    // Історія змін за 14 днів
                    recentShifts = mineHist.Where(s => s.WorkDate < today).Take(14).Select(s => new
                    {
                        workDate = s.WorkDate,
                        start = s.ShiftStart.ToString("HH:mm"),
                        end = s.ShiftEnd.ToString("HH:mm"),
                        s.Status, s.Note
                    }),
                    recentTrips
                };
            }).ToList();

            return Results.Ok(list);
        }).RequireAuthorization(Policies.Dispatch);

        // Водії/вантажники, доступні для старту рейсу
        g.MapGet("/crew", async (SmartWasteContext db) =>
        {
            var busyDrivers = await db.Trips.Where(t => t.Status == "Active").Select(t => t.DriverId).ToListAsync();
            var busyLoaders = await db.Trips.Where(t => t.Status == "Active" && t.LoaderId != null)
                .Select(t => t.LoaderId!.Value).ToListAsync();
            var drivers = await db.Users.AsNoTracking()
                .Where(u => u.IsActive && u.Role.RoleName == RoleNames.Driver && !busyDrivers.Contains(u.UserId))
                .OrderBy(u => u.FullName)
                .Select(u => new { u.UserId, u.FullName }).ToListAsync();
            var loaders = await db.Users.AsNoTracking()
                .Where(u => u.IsActive && u.Role.RoleName == RoleNames.Loader && !busyLoaders.Contains(u.UserId))
                .OrderBy(u => u.FullName)
                .Select(u => new { u.UserId, u.FullName }).ToListAsync();
            return Results.Ok(new { drivers, loaders });
        });

        // ---------- Рейси ----------
        g.MapGet("/trips", async (HttpContext http, TripService trips) =>
        {
            var me = UserId(http);
            var list = (await trips.GetActiveAsync())
                .Where(t => IsDispatch(http) || t.DriverId == me || t.LoaderId == me);
            return Results.Ok(list.Select(t => TripView.Make(t, trips, true)));
        });

        g.MapPost("/trips/start", async (StartTripRequest req, HttpContext http, SmartWasteContext db, TripService trips) =>
        {
            var me = UserId(http);
            int driverId;
            int? loaderId = req.LoaderId;

            if (IsDispatch(http))
            {
                driverId = req.DriverId ?? 0;
                if (driverId == 0) return Results.BadRequest(new { error = "Оберіть водія" });
            }
            else if (http.User.IsInRole(RoleNames.Driver))
            {
                driverId = me;
                loaderId = req.LoaderId;
            }
            else return Results.Forbid();

            return await Locked(async () =>
            {
                var (_, error) = await trips.StartAsync(driverId, loaderId);
                return error is null ? Results.Ok() : Results.BadRequest(new { error });
            });
        });

        g.MapPost("/trips/{tripId:int}/stops/{stopId:int}/confirm",
            async (int tripId, int stopId, ConfirmRequest req, HttpContext http, SmartWasteContext db, TripService trips) =>
        {
            var trip = await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.TripId == tripId);
            if (trip is null) return Results.NotFound();
            if (!IsDispatch(http) && trip.DriverId != UserId(http) && trip.LoaderId != UserId(http))
                return Results.Forbid();
            return await Locked(async () =>
            {
                var error = await trips.ConfirmAsync(tripId, stopId, req.Collected);
                return error is null ? Results.Ok() : Results.BadRequest(new { error });
            });
        });

        g.MapPost("/trips/{id:int}/unload", async (int id, HttpContext http, SmartWasteContext db, TripService trips) =>
        {
            var trip = await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.TripId == id);
            if (trip is null) return Results.NotFound();
            if (!IsDispatch(http) && trip.DriverId != UserId(http)) return Results.Forbid();
            return await Locked(async () =>
            {
                var error = await trips.GoUnloadAsync(id);
                return error is null ? Results.Ok() : Results.BadRequest(new { error });
            });
        });

        g.MapPost("/trips/{id:int}/gps", async (int id, GpsRequest req, HttpContext http, SmartWasteContext db, TripService trips) =>
        {
            var trip = await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.TripId == id);
            if (trip is null) return Results.NotFound();
            if (trip.DriverId != UserId(http) && !IsDispatch(http)) return Results.Forbid();
            if (req.Lat is < -90 or > 90 || req.Lng is < -180 or > 180)
                return Results.BadRequest(new { error = "Некоректні координати" });
            return await Locked(async () =>
            {
                var error = await trips.UpdateGpsAsync(id, req.Lat, req.Lng);
                return error is null ? Results.Ok() : Results.BadRequest(new { error });
            });
        });

        // Видалення запису з історії (лише завершених/скасованих рейсів; зупинки видаляються каскадом)
        g.MapDelete("/trips/{id:int}", async (int id, SmartWasteContext db) =>
        {
            var trip = await db.Trips.FirstOrDefaultAsync(t => t.TripId == id);
            if (trip is null) return Results.NotFound();
            if (trip.Status == "Active") return Results.BadRequest(new { error = "Активний рейс не можна видалити — спочатку скасуйте його" });
            db.Trips.Remove(trip);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Policies.Dispatch);

        g.MapPost("/trips/{id:int}/cancel", async (int id, TripService trips) =>
            await Locked(async () => await trips.CancelAsync(id) ? Results.Ok() : Results.NotFound()))
            .RequireAuthorization(Policies.Dispatch);

        // ---------- Сповіщення ----------
        g.MapGet("/alerts", async (SmartWasteContext db, IOptions<RoutingOptions> opt) =>
        {
            var thr = (decimal)opt.Value.FillThresholdPct;
            var crit = (decimal)opt.Value.CriticalFillPct;
            var full = await db.Points.AsNoTracking().Where(b => b.Kind == "Bin" && b.FillLevelPct >= thr)
                .OrderByDescending(b => b.FillLevelPct)
                .Select(b => new
                {
                    binId = b.PointId, b.WasteType, fillLevelPct = b.FillLevelPct ?? 0, critical = (b.FillLevelPct ?? 0) >= crit,
                    Address = b.Site.Street.StreetName + ", " + b.Site.Building,
                    b.Site.Street.District.DistrictName
                }).ToListAsync();
            var sensors = await db.Points.AsNoTracking().Where(b => b.Kind == "Bin")
                .Where(b => b.BatteryLevel < 20 || b.SensorStatus != "Active")
                .Select(b => new
                {
                    SensorId = b.PointId, b.SerialNumber, b.BatteryLevel, Status = b.SensorStatus,
                    Address = b.Site.Street.StreetName + ", " + b.Site.Building
                })
                .ToListAsync();
            var reports = await db.BinReports.AsNoTracking().Where(r => r.Status == "New")
                .OrderBy(r => r.CreatedAt)
                .Select(r => new { r.ReportId, r.BinId, r.Comment, r.CreatedAt, r.Bin.FillLevelPct, Address = r.Bin.Site.Street.StreetName + ", " + r.Bin.Site.Building })
                .ToListAsync();
            return Results.Ok(new { fullBins = full, sensorIssues = sensors, reports });
        });

        g.MapPost("/reports/{id:int}/review", async (int id, ReviewRequest req, SmartWasteContext db, TripService trips) =>
            await Locked(async () =>
            {
                var r = await db.BinReports.Include(x => x.Bin)
                    .FirstOrDefaultAsync(x => x.ReportId == id);
                if (r is null) return Results.NotFound();
                r.Status = req.Accept ? "Accepted" : "Rejected";
                if (req.Accept) { r.Bin.FillLevelPct = 100; r.Bin.UpdatedAt = DateTime.Now; }
                await db.SaveChangesAsync();
                if (req.Accept) await trips.InsertCriticalAsync();
                return Results.Ok();
            })).RequireAuthorization(Policies.Dispatch);

        g.MapPost("/simulate", async (SmartWasteContext db, IConfiguration cfg, TripService trips) =>
        {
            if (!cfg.GetValue<bool>("Simulation:Enabled")) return Results.NotFound();
            return await Locked(async () =>
            {
                var updated = await trips.RandomizeBinsAsync();
                return Results.Ok(new { updated });
            });
        }).RequireAuthorization(Policies.Dispatch);
    }

    private static async Task<IResult> Locked(Func<Task<IResult>> action)
    {
        await TripService.Gate.WaitAsync();
        try { return await action(); }
        finally { TripService.Gate.Release(); }
    }

    private static void Fill(WorkSchedule s, ScheduleRequest r)
    {
        s.UserId = r.UserId; s.WorkDate = r.WorkDate;
        s.ShiftStart = r.ShiftStart; s.ShiftEnd = r.ShiftEnd;
        s.Status = r.Status ?? "Scheduled"; s.Note = r.Note?.Trim();
    }

    private static async Task<string?> ValidateSchedule(ScheduleRequest req, SmartWasteContext db, int? excludeId)
    {
        if (req.ShiftEnd <= req.ShiftStart) return "Кінець має бути пізніше за початок";
        if (req.Status != null && !ScheduleStatuses.Contains(req.Status)) return "Невідомий статус";
        if (req.Note?.Length > 250) return "Опис задовгий (до 250 символів)";
        if (!await db.Users.AnyAsync(u => u.UserId == req.UserId)) return "Працівника не знайдено";
        if (req.Status == "Cancelled") return null;
        var overlap = await db.WorkSchedules.AnyAsync(s =>
            s.UserId == req.UserId && s.WorkDate == req.WorkDate && s.Status != "Cancelled" &&
            (excludeId == null || s.ScheduleId != excludeId) &&
            s.ShiftStart < req.ShiftEnd && req.ShiftStart < s.ShiftEnd);
        return overlap ? "На цей час уже є запис" : null;
    }
}
