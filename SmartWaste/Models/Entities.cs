namespace SmartWaste.Models;

// Сутності відповідають таблицям SmartWasteDB (див. Database/01_create_db.sql)

public class Role
{
    public int RoleId { get; set; }
    public string RoleName { get; set; } = "";
    public string? Permissions { get; set; }   // перелік прав ролі
    public List<User> Users { get; set; } = new();
}

public class User
{
    public int UserId { get; set; }
    public int RoleId { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? Phone { get; set; }
    public string Login { get; set; } = "";
    public bool IsActive { get; set; } = true;

    public Role Role { get; set; } = null!;
    public List<WorkSchedule> WorkSchedules { get; set; } = new();
}

public class WorkSchedule
{
    public int ScheduleId { get; set; }
    public int UserId { get; set; }
    public DateOnly WorkDate { get; set; }
    public TimeOnly ShiftStart { get; set; }
    public TimeOnly ShiftEnd { get; set; }
    public string Status { get; set; } = "Scheduled";
    public string? Note { get; set; }

    public User User { get; set; } = null!;
}

/// <summary>Маршрутний лист: водій (+ вантажник), GPS, без сміттєвоза.</summary>
public class Trip
{
    public int TripId { get; set; }
    public int DriverId { get; set; }
    public int? LoaderId { get; set; }
    public string Status { get; set; } = "Active";
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DateTime LegStartedAt { get; set; }
    public decimal FromLatitude { get; set; }
    public decimal FromLongitude { get; set; }
    public decimal? LastLatitude { get; set; }
    public decimal? LastLongitude { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public decimal DistanceKm { get; set; }

    // --- підсумок рейсу (заповнюється при завершенні) ---
    /// <summary>Скільки майданчиків реально вивезено.</summary>
    public int StopsVisited { get; set; }
    /// <summary>Фактичний час рейсу, хв (FinishedAt − StartedAt).</summary>
    public decimal? DurationMin { get; set; }
    /// <summary>Порівняння «об'їхати ВСІ майданчики»: скільки їх було, км і хв (фіксується на старті рейсу).</summary>
    public int? BaselineStops { get; set; }
    public decimal? BaselineKm { get; set; }
    public decimal? BaselineMin { get; set; }
    /// <summary>Економія: BaselineKm − DistanceKm; BaselineMin − розрахунковий час фактичного рейсу.</summary>
    public decimal? SavedKm { get; set; }
    public decimal? SavedMin { get; set; }

    public User Driver { get; set; } = null!;
    public User? Loader { get; set; }
    public List<TripStop> Stops { get; set; } = new();
}

public class TripStop
{
    public int StopId { get; set; }
    public int TripId { get; set; }
    public int SequenceOrder { get; set; }
    public string Kind { get; set; } = "Site"; // Site | Dump | Depot
    public int? SiteId { get; set; }
    public string Title { get; set; } = "";
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public string Status { get; set; } = "Pending";
    public string? FillSnapshot { get; set; }
    public DateTime? ConfirmedAt { get; set; }

    public Trip Trip { get; set; } = null!;
}

public class BinReport
{
    public int ReportId { get; set; }
    /// <summary>PointId бака (Kind = Bin).</summary>
    public int BinId { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Status { get; set; } = "New";

    public Point Bin { get; set; } = null!;
}

public class District
{
    public int DistrictId { get; set; }
    public string DistrictName { get; set; } = "";
    public int? Population { get; set; }

    public List<Street> Streets { get; set; } = new();
}

public class Street
{
    public int StreetId { get; set; }
    public int DistrictId { get; set; }
    public string StreetName { get; set; } = "";

    public District District { get; set; } = null!;
    public List<ContainerSite> Sites { get; set; } = new();
}

public class ContainerSite
{
    public int SiteId { get; set; }
    public int StreetId { get; set; }
    public string Building { get; set; } = "";   // будинок або орієнтир
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }

    public Street Street { get; set; } = null!;
    public List<Point> Bins { get; set; } = new();

    /// <summary>«вул. Соборна, 15». У колонку не відображається; для запитів до БД складайте рядок із Street.StreetName + ", " + Building.</summary>
    public string Address => Street == null ? Building : $"{Street.StreetName}, {Building}";
}




/// <summary>
/// Точка на мапі: бак (Bin), депо (Depot) або звалище (Dump).
/// Для Depot/Dump використовуються лише PointId, Kind, Title, Latitude, Longitude, IsDefault, IsActive.
/// </summary>
public class Point
{
    public int PointId { get; set; }
    /// <summary>Bin | Depot | Dump</summary>
    public string Kind { get; set; } = "Bin";
    public int? SiteId { get; set; }
    public string? Title { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    // --- лише для Bin ---
    public string? WasteType { get; set; }
    public int? VolumeCapacity { get; set; }
    public decimal? FillLevelPct { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? SerialNumber { get; set; }
    public int? BatteryLevel { get; set; }
    public string? SensorStatus { get; set; }
    // --- для Depot/Dump (у баків зазвичай false/true за замовчуванням) ---
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;

    public ContainerSite? Site { get; set; }
}

public static class RoleNames
{
    public const string Admin = "Адміністратор";
    public const string Dispatcher = "Диспетчер";
    public const string Driver = "Водій";
    public const string Loader = "Вантажник";
}
