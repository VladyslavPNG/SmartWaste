using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SmartWaste.Data;

namespace SmartWaste.Endpoints;

public record TelemetryRequest(string SerialNumber, decimal FillLevelPct, decimal? BatteryLevel);

/// <summary>
/// Прийом телеметрії від IoT-датчиків. Датчик надсилає POST /api/iot/telemetry
/// із заголовком X-Api-Key та JSON: { "serialNumber": "...", "fillLevelPct": 81.5, "batteryLevel": 90 }.
/// Можна надсилати пакет — масив таких об'єктів на /api/iot/telemetry/batch.
/// </summary>
public static class IoTEndpoints
{
    public static void MapIoTEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/iot");

        g.MapPost("/telemetry", async (TelemetryRequest req, HttpContext http, SmartWasteContext db, IConfiguration cfg) =>
        {
            if (!KeyOk(http, cfg)) return Results.Unauthorized();
            var (ok, error) = await Apply(req, db);
            if (!ok) return Results.BadRequest(new { error });
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapPost("/telemetry/batch", async (List<TelemetryRequest> items, HttpContext http, SmartWasteContext db, IConfiguration cfg) =>
        {
            if (!KeyOk(http, cfg)) return Results.Unauthorized();
            var errors = new List<string>();
            foreach (var r in items)
            {
                var (ok, error) = await Apply(r, db);
                if (!ok) errors.Add($"{r.SerialNumber}: {error}");
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { accepted = items.Count - errors.Count, errors });
        });
    }

    private static bool KeyOk(HttpContext http, IConfiguration cfg)
    {
        var expected = cfg["IoT:ApiKey"] ?? "";
        var given = http.Request.Headers["X-Api-Key"].ToString();
        return expected.Length > 0 &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));
    }

    private static async Task<(bool, string?)> Apply(TelemetryRequest r, SmartWasteContext db)
    {
        if (r.FillLevelPct is < 0 or > 100) return (false, "fillLevelPct має бути від 0 до 100");
        if (r.BatteryLevel is < 0 or > 100) return (false, "batteryLevel має бути від 0 до 100");
        var bin = await db.Points.FirstOrDefaultAsync(b => b.Kind == "Bin" && b.SerialNumber == r.SerialNumber);
        if (bin is null) return (false, "Датчик не зареєстровано");
        if (bin.SensorStatus != "Active") return (false, "Датчик неактивний");
        // Майданчик обслуговується в активному рейсі (бригада прибула або вже вивезла) —
        // старе показання датчика не повинно повертати заповненість назад.
        if (bin.SiteId != null && await db.TripStops.AnyAsync(s => s.SiteId == bin.SiteId &&
                (s.Status == "Arrived" || s.Status == "Done") && s.Trip.Status == "Active"))
        {
            bin.UpdatedAt = DateTime.Now;
            if (r.BatteryLevel.HasValue) bin.BatteryLevel = (int)Math.Round(r.BatteryLevel.Value);
            return (true, null);
        }
        bin.FillLevelPct = Math.Round(r.FillLevelPct, 2);
        bin.UpdatedAt = DateTime.Now;
        if (r.BatteryLevel.HasValue) bin.BatteryLevel = (int)Math.Round(r.BatteryLevel.Value);
        return (true, null);
    }
}
