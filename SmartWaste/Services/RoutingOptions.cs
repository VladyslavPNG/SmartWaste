namespace SmartWaste.Services;

public class RoutingOptions
{
    public double FillThresholdPct { get; set; } = 75;      // з якого рівня бак треба вивозити
    public double CriticalFillPct { get; set; } = 90;
    public double DepotLatitude { get; set; } = 48.5;
    public double DepotLongitude { get; set; } = 32.25;
    public double DumpLatitude { get; set; } = 48.4760;     // сміттєзвалище
    public double DumpLongitude { get; set; } = 32.2130;
    public double AverageSpeedKmh { get; set; } = 25;
    public double RoadFactor { get; set; } = 1.3;           // дорога довша за пряму лінію
    public double ServiceMinutesPerSite { get; set; } = 5;
    public double WasteDensityKgPerLiter { get; set; } = 0.15;
    public double ArrivalRadiusMeters { get; set; } = 60;   // за GPS бригада «прибула», коли ближче за цю відстань до майданчика
    public double TimeScale { get; set; } = 5;              // прискорення руху для демонстрації (1 = реальний час)
}
