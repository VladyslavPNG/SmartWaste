using Microsoft.EntityFrameworkCore;
using SmartWaste.Models;

namespace SmartWaste.Data;

public class SmartWasteContext : DbContext
{
    public SmartWasteContext(DbContextOptions<SmartWasteContext> options) : base(options) { }

    public DbSet<Role> Roles => Set<Role>();
    public DbSet<User> Users => Set<User>();
    public DbSet<WorkSchedule> WorkSchedules => Set<WorkSchedule>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<TripStop> TripStops => Set<TripStop>();
    public DbSet<BinReport> BinReports => Set<BinReport>();
    public DbSet<District> Districts => Set<District>();
    public DbSet<ContainerSite> ContainerSites => Set<ContainerSite>();
    public DbSet<Point> Points => Set<Point>();
    public DbSet<Street> Streets => Set<Street>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Role>(e =>
        {
            e.ToTable("Roles");
            e.HasKey(x => x.RoleId);
        });

        b.Entity<User>(e =>
        {
            e.ToTable("Users");
            e.HasKey(x => x.UserId);
            e.HasOne(x => x.Role).WithMany(r => r.Users).HasForeignKey(x => x.RoleId)
             .OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<WorkSchedule>(e =>
        {
            e.ToTable("WorkSchedules");
            e.HasKey(x => x.ScheduleId);
            e.HasOne(x => x.User).WithMany(u => u.WorkSchedules).HasForeignKey(x => x.UserId)
             .OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<Trip>(e =>
        {
            e.ToTable("Trips");
            e.HasKey(x => x.TripId);
            e.Property(x => x.FromLatitude).HasPrecision(9, 6);
            e.Property(x => x.FromLongitude).HasPrecision(9, 6);
            e.Property(x => x.LastLatitude).HasPrecision(9, 6);
            e.Property(x => x.LastLongitude).HasPrecision(9, 6);
            e.Property(x => x.DistanceKm).HasPrecision(10, 3);
            e.Property(x => x.DurationMin).HasPrecision(8, 1);
            e.Property(x => x.BaselineKm).HasPrecision(10, 3);
            e.Property(x => x.BaselineMin).HasPrecision(8, 1);
            e.Property(x => x.SavedKm).HasPrecision(10, 3);
            e.Property(x => x.SavedMin).HasPrecision(8, 1);
            e.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Loader).WithMany().HasForeignKey(x => x.LoaderId).OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<TripStop>(e =>
        {
            e.ToTable("TripStops");
            e.HasKey(x => x.StopId);
            e.Property(x => x.Latitude).HasPrecision(9, 6);
            e.Property(x => x.Longitude).HasPrecision(9, 6);
            e.HasOne(x => x.Trip).WithMany(t => t.Stops).HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BinReport>(e =>
        {
            e.ToTable("BinReports");
            e.HasKey(x => x.ReportId);
            e.HasOne(x => x.Bin).WithMany().HasForeignKey(x => x.BinId).OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<District>(e =>
        {
            e.ToTable("Districts");
            e.HasKey(x => x.DistrictId);
        });

        b.Entity<Street>(e =>
        {
            e.ToTable("Streets");
            e.HasKey(x => x.StreetId);
            e.HasOne(x => x.District).WithMany(d => d.Streets).HasForeignKey(x => x.DistrictId)
             .OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<ContainerSite>(e =>
        {
            e.ToTable("ContainerSites");
            e.HasKey(x => x.SiteId);
            e.Ignore(x => x.Address);
            e.Property(x => x.Latitude).HasPrecision(9, 6);
            e.Property(x => x.Longitude).HasPrecision(9, 6);
            e.HasOne(x => x.Street).WithMany(st => st.Sites).HasForeignKey(x => x.StreetId)
             .OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<Point>(e =>
        {
            e.ToTable("Points");
            e.HasKey(x => x.PointId);
            e.Property(x => x.Latitude).HasPrecision(9, 6);
            e.Property(x => x.Longitude).HasPrecision(9, 6);
            e.Property(x => x.FillLevelPct).HasPrecision(5, 2);
            e.HasOne(x => x.Site).WithMany(s => s.Bins).HasForeignKey(x => x.SiteId)
             .OnDelete(DeleteBehavior.NoAction);
        });
    }
}
