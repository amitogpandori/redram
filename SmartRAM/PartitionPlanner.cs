namespace SmartRAM;

public sealed class PartitionEntry
{
    public int DiskNumber { get; set; }
    public int PartitionNumber { get; set; }
    public string DiskId { get; set; } = "";
    public string DiskSerial { get; set; } = "";
    public int MbrType { get; set; }
    public string VolumeId { get; set; } = "";
    public bool IsActive { get; set; }
    public string DiskModel { get; set; } = "";
    public int LogicalSectorSize { get; set; }
    public long DiskSize { get; set; }
    public string DiskHealth { get; set; } = "";
    public string Style { get; set; } = "";
    public string Bus { get; set; } = "";
    public bool DiskReadOnly { get; set; }
    public bool DiskOffline { get; set; }
    public bool DiskClustered { get; set; }
    public string DirtyState { get; set; } = "Unknown";
    public string DiskOperational { get; set; } = "";
    public string VolumeOperational { get; set; } = "";
    public string Letter { get; set; } = "";
    public string Type { get; set; } = "";
    public string GptType { get; set; } = "";
    public string PartitionId { get; set; } = "";
    public string FileSystem { get; set; } = "";
    public string VolumeLabel { get; set; } = "";
    public bool IsBoot { get; set; }
    public bool IsSystem { get; set; }
    public string Health { get; set; } = "";
    public string Encryption { get; set; } = "";
    public bool Protected { get; set; }
    public long Offset { get; set; }
    public long Size { get; set; }
    public long Free { get; set; }
    public long Min { get; set; }
    public long Max { get; set; }
    public string Capacity => $"{Size / (double)PartitionPlanner.GiB:F2} GiB";
    public string FreeSpace => FileSystem == "" ? "—" : $"{Free / (double)PartitionPlanner.GiB:F2} GiB";
    public string Display => $"Disk {DiskNumber}, partition {PartitionNumber} {Letter} {Capacity}";
}

public sealed record PartitionPlan(bool Allowed, bool Offline, long NewSize, string Message);

public static class PartitionPlanner
{
    public const long GiB = 1024L * 1024 * 1024;
    public const long MiB = 1024L * 1024;
    public const string BasicData = "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7";
    public const string Recovery = "de94bba4-06d1-4d40-a16a-bfd50179d6ac";
    public static string GuidValue(string value) => value.Trim('{','}').ToLowerInvariant();
    static PartitionPlan No(string reason) => new(false, false, 0, reason);
    public static string? Guard(PartitionEntry p)
    {
        if (string.IsNullOrWhiteSpace(p.DiskId) || string.IsNullOrWhiteSpace(p.PartitionId)) return "Persistent disk/partition identity unavailable.";
        if (p.DiskReadOnly || p.DiskOffline || p.DiskClustered || p.DiskHealth != "Healthy" || p.Health != "Healthy") return "Disk or volume is not confirmed healthy, local and writable.";
        if (p.DiskOperational != "Online" || p.VolumeOperational != "OK") return "Disk/volume operational status is not Online/OK.";
        if (p.DirtyState != "Clean") return "NTFS dirty state is unknown or dirty. Check the filesystem in Windows and rescan; no automatic repair.";
        if (p.Style != "GPT" || p.Bus is not ("NVMe" or "SATA" or "ATA" or "SAS" or "Virtual" or "File Backed Virtual")) return "Only healthy GPT internal or virtual basic disks are supported.";
        if (p.Protected || GuidValue(p.GptType) != BasicData || p.Letter.Length != 1 || p.FileSystem != "NTFS")
            return "Only ordinary lettered NTFS basic-data partitions are supported.";
        if (p.Offset < 0 || p.Size <= 0 || p.DiskSize <= 0 || p.Offset > p.DiskSize - p.Size) return "Partition geometry is outside disk capacity.";
        if (p.Encryption != "Decrypted") return "BitLocker status must be confirmed fully decrypted; unknown or encrypted volumes are blocked.";
        return null;
    }
    public static PartitionPlan Resize(PartitionEntry p, long delta)
    {
        var problem = Guard(p); if (problem != null) return No(problem);
        if (delta == 0 || delta % MiB != 0 || p.Size <= 0 || p.Min <= 0 || p.Max < p.Size || p.Min > p.Size) return No("Invalid or unavailable Windows resize bounds.");
        long target;
        try { target = checked(p.Size + delta); } catch (OverflowException) { return No("Size out of range."); }
        if (target <= 0 || target > p.DiskSize - p.Offset || target < p.Min || target > p.Max) return No("Requested size exceeds Windows supported bounds; adjacent space may be missing.");
        if (delta < 0 && (p.Free < 0 || p.Free > p.Size || p.Free + delta < 10 * GiB || p.Free + delta < target / 10)) return No("Shrink must preserve at least 10 GiB and 10% free.");
        return new(true, false, target, $"{p.Display}: {(delta > 0 ? "extend" : "shrink")} to {target/(double)GiB:F2} GiB. Windows will resize the existing NTFS filesystem; no formatting.");
    }

    public static PartitionPlan Transfer(PartitionEntry destination, PartitionEntry donor, IReadOnlyList<PartitionEntry> all, long amount)
    {
        var problem = Guard(destination) ?? Guard(donor); if (problem != null) return No(problem);
        if (destination.DiskNumber != donor.DiskNumber || destination.DiskId != donor.DiskId || destination.PartitionNumber == donor.PartitionNumber)
            return No("Select two different partitions on the same physical disk.");
        if (!string.Equals(destination.Letter,"C",StringComparison.OrdinalIgnoreCase) || destination.Offset >= donor.Offset)
            return No("This guided transfer supports C: followed by a donor on the same disk.");
        if (amount <= 0 || amount % MiB != 0 || amount >= donor.Size || donor.Free < amount || donor.Free > donor.Size ||
            donor.Free - amount < 10 * GiB || donor.Free - amount < (donor.Size - amount)/10)
            return No("Amount is invalid or would leave insufficient donor free space.");
        if (donor.Min <= 0 || donor.Size - amount < donor.Min) return No("Donor shrink limit is unknown or the requested amount exceeds it.");
        long end; long newSize;
        try { end = checked(destination.Offset + destination.Size); newSize = checked(destination.Size + amount); }
        catch (OverflowException) { return No("Invalid disk geometry."); }
        if (donor.Offset < end) return No("Overlapping partition geometry.");
        if (all.Any(p=>p.DiskNumber!=destination.DiskNumber && p.DiskId==destination.DiskId))
            return No("Duplicate physical disk identifier in inventory; disconnect cloned disk and rescan.");
        var onDisk=all.Where(p=>p.DiskNumber==destination.DiskNumber).OrderBy(p=>p.Offset).ToList();
        if (onDisk.Count==0 || onDisk.Count(p=>p.PartitionId==destination.PartitionId)!=1 || onDisk.Count(p=>p.PartitionId==donor.PartitionId)!=1 ||
            onDisk.Any(p=>p.DiskId!=destination.DiskId || p.DiskSize!=destination.DiskSize || p.Size<=0 || p.Offset<0 || p.Offset>p.DiskSize-p.Size) ||
            onDisk.Zip(onDisk.Skip(1),(left,right)=>left.Offset+left.Size>right.Offset).Any(overlap=>overlap))
            return No("Incomplete, inconsistent or overlapping disk inventory. Rescan before planning.");
        var between = all.Where(p => p.DiskNumber == destination.DiskNumber && p.Offset >= end && p.Offset < donor.Offset).OrderBy(p => p.Offset).ToList();
        if (between.Count > 1 || between.Any(p => GuidValue(p.GptType) != Recovery || p.Size <= 0 || p.Size > 4 * GiB || p.Offset > donor.Offset - p.Size))
            return No("Unexpected intervening partitions; manual specialist review required.");
        string recovery = between.Count == 0 ? "No intervening recovery partition." :
            $"Move existing recovery partition #{between[0].PartitionNumber} ({between[0].Capacity}) RIGHT by the same amount, keeping its size and flags. Do not delete it.";
        return new(true, true, newSize,
            $"Offline plan only — verify a full image backup, recovery media and BitLocker keys first. Check Windows Recovery Environment (reagentc /info), Windows updates/restarts, and fully shut down Windows (no hibernation/fast startup).\n\n" +
            $"Disk {destination.DiskNumber} {destination.DiskModel} ({destination.DiskSize/(double)GiB:F2} GiB): {destination.Display} → {newSize/(double)GiB:F2} GiB; donor {donor.Display} → {(donor.Size-amount)/(double)GiB:F2} GiB.\n" +
            $"Boot official GParted Live, identify the internal disk by model/size and match partition order and sizes (Linux drive names differ). Verify that all affected partitions are unmounted and healthy. If the USB will not boot, the disk is invisible (e.g. Intel VMD/RST/RAID), or Secure Boot blocks the media, stop; do not change storage controller or security settings just to force the move.\n" +
            $"Resize/move donor #{donor.PartitionNumber} from its LEFT edge to free {amount/MiB} MiB immediately before it (increase existing preceding free space by this amount; do not move its end). {recovery}\n" +
            "Review the pending layout before applying. Abort if the resulting unallocated space is not adjacent to the right of C:. Never move EFI/MSR or format any partition.\n" +
            "Boot Windows, verify files and reagentc /info, rescan here, select C: and use Extend with the desired GiB only if Windows reports sufficient adjacent space. If WinRE is unavailable, stop and seek recovery help. This is not an automated offline execution.");
    }
}
