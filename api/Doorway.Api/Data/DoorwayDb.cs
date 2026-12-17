using Microsoft.EntityFrameworkCore;

namespace Doorway.Api.Data;

// Buildings and floors come from the app's own data (Assets/Navigation/Data, see Seeder). A floor keeps its plan
// as the app reads it (jsonb), so the phone can download a newer floor without a new APK and the server routes on
// exactly that plan; places are copied out of it into rows so they can be searched across buildings.
public class Building
{
    public string Id { get; set; } = "";            // "ba1", "hec": the data files' prefix
    public string Name { get; set; } = "";          // "Business Administration I"
    public string ShortName { get; set; } = "";     // "BA1"
    public List<Floor> Floors { get; set; } = new();
}

public class Floor
{
    public string Id { get; set; } = "";            // "ba1-floor1"
    public string BuildingId { get; set; } = "";
    public Building? Building { get; set; }
    public string Name { get; set; } = "";          // "Floor 1"
    public int Level { get; set; }
    public string DataVersion { get; set; } = "";   // the plan's SHA-256, first 16 hex digits
    public string Plan { get; set; } = "";          // the floor's JSON, as the app bundles it
    public DateTime UpdatedAt { get; set; }
    public List<Place> Places { get; set; } = new();
}

public class Place
{
    public int Id { get; set; }
    public string FloorId { get; set; } = "";
    public Floor? Floor { get; set; }
    public string PlaceId { get; set; } = "";       // the plan's id: "107"
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";        // "Lecture hall"
    public string Kind { get; set; } = "";          // "room", "restroom", ...
    public string SearchText { get; set; } = "";    // name, detail, kind and the building's names, lower case
}

// One uploaded log (WalkLog): who sent it, what it says, and the log itself, gzipped.
public class Walk
{
    public Guid Id { get; set; }
    public string Device { get; set; } = "";        // the app's hash of the phone, never the serial
    public string Name { get; set; } = "";          // the log's file name: when it began
    public string Kind { get; set; } = "";          // "walk" or "indoors"
    public string AppVersion { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Destination { get; set; } = "";
    public string Place { get; set; } = "";
    public double DurationS { get; set; }
    public bool Arrived { get; set; }
    public int Realigns { get; set; }
    public int Reroutes { get; set; }
    public double? WalkedM { get; set; }
    public int Checkpoints { get; set; }
    public double? CheckpointErrorMedianM { get; set; }
    public double? CheckpointErrorMaxM { get; set; }
    public DateTime ReceivedAt { get; set; }
    public byte[] LogGzip { get; set; } = Array.Empty<byte>();
    public List<CheckpointError> CheckpointErrors { get; set; } = new();
}

public class CheckpointError
{
    public long Id { get; set; }
    public Guid WalkId { get; set; }
    public double T { get; set; }
    public string Door { get; set; } = "";
    public double? ErrorM { get; set; }
    public string State { get; set; } = "";
}

public class DoorwayDb(DbContextOptions<DoorwayDb> options) : DbContext(options)
{
    public DbSet<Building> Buildings => Set<Building>();
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<Place> Places => Set<Place>();
    public DbSet<Walk> Walks => Set<Walk>();
    public DbSet<CheckpointError> CheckpointErrors => Set<CheckpointError>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasPostgresExtension("pg_trgm");

        model.Entity<Floor>().Property(f => f.Plan).HasColumnType("jsonb");
        model.Entity<Floor>().HasOne(f => f.Building).WithMany(b => b.Floors).HasForeignKey(f => f.BuildingId);

        model.Entity<Place>().HasOne(p => p.Floor).WithMany(f => f.Places).HasForeignKey(p => p.FloorId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<Place>().HasIndex(p => new { p.FloorId, p.PlaceId }).IsUnique();
        // Fuzzy matching ("hec101", "lecture hal") through pg_trgm's word_similarity.
        model.Entity<Place>().HasIndex(p => p.SearchText).HasMethod("gin").HasOperators("gin_trgm_ops");

        // A phone that uploads the same log twice (a retry) gets the first upload back.
        model.Entity<Walk>().HasIndex(w => new { w.Device, w.Name }).IsUnique();
        model.Entity<Walk>().HasIndex(w => w.AppVersion);
        model.Entity<Walk>().HasMany(w => w.CheckpointErrors).WithOne().HasForeignKey(c => c.WalkId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
