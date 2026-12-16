using Microsoft.EntityFrameworkCore;
using SmartWaste.Data;
using SmartWaste.Models;
using SmartWaste.Services;

namespace SmartWaste.Endpoints;

public record UserRequest(string FullName, string Login, string Email, string? Phone, int RoleId, string? Password, bool IsActive);
public record DistrictRequest(string DistrictName, decimal? Population);
public record SiteRequest(int DistrictId, string Street, string Building, decimal Latitude, decimal Longitude);
public record BinRequest(int SiteId, string WasteType, decimal VolumeCapacity, decimal? Latitude, decimal? Longitude);
public record PointRequest(string Kind, string Title, decimal Latitude, decimal Longitude, bool IsActive, bool IsDefault);

/// <summary>Адміністрування: працівники, райони, майданчики, баки (без сміттєвозів).</summary>
public static class AdminEndpoints
{
    private static IResult Bad(string error) => Results.BadRequest(new { error });

    public static void MapAdminEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin").RequireAuthorization(Policies.Admin);

        g.MapGet("/data", async (SmartWasteContext db) => Results.Ok(new
        {
            roles = await db.Roles.AsNoTracking().OrderBy(r => r.RoleId).Select(r => new { r.RoleId, r.RoleName }).ToListAsync(),
            users = await db.Users.AsNoTracking().OrderBy(u => u.FullName)
                .Select(u => new { u.UserId, u.FullName, u.Login, u.Email, u.Phone, u.RoleId, u.Role.RoleName, u.IsActive }).ToListAsync(),
            districts = await db.Districts.AsNoTracking().OrderBy(d => d.DistrictId)
                .Select(d => new { d.DistrictId, d.DistrictName, d.Population }).ToListAsync(),
            sites = await db.ContainerSites.AsNoTracking().OrderBy(s => s.Street.StreetName).ThenBy(s => s.Building)
                .Select(s => new
                {
                    s.SiteId, districtId = s.Street.DistrictId, street = s.Street.StreetName, building = s.Building,
                    address = s.Street.StreetName + ", " + s.Building, s.Latitude, s.Longitude
                }).ToListAsync(),
            bins = await db.Points.AsNoTracking().Where(b => b.Kind == "Bin").OrderBy(b => b.PointId)
                .Select(b => new { binId = b.PointId, b.SiteId, b.WasteType, b.VolumeCapacity, b.Latitude, b.Longitude, b.SerialNumber, fillLevelPct = b.FillLevelPct ?? 0 }).ToListAsync(),
            points = await db.Points.AsNoTracking().Where(p => p.Kind == "Depot" || p.Kind == "Dump")
                .OrderBy(p => p.Kind).ThenByDescending(p => p.IsDefault).ThenBy(p => p.Title)
                .Select(p => new { p.PointId, p.Kind, p.Title, p.Latitude, p.Longitude, p.IsActive, p.IsDefault }).ToListAsync()
        }));

        g.MapPost("/users", async (UserRequest r, SmartWasteContext db) =>
        {
            if ((r.Password ?? "").Length < 6) return Bad("Пароль: щонайменше 6 символів");
            var u = new User();
            var error = await ApplyUser(u, r, db);
            if (error != null) return Bad(error);
            db.Users.Add(u);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
        g.MapPut("/users/{id:int}", async (int id, UserRequest r, HttpContext http, SmartWasteContext db) =>
        {
            var u = await db.Users.FindAsync(id);
            if (u is null) return Results.NotFound();
            var self = http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value == id.ToString();
            if (self && (!r.IsActive || r.RoleId != u.RoleId)) return Bad("Не можна вимкнути себе або змінити власну роль");
            if (!string.IsNullOrEmpty(r.Password) && r.Password.Length < 6) return Bad("Пароль: щонайменше 6 символів");
            if ((r.RoleId != u.RoleId || !r.IsActive) &&
                await db.Trips.AnyAsync(t => t.Status == "Active" && (t.DriverId == id || t.LoaderId == id)))
                return Bad("Працівник зараз у активному рейсі");
            var error = await ApplyUser(u, r, db);
            if (error != null) return Bad(error);
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapDelete("/users/{id:int}", async (int id, HttpContext http, SmartWasteContext db) =>
        {
            var u = await db.Users.FindAsync(id);
            if (u is null) return Results.NotFound();
            var self = http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value == id.ToString();
            if (self) return Bad("Не можна видалити власний акаунт");
            if (await db.Trips.AnyAsync(t => t.Status == "Active" && (t.DriverId == id || t.LoaderId == id)))
                return Bad("Працівник зараз у активному рейсі — спочатку завершіть або скасуйте рейс");
            // Історичні рейси: відв’язуємо, щоб не ламати FK (водій/вантажник потрібні для звітності)
            if (await db.Trips.AnyAsync(t => t.DriverId == id || t.LoaderId == id))
                return Bad("Є історія рейсів на цьому працівнику. Вимкніть доступ (IsActive), замість видалення");
            await db.WorkSchedules.Where(s => s.UserId == id).ExecuteDeleteAsync();
            db.Users.Remove(u);
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapPost("/districts", async (DistrictRequest r, SmartWasteContext db) => await SaveDistrict(null, r, db));
        g.MapPut("/districts/{id:int}", async (int id, DistrictRequest r, SmartWasteContext db) => await SaveDistrict(id, r, db));
        g.MapDelete("/districts/{id:int}", async (int id, SmartWasteContext db) =>
        {
            if (await db.ContainerSites.AnyAsync(s => s.Street.DistrictId == id)) return Bad("У районі є майданчики");
            await db.Streets.Where(st => st.DistrictId == id).ExecuteDeleteAsync();
            await db.Districts.Where(d => d.DistrictId == id).ExecuteDeleteAsync();
            return Results.Ok();
        });

        g.MapPost("/sites", async (SiteRequest r, SmartWasteContext db) => await SaveSite(null, r, db));
        g.MapPut("/sites/{id:int}", async (int id, SiteRequest r, SmartWasteContext db) => await SaveSite(id, r, db));
        g.MapDelete("/sites/{id:int}", async (int id, SmartWasteContext db) =>
        {
            if (await db.Points.AnyAsync(b => b.Kind == "Bin" && b.SiteId == id)) return Bad("Спершу видаліть баки цього майданчика");
            await db.ContainerSites.Where(s => s.SiteId == id).ExecuteDeleteAsync();
            await db.Streets.Where(st => !st.Sites.Any()).ExecuteDeleteAsync();   // прибираємо вулиці без майданчиків
            return Results.Ok();
        });

        g.MapPost("/bins", async (BinRequest r, SmartWasteContext db) =>
        {
            var error = await CheckBin(r, db);
            if (error != null) return Bad(error);
            var site = await db.ContainerSites.AsNoTracking().FirstAsync(x => x.SiteId == r.SiteId);
            db.Points.Add(new Point
            {
                Kind = "Bin",
                SiteId = r.SiteId, WasteType = r.WasteType, VolumeCapacity = (int)Math.Round(r.VolumeCapacity),
                // Бак завжди стоїть на місці свого майданчика: координати беруться з нього
                Latitude = site.Latitude, Longitude = site.Longitude,
                FillLevelPct = FillGenerator.Next(), UpdatedAt = DateTime.Now,
                SerialNumber = "SN-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
                BatteryLevel = 100, SensorStatus = "Active", IsActive = true, IsDefault = false
            });
            await db.SaveChangesAsync();
            return Results.Ok();
        });
        g.MapPut("/bins/{id:int}", async (int id, BinRequest r, SmartWasteContext db) =>
        {
            var b = await db.Points.FindAsync(id);
            if (b is null || b.Kind != "Bin") return Results.NotFound();
            var error = await CheckBin(r, db);
            if (error != null) return Bad(error);
            b.SiteId = r.SiteId; b.WasteType = r.WasteType; b.VolumeCapacity = (int)Math.Round(r.VolumeCapacity);
            var site = await db.ContainerSites.AsNoTracking().FirstAsync(x => x.SiteId == r.SiteId);
            b.Latitude = site.Latitude; b.Longitude = site.Longitude;   // бак стоїть на місці майданчика
            await db.SaveChangesAsync();
            return Results.Ok();
        });
        g.MapDelete("/bins/{id:int}", async (int id, SmartWasteContext db) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.BinReports.Where(x => x.BinId == id).ExecuteDeleteAsync();
            await db.Points.Where(x => x.PointId == id && x.Kind == "Bin").ExecuteDeleteAsync();
            await tx.CommitAsync();
            return Results.Ok();
        });

        g.MapPost("/points", async (PointRequest r, SmartWasteContext db) => await SavePoint(null, r, db));
        g.MapPut("/points/{id:int}", async (int id, PointRequest r, SmartWasteContext db) => await SavePoint(id, r, db));
        g.MapDelete("/points/{id:int}", async (int id, SmartWasteContext db) =>
        {
            var pt = await db.Points.FindAsync(id);
            if (pt is null) return Results.NotFound();
            if (pt.IsDefault && pt.IsActive)
            {
                var other = await db.Points.AnyAsync(x => x.PointId != id && x.Kind == pt.Kind && x.IsActive);
                if (!other) return Bad("Має лишитися хоча б одна активна точка типу «" + pt.Kind + "»");
            }
            db.Points.Remove(pt);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static async Task<IResult> SavePoint(int? id, PointRequest r, SmartWasteContext db)
    {
        var kind = (r.Kind ?? "").Trim();
        if (kind is not ("Depot" or "Dump")) return Bad("Тип: Depot (депо) або Dump (звалище)");
        var title = (r.Title ?? "").Trim();
        if (title.Length == 0) return Bad("Вкажіть назву точки");
        if (title.Length > 200) return Bad("Назва задовга");
        if (r.Latitude is < -90 or > 90 || r.Longitude is < -180 or > 180) return Bad("Некоректні координати");
        var pt = id is null ? new Point() : await db.Points.FindAsync(id.Value);
        if (pt is null) return Results.NotFound();
        if (id is not null && pt.Kind == "Bin") return Bad("Це бак — редагуйте в розділі «Баки»");

        pt.Kind = kind;
        pt.Title = title;
        pt.Latitude = r.Latitude;
        pt.Longitude = r.Longitude;
        pt.IsActive = r.IsActive;
        pt.IsDefault = r.IsDefault;
        pt.SiteId = null;
        pt.WasteType = null;
        pt.VolumeCapacity = null;
        pt.FillLevelPct = null;
        pt.UpdatedAt = null;
        pt.SerialNumber = null;
        pt.BatteryLevel = null;
        pt.SensorStatus = null;
        if (id is null) db.Points.Add(pt);
        await db.SaveChangesAsync();

        if (pt.IsDefault && pt.IsActive)
        {
            await db.Points.Where(x => x.Kind == pt.Kind && x.PointId != pt.PointId && x.IsDefault)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, false));
        }
        if (!pt.IsActive || !pt.IsDefault)
        {
            var hasDefault = await db.Points.AnyAsync(x => x.Kind == pt.Kind && x.IsActive && x.IsDefault);
            if (!hasDefault)
            {
                var next = await db.Points.Where(x => x.Kind == pt.Kind && x.IsActive && x.PointId != pt.PointId)
                    .OrderBy(x => x.PointId).FirstOrDefaultAsync();
                if (next != null) { next.IsDefault = true; await db.SaveChangesAsync(); }
            }
        }
        return Results.Ok();
    }

    private static async Task<string?> ApplyUser(User u, UserRequest r, SmartWasteContext db)
    {
        var login = (r.Login ?? "").Trim();
        var email = (r.Email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(r.FullName) || login.Length < 3 || !email.Contains('@'))
            return "Вкажіть ПІБ, логін (від 3 символів) та email";
        if (!await db.Roles.AnyAsync(x => x.RoleId == r.RoleId)) return "Невідома роль";
        if (await db.Users.AnyAsync(x => x.UserId != u.UserId &&
                (x.Login == login || x.Email == login || x.Login == email || x.Email == email)))
            return "Такий логін або email уже зайнятий";
        u.FullName = r.FullName.Trim(); u.Login = login; u.Email = email;
        u.Phone = r.Phone?.Trim(); u.RoleId = r.RoleId; u.IsActive = r.IsActive;
        if (!string.IsNullOrEmpty(r.Password)) u.PasswordHash = PasswordHasher.Hash(r.Password);
        return null;
    }

    private static async Task<IResult> SaveDistrict(int? id, DistrictRequest r, SmartWasteContext db)
    {
        var d = id is null ? new District() : await db.Districts.FindAsync(id.Value);
        if (d is null) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(r.DistrictName)) return Bad("Вкажіть назву району");
        if (await db.Districts.AnyAsync(x => x.DistrictId != d.DistrictId && x.DistrictName == r.DistrictName.Trim()))
            return Bad("Район із такою назвою вже є");
        d.DistrictName = r.DistrictName.Trim();
        d.Population = r.Population.HasValue ? (int)Math.Clamp(Math.Round(r.Population.Value), 0, int.MaxValue) : null;
        if (id is null) db.Districts.Add(d);
        await db.SaveChangesAsync();
        return Results.Ok();
    }

    private static async Task<IResult> SaveSite(int? id, SiteRequest r, SmartWasteContext db)
    {
        var s = id is null ? new ContainerSite() : await db.ContainerSites.FindAsync(id.Value);
        if (s is null) return Results.NotFound();
        var streetName = (r.Street ?? "").Trim();
        var building = (r.Building ?? "").Trim();
        if (streetName.Length == 0 || building.Length == 0) return Bad("Вкажіть вулицю та номер будинку");
        if (streetName.Length > 120 || building.Length > 30) return Bad("Назва вулиці або номер будинку задовгі");
        if (!await db.Districts.AnyAsync(d => d.DistrictId == r.DistrictId)) return Bad("Оберіть район");
        if (r.Latitude is < -90 or > 90 || r.Longitude is < -180 or > 180) return Bad("Некоректні координати");
        // Вулицю шукаємо в районі; якщо такої ще немає — створюємо
        var street = await db.Streets.FirstOrDefaultAsync(x => x.DistrictId == r.DistrictId && x.StreetName == streetName);
        if (street is null)
        {
            street = new Street { DistrictId = r.DistrictId, StreetName = streetName };
            db.Streets.Add(street);
        }
        s.Street = street; s.Building = building;
        s.Latitude = r.Latitude; s.Longitude = r.Longitude;
        if (id is null) db.ContainerSites.Add(s);
        await db.SaveChangesAsync();
        // Баки стоять там само, де майданчик: при перенесенні майданчика переносимо й баки
        var siteId = s.SiteId; var la = s.Latitude; var lo = s.Longitude;
        await db.Points.Where(b => b.Kind == "Bin" && b.SiteId == siteId)
            .ExecuteUpdateAsync(x => x.SetProperty(b => b.Latitude, la).SetProperty(b => b.Longitude, lo));
        await db.Streets.Where(st => !st.Sites.Any()).ExecuteDeleteAsync();   // стара вулиця, якщо майданчик перенесли
        return Results.Ok();
    }

    private static async Task<string?> CheckBin(BinRequest r, SmartWasteContext db)
    {
        if (!await db.ContainerSites.AnyAsync(s => s.SiteId == r.SiteId)) return "Оберіть майданчик";
        if (r.VolumeCapacity <= 0 || r.VolumeCapacity > 100000) return "Об'єм має бути від 1 до 100000 л";
        if (string.IsNullOrWhiteSpace(r.WasteType)) return "Вкажіть тип відходів";
        return null;
    }
}
