using System.Text;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Data;

public sealed class ServerDbContext(DbContextOptions<ServerDbContext> options) : DbContext(options)
{
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<GroupScanPolicy> ScanPolicies => Set<GroupScanPolicy>();

    public DbSet<DeviceInventory> Inventories => Set<DeviceInventory>();

    public DbSet<InventoryChangeRecord> Changes => Set<InventoryChangeRecord>();

    public DbSet<TelemetrySample> Telemetry => Set<TelemetrySample>();

    public DbSet<ProcessedReport> ProcessedReports => Set<ProcessedReport>();

    public DbSet<EnrollmentCodeRecord> EnrollmentCodes => Set<EnrollmentCodeRecord>();

    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Device>(e =>
        {
            e.ToTable("devices");
            e.HasIndex(d => d.CredentialHash).IsUnique();
            e.HasIndex(d => d.InstallationId).IsUnique();
            e.HasIndex(d => d.Hostname);
            e.Property(d => d.Hostname).HasMaxLength(255);
            e.Property(d => d.Location).HasMaxLength(100);
            e.Property(d => d.Notes).HasMaxLength(2000);
            e.Property(d => d.AgentVersion).HasMaxLength(50);
            e.Property(d => d.ReEnrollmentRequestedFromIp).HasMaxLength(64);
        });

        modelBuilder.Entity<DeviceInventory>(e =>
        {
            e.ToTable("device_inventory");
            e.HasKey(i => new { i.DeviceId, i.Section });
            e.Property(i => i.Section).HasMaxLength(20);
            e.Property(i => i.Data).HasColumnType("jsonb");
            e.Property(i => i.Issues).HasColumnType("jsonb");
            e.HasOne<Device>().WithMany().HasForeignKey(i => i.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InventoryChangeRecord>(e =>
        {
            e.ToTable("inventory_changes");
            e.HasIndex(c => new { c.DeviceId, c.DetectedAt });
            e.HasIndex(c => c.DetectedAt);
            e.HasOne<Device>().WithMany().HasForeignKey(c => c.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TelemetrySample>(e =>
        {
            e.ToTable("telemetry_samples");
            e.HasIndex(t => new { t.DeviceId, t.Timestamp });
            e.HasIndex(t => new { t.DeviceId, t.DeviceTimestamp }).IsUnique();
            e.HasIndex(t => t.Timestamp);
            e.Property(t => t.Disks).HasColumnType("jsonb");
            e.HasOne<Device>().WithMany().HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProcessedReport>(e =>
        {
            e.ToTable("processed_reports");
            e.HasKey(r => r.ReportId);
            e.HasIndex(r => r.ReceivedAt);
            e.HasOne<Device>().WithMany().HasForeignKey(r => r.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EnrollmentCodeRecord>(e =>
        {
            e.ToTable("enrollment_codes");
            e.HasIndex(c => c.CodeHash).IsUnique();
            e.Property(c => c.Label).HasMaxLength(100);
        });

        modelBuilder.Entity<AdminUser>(e =>
        {
            e.ToTable("admin_users");
            e.HasIndex(u => u.Username).IsUnique();
            e.Property(u => u.Username).HasMaxLength(50);
        });

        modelBuilder.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.HasIndex(a => a.At);
        });

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }

            foreach (var index in entity.GetIndexes())
            {
                index.SetDatabaseName($"ix_{entity.GetTableName()}_{string.Join("_", index.Properties.Select(p => ToSnakeCase(p.Name)))}");
            }
        }
    }

    private static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[i]));
        }

        return builder.ToString();
    }
}
