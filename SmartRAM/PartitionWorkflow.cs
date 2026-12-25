using System.Text.RegularExpressions;

namespace SmartRAM;

public enum PartitionGoal { Extend, Shrink, Transfer, Diagnose }
public enum ExecutionMethod { Recommended, WindowsOnly, GuidedOffline }
public enum WorkflowStage { Planned, AwaitingOffline, Completed, Archived }
public sealed record WorkflowStep(string Name, string Method, string Effect);
public sealed record GoalPlan(bool Allowed, bool Offline, long NewSize, string Summary, IReadOnlyList<WorkflowStep> Steps);
public sealed record LayoutEntry(string Id, string GptType, string Letter, long Offset, long Size);
public sealed record TransferTicket(int Version, Guid Id, DateTime ApprovedUtc, WorkflowStage Stage, string DiskId, long DiskSize,
    string TargetId, string DonorId, long Amount, IReadOnlyList<LayoutEntry> Before, string PlanText, string RecoveryDiskId, string RecoveryPartitionId);
public sealed record RecoveryVerification(bool Allowed, string DiskId, string PartitionId, string Message);
public sealed record ResumeResult(bool Allowed, bool AlreadyComplete, PartitionEntry? Target, long NewSize, string Message);

public static class PartitionWorkflow
{
    public static GoalPlan Build(PartitionGoal goal, ExecutionMethod method, PartitionEntry? target, PartitionEntry? donor, IReadOnlyList<PartitionEntry> inventory, long amount)
    {
        static GoalPlan Block(string reason) => new(false,false,0,reason,Array.Empty<WorkflowStep>());
        if(goal==PartitionGoal.Diagnose)
            return new(true,false,0,"Read-only diagnosis; no disk changes.",new[]{
                new WorkflowStep("Inspect disks", "Windows read-only", "Read identity, capacity, encryption, health and resize limits"),
                new WorkflowStep("Inspect system blockers", "Windows read-only", "Check power, storage services, pending restart and Windows recovery")
            });
        if(target==null)return Block("Choose a target drive.");
        if(method==ExecutionMethod.GuidedOffline && goal!=PartitionGoal.Transfer)return Block("Guided offline applies only to a supported transfer. Select Recommended or Windows native for this task.");
        if(goal==PartitionGoal.Transfer)
        {
            if(donor==null)return Block("Choose a donor drive.");
            var plan=PartitionPlanner.Transfer(target,donor,inventory,amount);
            if(!plan.Allowed)return Block(plan.Message);
            if(method==ExecutionMethod.WindowsOnly)return Block("Windows native cannot move the donor's start or recovery partition. Choose guided offline or extend into existing adjacent space instead.");
            return new(true,true,plan.NewSize,plan.Message,new[]{
                new WorkflowStep("Run preflight and save approved layout", "RED RAM automatic", "Record original disk and partition identities, sizes and offsets; check WinRE"),
                new WorkflowStep("Move donor and recovery partition", "Offline — attended GParted", "Unallocated space immediately after C:; no formatting, no deletion"),
                new WorkflowStep("Resume in Windows", "RED RAM automatic verification", "Compare actual disk with approved layout; check WinRE output"),
                new WorkflowStep("Extend C:", "Windows native, final approval", "Execute exact approved target size only after successful verification"),
                new WorkflowStep("Verify result", "RED RAM automatic", "Check final identities, geometry, filesystem and Windows recovery")
            });
        }
        if(amount<=0)return Block("Choose a positive change amount.");
        var resize=PartitionPlanner.Resize(target,goal==PartitionGoal.Shrink?-amount:amount);
        return resize.Allowed ? new(true,false,resize.NewSize,resize.Message,new[]{
            new WorkflowStep("Recheck current disk and blockers","RED RAM automatic","Verify selected disk/partition identity, current geometry, power, filesystem and encryption"),
            new WorkflowStep(goal==PartitionGoal.Shrink?"Shrink partition":"Extend partition","Windows native","Resize existing NTFS filesystem to the exact approved size"),
            new WorkflowStep("Verify and record result","RED RAM automatic","Check final partition size, filesystem size, health and operation journal")
        }) : Block(resize.Message);
    }

    public static bool SameLayout(IReadOnlyList<PartitionEntry> reviewed,IReadOnlyList<PartitionEntry> current,string diskId)
    {
        var a=reviewed.Where(p=>p.DiskId==diskId).OrderBy(p=>p.Offset).ToArray();
        var b=current.Where(p=>p.DiskId==diskId).OrderBy(p=>p.Offset).ToArray();
        return a.Length>0&&a.Length==b.Length&&a.Zip(b,(x,y)=>x.DiskNumber==y.DiskNumber&&x.DiskSize==y.DiskSize&&x.PartitionId==y.PartitionId&&x.PartitionNumber==y.PartitionNumber&&x.Offset==y.Offset&&x.Size==y.Size&&x.Letter==y.Letter&&GuidValueEqual(x.GptType,y.GptType)).All(x=>x);
    }
    static bool GuidValueEqual(string a,string b)=>PartitionPlanner.GuidValue(a)==PartitionPlanner.GuidValue(b);

    public static RecoveryVerification VerifyWinRE(string output,IReadOnlyList<PartitionEntry> inventory,TransferTicket? expected=null)
    {
        static RecoveryVerification No(string message)=>new(false,"","",message);
        if(!Regex.IsMatch(output,@"(?im)^\s*Windows RE status\s*:\s*Enabled\s*$"))
            return No("Windows RE is disabled, unrecognized, or not confirmed enabled. No transfer write approved.");
        var location=Regex.Match(output,@"(?im)^[ \t]*Windows RE location[ \t]*:[ \t]*[^\r\n]*?harddisk(\d+)\\partition(\d+)\\[^\r\n]+");
        if(!location.Success||!int.TryParse(location.Groups[1].Value,out int disk)||!int.TryParse(location.Groups[2].Value,out int part))
            return No("Windows RE location could not be resolved. Manual recovery review required.");
        var match=inventory.Where(p=>p.DiskNumber==disk&&p.PartitionNumber==part).ToArray();
        if(match.Length!=1||PartitionPlanner.GuidValue(match[0].GptType)!=PartitionPlanner.Recovery||string.IsNullOrWhiteSpace(match[0].DiskId)||string.IsNullOrWhiteSpace(match[0].PartitionId))
            return No("Windows RE does not resolve to a known GPT recovery partition.");
        var found=match[0];
        if(expected!=null&&(found.DiskId!=expected.RecoveryDiskId||found.PartitionId!=expected.RecoveryPartitionId))
            return No("Registered Windows RE partition differs from the approved recovery identity.");
        return new(true,found.DiskId,found.PartitionId,"Windows RE reports enabled and resolves to the expected recovery partition. Actual recovery boot still requires VM or user verification.");
    }

    public static TransferTicket CreateTicket(PartitionEntry target, PartitionEntry donor, IReadOnlyList<PartitionEntry> inventory, long amount, RecoveryVerification recovery)
    {
        var plan=Build(PartitionGoal.Transfer,ExecutionMethod.GuidedOffline,target,donor,inventory,amount);
        if(!plan.Allowed)throw new InvalidOperationException(plan.Summary);
        if(!recovery.Allowed||string.IsNullOrWhiteSpace(recovery.DiskId)||string.IsNullOrWhiteSpace(recovery.PartitionId))throw new InvalidOperationException(recovery.Message);
        var before=inventory.Where(p=>p.DiskId==target.DiskId && p.DiskNumber==target.DiskNumber)
            .OrderBy(p=>p.Offset).Select(p=>new LayoutEntry(p.PartitionId,PartitionPlanner.GuidValue(p.GptType),p.Letter,p.Offset,p.Size)).ToArray();
        if(before.Any(p=>string.IsNullOrWhiteSpace(p.Id)) || before.Select(p=>p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=before.Length)
            throw new InvalidOperationException("Every partition on the disk needs a stable unique identity for resuming.");
        return new(2,Guid.NewGuid(),DateTime.UtcNow,WorkflowStage.AwaitingOffline,target.DiskId,target.DiskSize,target.PartitionId,donor.PartitionId,amount,before,plan.Summary,recovery.DiskId,recovery.PartitionId);
    }

    public static ResumeResult Verify(TransferTicket ticket, IReadOnlyList<PartitionEntry> inventory)
    {
        static ResumeResult No(string reason)=>new(false,false,null,0,reason);
        if(ticket.Version!=2 || string.IsNullOrWhiteSpace(ticket.RecoveryDiskId) || string.IsNullOrWhiteSpace(ticket.RecoveryPartitionId) || ticket.Stage!=WorkflowStage.AwaitingOffline || ticket.Amount<=0 || ticket.Amount%PartitionPlanner.MiB!=0 || ticket.DiskSize<=0 || ticket.Id==Guid.Empty || string.IsNullOrWhiteSpace(ticket.DiskId) || ticket.Before==null)
            return No("Saved approval is invalid or not awaiting offline completion.");
        var before=ticket.Before;
        if(before.Count<2 || before.Any(p=>string.IsNullOrWhiteSpace(p.Id) || p.Size<=0 || p.Offset<0 || p.Offset>ticket.DiskSize-p.Size) ||
            before.Select(p=>p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=before.Count)
            return No("Saved layout is incomplete or invalid.");
        var ordered=before.OrderBy(p=>p.Offset).ToArray();
        if(ordered.Zip(ordered.Skip(1),(l,r)=>l.Offset+l.Size>r.Offset).Any(x=>x))return No("Saved layout overlaps.");
        var target=before.SingleOrDefault(p=>p.Id==ticket.TargetId);
        var donor=before.SingleOrDefault(p=>p.Id==ticket.DonorId);
        if(target==null || donor==null || target.Id==donor.Id || target.Letter!="C" || donor.Letter=="" || target.GptType!=PartitionPlanner.BasicData ||
            donor.GptType!=PartitionPlanner.BasicData || target.Offset+target.Size>donor.Offset || ticket.Amount>=donor.Size ||
            ticket.Amount>ticket.DiskSize-target.Offset-target.Size)return No("Saved target, donor or requested amount is invalid.");
        var matching=inventory.Where(p=>p.DiskId==ticket.DiskId).ToArray();
        if(matching.Length!=before.Count || matching.Select(p=>p.DiskNumber).Distinct().Count()!=1 || matching.Any(p=>p.DiskSize!=ticket.DiskSize) ||
            matching.Select(p=>p.PartitionId).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=matching.Length)
            return No("Original disk identity, capacity or partition count no longer matches; do not proceed.");
        var c=matching.SingleOrDefault(p=>p.PartitionId==target.Id);
        var d=matching.SingleOrDefault(p=>p.PartitionId==donor.Id);
        if(c==null||d==null)return No("Original target or donor was not found.");
        var fault=PartitionPlanner.Guard(c)??PartitionPlanner.Guard(d);
        if(fault!=null)return No(fault);
        var between=before.Where(p=>p.Offset>=target.Offset+target.Size && p.Offset<donor.Offset).ToArray();
        if(between.Length>1 || between.Any(p=>p.GptType!=PartitionPlanner.Recovery || p.Size>4*PartitionPlanner.GiB))return No("Unsupported intervening layout.");
        long desired=target.Size+ticket.Amount;
        bool complete=c.Size==desired;
        if(c.Size!=target.Size && !complete)return No("Target size differs from both the original and approved target.");
        foreach(var old in before)
        {
            var now=matching.SingleOrDefault(p=>p.PartitionId==old.Id);
            if(now==null || PartitionPlanner.GuidValue(now.GptType)!=old.GptType || now.Letter!=old.Letter)return No("Partition identity, type or letter changed. Review manually.");
            long offset=old.Offset, size=old.Size;
            if(old.Id==donor.Id){offset+=ticket.Amount;size-=ticket.Amount;}
            else if(between.Any(p=>p.Id==old.Id))offset+=ticket.Amount;
            else if(old.Id==target.Id && complete)size=desired;
            if(now.Offset!=offset || now.Size!=size)return No($"Partition {old.Id} is not in the exact approved position/size. No further disk writes.");
        }
        var sorted=matching.OrderBy(p=>p.Offset).ToArray();
        if(sorted.Any(p=>p.Size<=0||p.Offset<0||p.Offset>p.DiskSize-p.Size) || sorted.Zip(sorted.Skip(1),(l,r)=>l.Offset+l.Size>r.Offset).Any(x=>x))
            return No("Resulting layout is invalid or overlapping.");
        if(complete)return new(true,true,c,desired,"Approved final geometry verified; no further disk write needed. Confirm WinRE and files before completing the ticket.");
        var resize=PartitionPlanner.Resize(c,ticket.Amount);
        if(!resize.Allowed || resize.NewSize!=desired)return No("Offline geometry matches but Windows does not currently permit final extension. "+resize.Message);
        return new(true,false,c,desired,"Offline move matches the exact approved geometry. Ready for final Windows resize after recovery/backup confirmation.");
    }
}
