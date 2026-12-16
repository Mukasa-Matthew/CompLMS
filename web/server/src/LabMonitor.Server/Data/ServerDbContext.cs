using System.Text;
using LabMonitor.Server.Management;
using LabMonitor.Server.SoftwareCatalog;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Data;

public sealed class ServerDbContext(DbContextOptions<ServerDbContext> options) : DbContext(options)
{
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceTask> DeviceTasks => Set<DeviceTask>();
    public DbSet<CatalogArtifact> CatalogArtifacts => Set<CatalogArtifact>();
    public DbSet<SoftwarePackage> SoftwarePackages => Set<SoftwarePackage>();
    public DbSet<ManagementBatch> ManagementBatches => Set<ManagementBatch>();
    public DbSet<SoftwareDeployment> SoftwareDeployments => Set<SoftwareDeployment>();
    public DbSet<SoftwareRollout> SoftwareRollouts => Set<SoftwareRollout>();
    public DbSet<SoftwareRolloutTarget> SoftwareRolloutTargets => Set<SoftwareRolloutTarget>();
    public DbSet<PackageVersion> PackageVersions => Set<PackageVersion>();
    public DbSet<ManagementRoleGrant> ManagementRoleGrants => Set<ManagementRoleGrant>();
    public DbSet<ManagementRecoveryState> ManagementRecoveryStates => Set<ManagementRecoveryState>();
    public DbSet<ManagementSigningKey> ManagementSigningKeys => Set<ManagementSigningKey>();
    public DbSet<FleetAvailabilitySnapshot> FleetAvailability => Set<FleetAvailabilitySnapshot>();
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
        modelBuilder.Entity<CatalogArtifact>(e =>
        {
            e.ToTable("catalog_artifacts");
            e.HasKey(a => a.Id);
            e.Property(a => a.FileName).HasMaxLength(200);
            e.Property(a => a.ContainerType).HasMaxLength(40);
            e.Property(a => a.Sha256).HasMaxLength(64);
            e.Property(a => a.State).HasMaxLength(32);
            e.Property(a => a.UploadedBy).HasMaxLength(50);
            e.Property(a => a.AnalysisState).HasMaxLength(32).HasDefaultValue("Queued");
            e.Property(a => a.Architecture).HasMaxLength(20);
            e.Property(a => a.ArchitectureSource).HasMaxLength(40);
            e.Property(a => a.SignatureStatus).HasMaxLength(32).HasDefaultValue("VerificationUnavailable");
            e.Property(a => a.MalwareStatus).HasMaxLength(32).HasDefaultValue("ScannerUnavailable");
            e.Property(a => a.SignatureDetails).HasColumnType("jsonb");
            e.Property(a => a.MalwareDetails).HasColumnType("jsonb");
            e.Property(a => a.ExtractedMetadata).HasColumnType("jsonb");
            e.Property(a => a.Suggestions).HasColumnType("jsonb");
            e.Property(a => a.InstallerTechnology).HasMaxLength(40);
            e.Property(a => a.InstallerTechnologyEvidence).HasMaxLength(200);
            e.Property(a => a.IconContentType).HasMaxLength(20);
            e.Property(a => a.IconSource).HasMaxLength(120);
            e.Property(a => a.MetadataStatus).HasMaxLength(32).HasDefaultValue("Pending");
            e.HasIndex(a => a.UploadedAt);
        });
        modelBuilder.Entity<SoftwareDeployment>(e =>
        {
            e.ToTable("software_deployments");
            e.HasKey(d => d.Id);
            e.HasOne<PackageVersion>().WithMany().HasForeignKey(d => d.PackageVersionId).OnDelete(DeleteBehavior.Restrict);
            e.Property(d => d.CreatedBy).HasMaxLength(50);
            e.Property(d => d.ExecutionHash).HasMaxLength(64);
            e.Property(d => d.State).HasMaxLength(16);
            e.Property(d => d.ResultCode).HasMaxLength(64);
            e.Property(d => d.ResultDetail).HasMaxLength(500);
            e.Property(d => d.Action).HasMaxLength(16).HasDefaultValue(DeploymentActions.Install);
            e.HasOne<SoftwareRollout>().WithMany().HasForeignKey(d => d.RolloutId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(d => d.TaskId).IsUnique();
            e.HasIndex(d => new { d.DeviceId, d.CreatedAt });
            e.HasIndex(d => d.PackageVersionId);
        });
        modelBuilder.Entity<SoftwareRollout>(e =>
        {
            e.ToTable("software_rollouts");
            e.HasKey(r => r.Id);
            e.HasOne<PackageVersion>().WithMany().HasForeignKey(r => r.PackageVersionId).OnDelete(DeleteBehavior.Restrict);
            e.Property(r => r.Action).HasMaxLength(16);
            e.Property(r => r.CreatedBy).HasMaxLength(50);
            e.Property(r => r.Lab).HasMaxLength(200);
            e.Property(r => r.State).HasMaxLength(24);
            e.Property(r => r.StateReason).HasMaxLength(1000);
            e.HasIndex(r => r.State);
            e.HasIndex(r => new { r.PackageVersionId, r.CreatedAt });
        });
        modelBuilder.Entity<SoftwareRolloutTarget>(e =>
        {
            e.ToTable("software_rollout_targets");
            e.HasKey(t => t.Id);
            e.HasOne<SoftwareRollout>().WithMany().HasForeignKey(t => t.RolloutId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Device>().WithMany().HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(t => t.State).HasMaxLength(16);
            e.Property(t => t.Detail).HasMaxLength(500);
            e.HasIndex(t => new { t.RolloutId, t.DeviceId }).IsUnique();
            e.HasIndex(t => new { t.RolloutId, t.Order });
        });
        modelBuilder.Entity<ManagementBatch>(e =>
        {
            e.ToTable("management_batches");
            e.HasKey(b => b.Id);
            e.Property(b => b.Operation).HasMaxLength(32);
            e.Property(b => b.CreatedBy).HasMaxLength(50);
            e.Property(b => b.Parameters).HasMaxLength(4000);
            e.Property(b => b.Lab).HasMaxLength(200);
            e.HasIndex(b => b.CreatedAt);
        });
        modelBuilder.Entity<SoftwarePackage>(e =>
        {
            e.ToTable("software_packages");
            e.HasKey(p => p.Id);
            e.Property(p => p.Name).HasMaxLength(120);
            e.Property(p => p.Publisher).HasMaxLength(120);
            e.Property(p => p.Description).HasMaxLength(1000);
            e.Property(p => p.CreatedBy).HasMaxLength(50);
            e.Property(p => p.ArchivedBy).HasMaxLength(50);
            e.HasIndex(p => p.Name).IsUnique().HasFilter("archived_at IS NULL");
        });
        modelBuilder.Entity<PackageVersion>(e =>
        {
            e.ToTable("package_versions");
            e.HasKey(v => v.Id);
            e.HasOne<SoftwarePackage>().WithMany().HasForeignKey(v => v.PackageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CatalogArtifact>().WithMany().HasForeignKey(v => v.ArtifactId).OnDelete(DeleteBehavior.Restrict);
            e.Property(v => v.Version).HasMaxLength(64);
            e.Property(v => v.State).HasMaxLength(24);
            e.Property(v => v.CreatedBy).HasMaxLength(50);
            e.Property(v => v.DetectionDisplayName).HasMaxLength(200);
            e.Property(v => v.DetectionVersion).HasMaxLength(64);
            e.Property(v => v.DetectionVersionMatch).HasMaxLength(16);
            e.Property(v => v.LicenseNote).HasMaxLength(1000);
            e.Property(v => v.ExecutionHash).HasMaxLength(64);
            e.Property(v => v.TestedExecutionHash).HasMaxLength(64);
            e.Property(v => v.ApprovedExecutionHash).HasMaxLength(64);
            e.Property(v => v.ApprovedSha256).HasMaxLength(64);
            e.Property(v => v.ReviewedSignatureStatus).HasMaxLength(32);
            e.Property(v => v.ReviewedMalwareStatus).HasMaxLength(32);
            e.Property(v => v.SignatureExceptionReason).HasMaxLength(1000);
            e.Property(v => v.TestEvidence).HasMaxLength(4000);
            e.Property(v => v.LastTestResult).HasMaxLength(16);
            e.Property(v => v.RevokedReason).HasMaxLength(1000);
            foreach (var by in new[] { "SecurityReviewedBy", "TestedBy", "ApprovedBy", "RevokedBy" }) e.Property(by).HasMaxLength(50);
            e.HasIndex(v => v.ArtifactId);
            e.HasIndex(v => new { v.PackageId, v.Version });
        });
        modelBuilder.Entity<ManagementRecoveryState>(e =>
        {
            e.ToTable("management_recovery_state");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.Status).HasMaxLength(32).HasDefaultValue(ManagementStatuses.RecoveryRequired);
            e.Property(s => s.ActivatedBy).HasMaxLength(50);
        });
        modelBuilder.Entity<ManagementSigningKey>(e =>
        {
            e.ToTable("management_signing_keys");
            e.HasKey(k => k.KeyId);
            e.Property(k => k.KeyId).HasMaxLength(64);
            e.Property(k => k.State).HasMaxLength(16);
            e.Property(k => k.CreatedBy).HasMaxLength(50);
            // At most one key signs new tasks.
            e.HasIndex(k => k.State).IsUnique().HasFilter("state = 'Active'");
        });
        modelBuilder.Entity<ManagementRoleGrant>(e =>
        {
            e.ToTable("management_role_grants");
            e.HasKey(g => new { g.UserId, g.Role });
            e.Property(g => g.Role).HasMaxLength(64);
            e.HasOne<AdminUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DeviceTask>(e =>
        {
            e.ToTable("device_tasks");
            e.HasKey(t => t.Id);
            e.Property(t => t.Type).HasMaxLength(64);
            e.Property(t => t.State).HasMaxLength(32);
            e.Property(t => t.CreatedBy).HasMaxLength(50);
            e.Property(t => t.SigningKeyId).HasMaxLength(64);
            e.Property(t => t.ProgressMessage).HasMaxLength(200);
            e.Property(t => t.Outcome).HasMaxLength(16);
            e.Property(t => t.ResultCode).HasMaxLength(64);
            e.Property(t => t.ResultDetail).HasMaxLength(500);
            e.Property(t => t.Parameters).HasMaxLength(4000).HasDefaultValue("{}");
            e.HasIndex(t => new { t.DeviceId, t.State, t.CreatedAt });
            e.HasIndex(t => t.BatchId);
            e.HasOne<Device>().WithMany().HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<FleetAvailabilitySnapshot>(e =>
        {
            e.ToTable("fleet_availability_snapshots");
            e.HasKey(s => s.Timestamp);
        });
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
            e.Property(d => d.ManagementCapabilities).HasMaxLength(400);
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
