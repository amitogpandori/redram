namespace SmartRAM;
public static class AdvancedPartitionReview
{
    public static string Merge(PartitionEntry? target,PartitionEntry? donor,IReadOnlyList<PartitionEntry> all)
    {
        var p=PartitionMaintenance.Build(MaintenanceAction.MergePreview,target,all,0,"",donor);
        if(!p.Allowed||target==null||donor==null)return p.Message;
        long used=donor.Size-donor.Free;
        if(used<0||donor.Free<0||target.Free<0)return "Unknown volume usage. Stop and rescan.";
        return p.Message+$"\nDonor used space (includes metadata): {used/(double)PartitionPlanner.GiB:F2} GiB. Target free space: {target.FreeSpace}.\n"+
            (target.Free<used?"Cannot stage donor files on the target before extending. Separate backup storage needed.":"Target appears to have enough free capacity for ordinary donor files; metadata and ACL preservation are not established.")+
            "\nPlan: independently verified full donor backup → prove restorable filesystem metadata → close applications → explicit destructive donor removal → native extend → restore and independently verify donor files. RED RAM does not execute these steps as one merge.";
    }
    public static string FileSystem(PartitionEntry? p)
    {
        if(p==null)return "Select a volume.";
        if(p.IsBoot||p.IsSystem||p.Protected||p.DiskReadOnly||p.DiskOffline||p.DiskHealth!="Healthy"||p.Encryption!="Decrypted")return "Protected, unhealthy or unknown encryption. Conversion blocked.";
        return p.FileSystem is "FAT" or "FAT32"
            ?"Windows supports one-way FAT/FAT32 to NTFS conversion using convert.exe. It requires a verified backup, filesystem check, reliable locking and no forced dismount or scheduled conversion without review. Filesystem conversion execution is not yet validated; use a separately approved native workflow."
            :"No supported lossless conversion from this filesystem. NTFS/exFAT/FAT32 interchange requires a verified backup, explicit formatting and restore; no automatic format.";
    }
    public static string DiskStyle(PartitionEntry? p)
    {
        if(p==null)return "Select a disk anchor.";
        if(p.Style=="MBR"&&p.IsBoot)return "Windows MBR2GPT validation may be available for a system MBR disk. Firmware must support UEFI; validation does not convert or prove successful boot. A verified full backup and separate boot lab are required before conversion.";
        return $"Disk style: {p.Style}. Data-preserving GPT/MBR conversion is not enabled. Reinitialization is destructive and must never run automatically. MBR has addressability and primary-partition constraints; eligibility depends on sector size, geometry and layout.";
    }
    public static string Alignment(PartitionEntry? p,IReadOnlyList<PartitionEntry> all)
    {
        if(p==null)return "Choose a disk.";
        var result=PartitionMaintenance.Build(MaintenanceAction.AlignmentCheck,p,all,0,"");
        return result.Message+"\nRealignment moves data and may require offline filesystem-aware work. No automatic movement without verified backup, interruption recovery and bootable testing.";
    }
}
