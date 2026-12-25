namespace SmartRAM;

public enum MaintenanceAction { Create, Split, Label, Letter, Delete, MergePreview, AlignmentCheck, HidePreview }
public sealed record MaintenancePlan(bool Allowed,bool Executable,MaintenanceAction Action,long Offset,long Size,string Value,string Confirmation,string Message);

public static class PartitionMaintenance
{
    public static MaintenancePlan Build(MaintenanceAction action,PartitionEntry? selected,IReadOnlyList<PartitionEntry> all,long size,string value,PartitionEntry? donor=null)
    {
        MaintenancePlan No(string reason)=>new(false,false,action,0,0,"","",reason);
        MaintenancePlan Plan(long offset,long bytes,string v,string confirm,string message,bool executable=true)=>new(true,executable,action,offset,bytes,v,confirm,message);
        if(selected==null)return No("Choose a partition/disk.");
        var p=selected;
        var disk=all.Where(x=>x.DiskNumber==p.DiskNumber).OrderBy(x=>x.Offset).ToArray();
        if(string.IsNullOrWhiteSpace(p.DiskId)||p.DiskSize<=0||disk.Length==0||all.Any(x=>x.DiskNumber!=p.DiskNumber&&x.DiskId==p.DiskId)||
            disk.Any(x=>x.DiskId!=p.DiskId||x.DiskSize!=p.DiskSize||string.IsNullOrWhiteSpace(x.PartitionId)||x.Size<=0||x.Offset<0||x.Offset>x.DiskSize-x.Size)||
            disk.Select(x=>x.PartitionId).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=disk.Length||
            disk.Zip(disk.Skip(1),(a,b)=>a.Offset+a.Size>b.Offset).Any(x=>x))return No("Missing, duplicate or inconsistent disk geometry.");
        if(action==MaintenanceAction.AlignmentCheck)
            return Plan(0,0,"","",string.Join("\n",disk.Select(x=>$"{x.Display}: {(x.Offset%4096==0?"4 KiB aligned":"NOT 4 KiB aligned")}; {(x.Offset%PartitionPlanner.MiB==0?"1 MiB aligned":"not 1 MiB aligned")}"))+"\nRead only. Realignment requires tested offline movement.",false);
        if(p.DiskOffline||p.DiskReadOnly||p.DiskClustered||p.DiskHealth!="Healthy"||p.DiskOperational!="Online"||p.Style!="GPT"||p.Bus is not ("NVMe" or "SATA" or "ATA" or "SAS" or "Virtual" or "File Backed Virtual"))return No("Only confirmed healthy local GPT basic disks supported.");
        if(action==MaintenanceAction.Create)
        {
            if(size<PartitionPlanner.MiB||size%PartitionPlanner.MiB!=0)return No("Enter a positive aligned partition size.");
            long cursor=PartitionPlanner.MiB;
            foreach(var entry in disk.Append(new PartitionEntry{Offset=p.DiskSize-PartitionPlanner.MiB,Size=PartitionPlanner.MiB})){
                if(cursor<=entry.Offset&&size<=entry.Offset-cursor)
                    return Plan(cursor,size,"","CREATE",$"Create a new UNFORMATTED GPT data partition at byte {cursor}, {size/(double)PartitionPlanner.GiB:F2} GiB. Existing partitions unchanged. No format.");
                long end=entry.Offset+entry.Size;
                if(end>long.MaxValue-PartitionPlanner.MiB)return No("Offset overflow.");
                cursor=Math.Max(cursor,((end+PartitionPlanner.MiB-1)/PartitionPlanner.MiB)*PartitionPlanner.MiB);
            }
            return No("No sufficiently large contiguous aligned free extent.");
        }
        string? fault=PartitionPlanner.Guard(p);
        if(fault!=null)return No(fault);
        if(p.IsBoot||p.IsSystem||p.Letter.Equals("C",StringComparison.OrdinalIgnoreCase))return No("System/boot partition protected from these maintenance operations. Use the guarded resize wizard for C:.");
        if(action==MaintenanceAction.Label){
            if(string.IsNullOrWhiteSpace(value)||value.Length>32||value.Any(c=>!(char.IsLetterOrDigit(c)||c is ' ' or '-' or '_')))return No("Enter a label of 1–32 letters, numbers, spaces, hyphens or underscores.");
            return Plan(p.Offset,p.Size,value,"CHANGE",$"Rename {p.Letter}: from {p.VolumeLabel} to {value}. No format.");
        }
        if(action==MaintenanceAction.Letter){
            value=value.Trim().TrimEnd(':').ToUpperInvariant();
            if(value.Length!=1||value[0]<'D'||value[0]>'Z'||all.Any(x=>x.Letter.Equals(value,StringComparison.OrdinalIgnoreCase)))return No("Choose an unused drive letter D–Z.");
            return Plan(p.Offset,p.Size,value,"CHANGE",$"Change {p.Letter}: to {value}:; applications using the old path may stop working.");
        }
        if(action==MaintenanceAction.Split){
            if(size<=0||size%PartitionPlanner.MiB!=0)return No("Enter a positive aligned amount.");
            var shrink=PartitionPlanner.Resize(p,-size);
            if(!shrink.Allowed)return No(shrink.Message);
            long offset=p.Offset+shrink.NewSize;
            if(offset%PartitionPlanner.MiB!=0)return No("Split boundary is not MiB-aligned.");
            return Plan(offset,size,"","SPLIT",$"Shrink {p.Letter}: by {size/(double)PartitionPlanner.GiB:F2} GiB, then create one unformatted partition at byte {offset}. No formatting or data relocation outside Windows resize.");
        }
        if(action==MaintenanceAction.Delete)
            return Plan(p.Offset,p.Size,"","DELETE "+p.Letter+":",$"DESTRUCTIVE: delete {p.Letter}: ({p.VolumeLabel}, {p.Capacity}). Contents become inaccessible and may be lost. Never use this on a recovery source. Confirm you have independently verified an external backup; RED RAM cannot verify it.");
        if(action==MaintenanceAction.MergePreview){
            if(donor==null||donor.DiskId!=p.DiskId||donor.Offset!=p.Offset+p.Size||PartitionPlanner.Guard(donor)!=null||donor.IsBoot||donor.IsSystem)
                return No("Choose an eligible data donor immediately after the target. Nonadjacent or system layouts need offline review.");
            return Plan(p.Offset,p.Size+donor.Size,"","",$"Merge review only: {p.Letter}: + {donor.Letter}:. Copy/verify all donor files and a restorable backup; only then consider an approved donor deletion and target extension. Automatic merge is disabled until copy/restore tests pass.",false);
        }
        return Plan(p.Offset,p.Size,"","", "Visibility review only: hiding/unhiding can remove drive access. No write until reliable identity-based restore is tested.",false);
    }
}
