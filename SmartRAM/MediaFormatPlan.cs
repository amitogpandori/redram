namespace SmartRAM;

public sealed record MediaFormatPlan(bool Allowed,string FileSystem,string Label,string Confirmation,string Message);
public static class MediaFormatPlanner
{
    public static bool SameIdentity(PartitionEntry a,PartitionEntry b)=>
        a.DiskId==b.DiskId&&a.DiskSerial==b.DiskSerial&&a.DiskNumber==b.DiskNumber&&a.DiskSize==b.DiskSize&&
        a.Bus==b.Bus&&a.Style==b.Style&&a.PartitionNumber==b.PartitionNumber&&a.PartitionId==b.PartitionId&&
        a.Offset==b.Offset&&a.Size==b.Size&&a.MbrType==b.MbrType&&a.GptType==b.GptType&&a.VolumeId==b.VolumeId&&
        a.Letter==b.Letter&&a.FileSystem==b.FileSystem&&a.VolumeLabel==b.VolumeLabel&&a.IsActive==b.IsActive;
    public static MediaFormatPlan Build(PartitionEntry? p,IReadOnlyList<PartitionEntry> all,string fs,string label,bool disposableTest=false)
    {
        MediaFormatPlan No(string why)=>new(false,"","","",why);
        if(p==null)return No("Choose an existing removable USB data volume.");
        if(fs is not ("NTFS" or "exFAT" or "FAT32"))return No("Unsupported format.");
        label=label.Trim().ToUpperInvariant();
        if(label.Length<1||label.Length>11||label.Any(x=>!(x is >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '_' or '-')))return No("Use 1–11 ASCII letters, numbers, spaces, underscores or hyphens for the label.");
        bool virtualTest=disposableTest&&p.Bus is ("Virtual" or "File Backed Virtual");
        if(!(p.Bus=="USB"||virtualTest)||string.IsNullOrWhiteSpace(p.DiskId)||(!virtualTest&&string.IsNullOrWhiteSpace(p.DiskSerial))||string.IsNullOrWhiteSpace(p.VolumeId))
            return No("Only positively identified USB disks are supported; unknown, internal or complex disk backing is blocked.");
        var parts=all.Where(x=>x.DiskNumber==p.DiskNumber).ToArray();
        if(all.Any(x=>x.DiskNumber!=p.DiskNumber&&x.DiskId==p.DiskId)||parts.Length!=1||!SameIdentity(p,parts[0]))return No("Only a single-partition USB disk with unique identity may be formatted.");
        if(p.DiskOffline||p.DiskReadOnly||p.DiskClustered||p.Protected||p.IsBoot||p.IsSystem||p.DiskHealth!="Healthy"||p.DiskOperational!="Online"||p.Health!="Healthy"||p.VolumeOperational!="OK"||p.Letter.Length!=1||p.Letter[0]<'D'||p.Letter[0]>'Z'||p.Encryption!="Decrypted")
            return No("Protected, encrypted, unhealthy or unknown volume; format blocked.");
        if(p.Style=="GPT"?(string.IsNullOrWhiteSpace(p.PartitionId)||PartitionPlanner.GuidValue(p.GptType)!=PartitionPlanner.BasicData):p.Style!="MBR"||p.MbrType is not (6 or 7 or 11 or 12 or 14))return No("Only an ordinary GPT/MBR data partition may be formatted.");
        if(p.FileSystem is not ("NTFS" or "exFAT" or "FAT32" or "FAT")||p.FileSystem=="NTFS"&&p.DirtyState!="Clean")return No("Damaged, dirty, unknown or unsupported source filesystem. Use recovery first.");
        if(p.Offset<0||p.Size<32*PartitionPlanner.MiB||p.DiskSize<=0||p.Offset>p.DiskSize-p.Size)return No("Partition extent invalid.");
        if(fs=="FAT32"&&p.Size>32*PartitionPlanner.GiB)return No("FAT32 formatting above 32 GiB is disabled for Windows compatibility. Use exFAT if the TV supports it, or a smaller USB; FAT32 also limits individual files to under 4 GiB.");
        return new(true,fs,label,"FORMAT "+p.Letter+":",$"ERASE ALL FILES on {p.Letter}: · {p.DiskModel} · {p.Capacity}\nQuick format only: {p.FileSystem} → {fs}; volume label {label}; Windows default allocation unit size. Partition table stays {p.Style}. "+(p.IsActive?"Existing bootable media may stop booting. ":"")+"TV compatibility depends on its exact model. Verify backup independently before approval.");
    }
    public static string Compatibility=> "TV / media: FAT32 for older devices (files under 4 GiB; up to 32 GiB in this tool). exFAT for large videos only if the TV supports it. NTFS may work on some TVs. Default allocation size is recommended. Test a small MP4 (H.264/AAC) after formatting; check your TV manual. Reformatting erases files. GPT/MBR conversion, filesystem conversion and secure wipe are not enabled.";
}
