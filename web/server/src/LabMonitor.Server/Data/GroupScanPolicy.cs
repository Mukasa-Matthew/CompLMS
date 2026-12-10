using System.ComponentModel.DataAnnotations;

namespace LabMonitor.Server.Data;

public sealed class GroupScanPolicy
{
    [Key, MaxLength(100)]
    public required string Location { get; set; }
    public int Minutes { get; set; }
}
