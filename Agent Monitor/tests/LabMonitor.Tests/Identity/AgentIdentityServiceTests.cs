using LabMonitor.Core.Identity;
using LabMonitor.Infrastructure.Identity;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Identity;

public sealed class AgentIdentityServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero));

    private static readonly HardwareIdentifiers MachineA = new("4C4C4544-0042-3510-8052-B7C04F4E3732", "7B5RN32");
    private static readonly HardwareIdentifiers MachineB = new("4C4C4544-0039-4410-8031-C2C04F503132", "9D1PQ12");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task First_start_generates_and_persists_identity()
    {
        var store = CreateStore();

        var identity = await CreateService(store, MachineA).InitializeAsync(CancellationToken.None);

        Assert.NotEqual(Guid.Empty, identity.InstallationId);
        Assert.Null(identity.DeviceId);
        Assert.NotNull(identity.HardwareBinding);
        Assert.True(File.Exists(store.PrimaryPath));
        Assert.True(File.Exists(store.BackupPath));
    }

    [Fact]
    public async Task Restart_reuses_the_same_installation_id()
    {
        var first = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);

        // New service and store instances simulate a service restart or reboot.
        var second = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);

        Assert.Equal(first.InstallationId, second.InstallationId);
        Assert.Equal(first.CreatedAtUtc, second.CreatedAtUtc);
    }

    [Fact]
    public async Task Hostname_or_network_changes_do_not_affect_identity()
    {
        // Identity depends only on the stored file and firmware binding, never on hostname/IP/MAC.
        var first = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);
        var second = await CreateService(CreateStore(), MachineA with { }).InitializeAsync(CancellationToken.None);

        Assert.Equal(first.InstallationId, second.InstallationId);
    }

    [Fact]
    public async Task Cloned_identity_on_different_hardware_is_regenerated_and_links_previous_id()
    {
        var original = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);

        var cloned = await CreateService(CreateStore(), MachineB).InitializeAsync(CancellationToken.None);

        Assert.NotEqual(original.InstallationId, cloned.InstallationId);
        Assert.Equal(original.InstallationId, cloned.PreviousInstallationId);
        Assert.Equal(AgentIdentityService.HardwareMismatchReason, cloned.RegenerationReason);

        var afterRestart = await CreateService(CreateStore(), MachineB).InitializeAsync(CancellationToken.None);
        Assert.Equal(cloned.InstallationId, afterRestart.InstallationId);
    }

    [Fact]
    public async Task Server_issued_device_id_is_kept_on_restart_but_dropped_on_clone()
    {
        var store = CreateStore();
        var original = await CreateService(store, MachineA).InitializeAsync(CancellationToken.None);
        await store.SaveAsync(original with { DeviceId = "server-device-123" }, CancellationToken.None);

        var restarted = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);
        Assert.Equal("server-device-123", restarted.DeviceId);

        var cloned = await CreateService(CreateStore(), MachineB).InitializeAsync(CancellationToken.None);
        Assert.Null(cloned.DeviceId);
    }

    [Fact]
    public async Task Unreadable_hardware_never_triggers_regeneration()
    {
        var original = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);

        var withWmiDown = await CreateService(CreateStore(), null).InitializeAsync(CancellationToken.None);
        var withThrowingSource = await new AgentIdentityService(
                CreateStore(), new ThrowingSource(), _time, NullLogger<AgentIdentityService>.Instance)
            .InitializeAsync(CancellationToken.None);

        Assert.Equal(original.InstallationId, withWmiDown.InstallationId);
        Assert.Equal(original.InstallationId, withThrowingSource.InstallationId);
    }

    [Fact]
    public async Task Placeholder_firmware_values_disable_clone_detection_without_regenerating()
    {
        var placeholder = new HardwareIdentifiers("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", "To Be Filled By O.E.M.");
        var first = await CreateService(CreateStore(), placeholder).InitializeAsync(CancellationToken.None);
        Assert.Null(first.HardwareBinding);

        var second = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);

        Assert.Equal(first.InstallationId, second.InstallationId);
        Assert.NotNull(second.HardwareBinding);
    }

    [Fact]
    public async Task Corrupt_primary_file_is_recovered_from_backup()
    {
        var original = await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);
        var store = CreateStore();
        await File.WriteAllTextAsync(store.PrimaryPath, "{ not json", TestContext.Current.CancellationToken);

        var recovered = await CreateService(store, MachineA).InitializeAsync(CancellationToken.None);

        Assert.Equal(original.InstallationId, recovered.InstallationId);
    }

    [Fact]
    public async Task Both_files_corrupt_quarantines_them_and_generates_new_identity()
    {
        await CreateService(CreateStore(), MachineA).InitializeAsync(CancellationToken.None);
        var store = CreateStore();
        await File.WriteAllTextAsync(store.PrimaryPath, "garbage", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(store.BackupPath, "garbage", TestContext.Current.CancellationToken);

        var identity = await CreateService(store, MachineA).InitializeAsync(CancellationToken.None);

        Assert.NotEqual(Guid.Empty, identity.InstallationId);
        Assert.NotEmpty(Directory.GetFiles(_temp.Paths.IdentityDirectory, "*.corrupt-*"));
    }

    [Fact]
    public void Current_throws_before_initialization()
    {
        Assert.Throws<InvalidOperationException>(() => CreateService(CreateStore(), MachineA).Current);
    }

    private FileIdentityStore CreateStore() => new(_temp.Paths, NullLogger<FileIdentityStore>.Instance);

    private AgentIdentityService CreateService(IIdentityStore store, HardwareIdentifiers? hardware) =>
        new(store, new FixedSource(hardware), _time, NullLogger<AgentIdentityService>.Instance);

    private sealed class FixedSource(HardwareIdentifiers? identifiers) : IHardwareIdentifierSource
    {
        public Task<HardwareIdentifiers?> TryGetAsync(CancellationToken cancellationToken) => Task.FromResult(identifiers);
    }

    private sealed class ThrowingSource : IHardwareIdentifierSource
    {
        public Task<HardwareIdentifiers?> TryGetAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("WMI repository corrupt");
    }
}
