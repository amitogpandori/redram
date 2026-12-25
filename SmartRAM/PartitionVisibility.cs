using System.Text.Json;
using System.IO;
using System.Text;
namespace SmartRAM;

public sealed record VisibilityTicket(PartitionEntry Expected,PartitionEntry[] Parts)
{
    public string Display=>$"{Expected.DiskModel} · Disk {Expected.DiskNumber} · original {Expected.Letter}: · {Expected.Capacity}";
}
public static class VisibilityPlanner
{
    public static string? Block(PartitionEntry p,IReadOnlyList<PartitionEntry> inventory)
    {
        var fault=PartitionPlanner.Guard(p);if(fault!=null)return fault;
        if(p.IsBoot||p.IsSystem||p.Letter=="C"||!Guid.TryParse(p.PartitionId,out _)||string.IsNullOrWhiteSpace(p.VolumeId)||inventory.Any(x=>x.DiskId==p.DiskId&&x.DiskNumber!=p.DiskNumber))return "System, ambiguous or unidentified volume.";
        if(inventory.Count(x=>x.DiskId==p.DiskId&&x.PartitionId==p.PartitionId)!=1)return "Partition identity not unique.";
        return null;
    }
    public static bool CanRestore(VisibilityTicket t,IReadOnlyList<PartitionEntry> live)
    {
        var p=t.Expected;var match=live.Where(x=>x.DiskId==p.DiskId&&x.PartitionId==p.PartitionId).ToArray();
        if(match.Length!=1||match[0].Letter!=""||live.Any(x=>x.Letter.Equals(p.Letter,StringComparison.OrdinalIgnoreCase))||match[0].IsBoot||match[0].IsSystem||match[0].Protected||p.IsBoot||p.IsSystem||p.Letter.Length!=1||p.Letter[0]<'D'||p.Letter[0]>'Z'||!Guid.TryParse(p.PartitionId,out _))return false;
        var projected=PartitionQueue.Copy(t.Parts);var hidden=projected.SingleOrDefault(x=>x.PartitionId==p.PartitionId);
        if(hidden==null)return false;hidden.Letter="";
        return PartitionWorkflow.SameLayout(projected,live,p.DiskId);
    }
}
