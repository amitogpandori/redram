using System.IO;
namespace SmartRAM;
internal static class PartitionQueueService
{
    internal static async Task<string> RunAsync(IReadOnlyList<PartitionEntry> before,QueuePreview plan,IProgress<string>? progress,CancellationToken ct)
    {
        if(!plan.Allowed||plan.Steps.Count==0||!PartitionWindowsService.IsAdmin())throw new InvalidOperationException("Reviewed batch and administrator required.");
        if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Resolve the offline transfer first.");
        var rebuilt=PartitionQueue.Build(before,plan.Steps.Select(x=>x.Request).ToList());
        if(!rebuilt.Allowed||!rebuilt.Steps.Select(x=>x.Description).SequenceEqual(plan.Steps.Select(x=>x.Description)))throw new InvalidOperationException("Batch review changed.");
        // Execute the rebuilt plan, not mutable caller-provided snapshots.
        plan=rebuilt;
        var expected=PartitionQueue.Copy(before);
        var disks=plan.Steps.Select(x=>x.Request.DiskId).Distinct().ToArray();
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RED RAM","BatchHistory");
        Directory.CreateDirectory(folder);string journal=Path.Combine(folder,"batch-"+Guid.NewGuid().ToString("N")+".log");
        using var log=new FileStream(journal,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        using var writer=new StreamWriter(log);
        void Record(string line){writer.WriteLine($"{DateTime.UtcNow:O} {line}");writer.Flush();log.Flush(true);}
        Record("APPROVED "+string.Join(" | ",plan.Steps.Select(x=>x.Description)));
        int completed=0;
        try{
            foreach(var step in plan.Steps){
                ct.ThrowIfCancellationRequested();
                if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Offline transfer appeared; batch stopped.");
                var block=PartitionWindowsService.PowerBlock()??PartitionWindowsService.PendingBlock();if(block!=null)throw new InvalidOperationException(block);
                var live=await PartitionWindowsService.ScanAsync();
                if(disks.Any(id=>!PartitionQueue.SameState(expected,live,id)))throw new InvalidOperationException("Reviewed state changed; no further writes.");
                var p=live.Single(x=>x.DiskId==step.Request.DiskId&&x.PartitionId==step.Request.PartitionId);
                Record("START "+step.Description);progress?.Report($"Step {completed+1}/{plan.Steps.Count}: {step.Description}");
                if(step.Request.Action is QueueAction.Rename or QueueAction.DriveLetter){
                    var m=PartitionMaintenance.Build(step.Request.Action==QueueAction.Rename?MaintenanceAction.Label:MaintenanceAction.Letter,p,live,0,step.Request.Value);
                    if(!m.Allowed||!m.Executable||m.Message!=step.Description)throw new InvalidOperationException("Fresh maintenance plan changed.");
                    await PartitionWindowsService.MaintainAsync(p,live,m,0,step.Request.Value);
                }else{
                    var delta=checked(step.Result.Size-p.Size);var m=PartitionPlanner.Resize(p,delta);
                    if(!m.Allowed||m.NewSize!=step.Result.Size)throw new InvalidOperationException("Fresh resize bounds changed.");
                    await PartitionWindowsService.ResizeAsync(p,m.NewSize);
                }
                PartitionQueue.ApplyExpected(expected,step);
                var after=await PartitionWindowsService.ScanAsync();
                if(disks.Any(id=>!PartitionQueue.SameState(expected,after,id)))throw new InvalidOperationException("Batch result differs; inspect disk before further writes.");
                completed++;Record("VERIFIED "+step.Description);
            }
            Record("COMPLETED");return $"Completed {completed}/{plan.Steps.Count} steps. Journal: {journal}";
        }catch(Exception ex){Record("STOP after "+completed+" verified steps: "+ex.Message);throw new InvalidOperationException($"Stopped after {completed}/{plan.Steps.Count} verified steps. No automatic rollback or retry. Journal: {journal}\n{ex.Message}",ex);}
    }
}
