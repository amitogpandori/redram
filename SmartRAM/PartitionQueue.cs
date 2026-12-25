using System.Text.Json;
namespace SmartRAM;
public enum QueueAction { Rename, DriveLetter, Shrink, Extend }
public sealed record QueueRequest(string DiskId,string PartitionId,QueueAction Action,string Value,long Amount);
public sealed record QueueStep(QueueRequest Request,PartitionEntry Expected,PartitionEntry Result,string Description);
public sealed record QueuePreview(bool Allowed,string Message,List<QueueStep> Steps);
public static class PartitionQueue
{
    internal static List<PartitionEntry> Copy(IReadOnlyList<PartitionEntry> entries)=>
        JsonSerializer.Deserialize<List<PartitionEntry>>(JsonSerializer.Serialize(entries))!;
    public static bool SameState(IReadOnlyList<PartitionEntry> expected,IReadOnlyList<PartitionEntry> actual,string diskId)
    {
        if(!PartitionWorkflow.SameLayout(expected,actual,diskId))return false;
        var a=expected.Where(p=>p.DiskId==diskId).OrderBy(p=>p.Offset).ToArray();
        var b=actual.Where(p=>p.DiskId==diskId).OrderBy(p=>p.Offset).ToArray();
        return a.Zip(b,(x,y)=>x.VolumeLabel==y.VolumeLabel&&x.FileSystem==y.FileSystem&&x.IsBoot==y.IsBoot&&x.IsSystem==y.IsSystem&&x.Protected==y.Protected).All(x=>x);
    }
    public static QueuePreview Build(IReadOnlyList<PartitionEntry> initial,IReadOnlyList<QueueRequest> requests)
    {
        QueuePreview No(string m)=>new(false,m,new());
        if(requests.Count==0||requests.Count>20)return No("Queue must contain 1–20 operations.");
        var state=Copy(initial);var steps=new List<QueueStep>();var resized=new HashSet<(string,string)>();
        foreach(var r in requests){
            var matches=state.Where(x=>x.DiskId==r.DiskId&&x.PartitionId==r.PartitionId).ToArray();
            if(matches.Length!=1||string.IsNullOrWhiteSpace(r.DiskId)||string.IsNullOrWhiteSpace(r.PartitionId))return No("Persistent partition identity missing or duplicated.");
            var p=matches[0];var guard=PartitionPlanner.Guard(p);
            if(guard!=null||p.IsBoot||p.IsSystem||p.Letter=="C")return No("Queue blocked: "+(guard??"System/boot partition not allowed in a batch."));
            if(initial.Any(x=>x.DiskId==p.DiskId&&x.DiskNumber!=p.DiskNumber))return No("Duplicate disk identity.");
            var before=Copy(new[]{p})[0];string description;
            if(r.Action is QueueAction.Rename or QueueAction.DriveLetter){
                var m=PartitionMaintenance.Build(r.Action==QueueAction.Rename?MaintenanceAction.Label:MaintenanceAction.Letter,p,state,0,r.Value);
                if(!m.Allowed||!m.Executable)return No(m.Message);
                description=m.Message;
                if(r.Action==QueueAction.Rename)p.VolumeLabel=m.Value;else p.Letter=m.Value;
            }else if(r.Action is QueueAction.Shrink or QueueAction.Extend){
                if(!resized.Add((r.DiskId,r.PartitionId)))return No("Only one resize per partition is allowed in a batch; rescan and create a new batch after execution.");
                if(r.Amount<=0||r.Amount%PartitionPlanner.MiB!=0)return No("Enter a positive aligned resize amount.");
                long delta=r.Action==QueueAction.Shrink?-r.Amount:r.Amount;
                var m=PartitionPlanner.Resize(p,delta);if(!m.Allowed)return No(m.Message);
                if(state.Any(x=>x.DiskNumber==p.DiskNumber&&x.PartitionId!=p.PartitionId&&p.Offset<x.Offset+x.Size&&p.Offset+m.NewSize>x.Offset))return No("Projected resize overlaps another partition.");
                description=$"{r.Action} {p.Letter}: from {p.Capacity} to {m.NewSize/(double)PartitionPlanner.GiB:F2} GiB using Windows native resize.";
                p.Size=m.NewSize;p.Free+=delta;
            }else return No("Unsupported batch operation.");
            steps.Add(new(r,before,Copy(new[]{p})[0],description));
        }
        return new(true,"Review every step. Each is independently rechecked and verified. No deletion, format, offline move or automatic retry in this batch.",steps);
    }
    internal static void ApplyExpected(List<PartitionEntry> state,QueueStep step){
        int i=state.FindIndex(x=>x.DiskId==step.Request.DiskId&&x.PartitionId==step.Request.PartitionId);
        if(i<0)throw new InvalidOperationException("Queue identity lost.");
        state[i]=Copy(new[]{step.Result})[0];
    }
}
