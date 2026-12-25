using SmartRAM;
using System.Security.Cryptography;

if (args.Length is not (3 or 4) || !int.TryParse(args[0],out int disk) || disk<=0 || !int.TryParse(args[1],out int part) || part<=0)
    throw new InvalidOperationException("Disposable virtual disk number, partition number and exact disk ID are required.");
if (!PartitionWindowsService.IsAdmin()) throw new InvalidOperationException("Admin required.");
const long G=PartitionPlanner.GiB;
if(args.Length==4){
    if(args[3]!="--format"||Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")throw new InvalidOperationException("Synthetic format test only.");
    var list=await PartitionWindowsService.ScanAsync();
    var target=list.Single(x=>x.DiskNumber==disk&&x.PartitionNumber==part&&x.DiskId==args[2]);
    if(target.Bus is not ("Virtual" or "File Backed Virtual")||target.Letter is "" or "C"||target.Size<1*G||target.Size>5*G||target.IsBoot||target.IsSystem||target.Style!="MBR")throw new InvalidOperationException("Only newly created MBR lab partition.");
    var plan=MediaFormatPlanner.Build(target,list,"exFAT","MEDIA",true);
    if(!plan.Allowed)throw new InvalidOperationException(plan.Message);
    var marker=Path.Combine(target.Letter+":\\","before-format.txt");File.WriteAllText(marker,"synthetic test only");
    await PartitionWindowsService.FormatMediaAsync(target,plan,true);
    var verified=(await PartitionWindowsService.ScanAsync()).Single(x=>x.DiskId==target.DiskId&&x.PartitionNumber==part);
    if(verified.FileSystem!="exFAT"||verified.VolumeLabel!="MEDIA"||verified.Size!=target.Size||verified.Offset!=target.Offset||File.Exists(marker))throw new Exception("Format verification failed.");
    Console.WriteLine("PASS actual isolated MBR VHDX NTFS to exFAT quick format");return;
}

async Task<PartitionEntry> Current() {
    var p=(await PartitionWindowsService.ScanAsync()).Single(x=>x.DiskNumber==disk&&x.PartitionNumber==part&&x.DiskId==args[2]);
    if (p.Letter is "" or "C" || p.Bus is not ("Virtual" or "File Backed Virtual") || p.Size<15*G || p.Size>33*G)
        throw new InvalidOperationException("Not the expected disposable virtual disk; no operation performed.");
    return p;
}
var original=await Current();
var file=Path.Combine(original.Letter+":\\","redram-integration-"+Guid.NewGuid().ToString("N")+".bin");
byte[] data=RandomNumberGenerator.GetBytes(1024*1024);
await File.WriteAllBytesAsync(file,data);
var hash=SHA256.HashData(data);
var fileName=Path.GetFileName(file);
async Task Verify(long size) {
    var p=await Current();
    if(p.Size!=size || !SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(p.Letter+":\\",fileName))).SequenceEqual(hash))
        throw new InvalidOperationException("Size or data-integrity verification failed.");
}
try {
    if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
        throw new InvalidOperationException("Interruption/lock simulation requires disposable hosted Windows runner.");
    var before=await Current();
    string safety=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"RED RAM","PartitionSafety");
    Directory.CreateDirectory(safety);
    string marker=Path.Combine(safety,"pending.json");
    if(File.Exists(marker)) throw new InvalidOperationException("Unexpected existing operation marker; do not clear it.");
    using(var testMarker=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){
        byte[] message=System.Text.Encoding.UTF8.GetBytes("synthetic CI test marker");
        testMarker.Write(message);testMarker.Flush(true);
    }
    try {
        bool blocked=false;
        try { await PartitionWindowsService.ResizeAsync(before,before.Size-G); }
        catch(InvalidOperationException e) when(e.Message.Contains("earlier write")) { blocked=true; }
        if(!blocked)throw new Exception("Unresolved write was not blocked.");
        await Verify(before.Size);
        Console.WriteLine("PASS interrupted-write marker prevents a second write");
    } finally { File.Delete(marker); }
    using(var held=new FileStream(Path.Combine(safety,"write.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
        bool blocked=false;
        try { await PartitionWindowsService.ResizeAsync(before,before.Size-G); }
        catch(InvalidOperationException){blocked=true;}
        if(!blocked)throw new Exception("Concurrent write was not blocked.");
        await Verify(before.Size);
        Console.WriteLine("PASS concurrent write blocked");
    }
    var shrink=PartitionPlanner.Resize(before,-G);
    if(!shrink.Allowed)throw new InvalidOperationException(shrink.Message);
    await PartitionWindowsService.ResizeAsync(before,shrink.NewSize);
    await Verify(shrink.NewSize);
    Console.WriteLine("PASS real virtual NTFS shrink and file SHA256");
    bool staleRejected=false;
    try {await PartitionWindowsService.ResizeAsync(before,shrink.NewSize);}
    catch(InvalidOperationException){staleRejected=true;}
    if(!staleRejected)throw new Exception("Stale geometry not rejected.");
    await Verify(shrink.NewSize);
    var smaller=await Current();
    var grow=PartitionPlanner.Resize(smaller,G);
    if(!grow.Allowed)throw new InvalidOperationException(grow.Message);
    await PartitionWindowsService.ResizeAsync(smaller,grow.NewSize);
    await Verify(original.Size);
    Console.WriteLine("PASS stale geometry rejection and real virtual NTFS extend with file SHA256");
    // All maintenance writes are on the same disposable synthetic VHDX only.
    async Task Do(MaintenanceAction type,long amount,string input){
        var live=await Current();var snapshot=await PartitionWindowsService.ScanAsync();
        var op=PartitionMaintenance.Build(type,live,snapshot,amount,input);
        if(!op.Executable||!op.Allowed)throw new InvalidOperationException(op.Message);
        await PartitionWindowsService.MaintainAsync(live,snapshot,op,amount,input);
    }
    var sourceExtent=RecoverySafety.Inspect(original.Letter+":");
    var hostExtent=RecoverySafety.Inspect("C:");
    if(!RecoverySafety.IsSeparate(sourceExtent,hostExtent))throw new Exception("Physical test disk not separate.");
    bool sameBlocked=false;
    try{RecoverySafety.Validate(original.Letter+":",file);}catch(InvalidOperationException){sameBlocked=true;}
    if(!sameBlocked)throw new Exception("Source destination not blocked.");
    Console.WriteLine("PASS live Windows volume extent and same-source destination blocker");
    var inventory=await PartitionWindowsService.ScanAsync();
    var used=inventory.Select(x=>x.Letter).ToHashSet();
    string newLetter=new[]{"Z","Y","X","W","V"}.First(x=>!used.Contains(x)&&!Directory.Exists(x+":\\"));
    var queue=PartitionQueue.Build(inventory,new[]{
        new QueueRequest(original.DiskId,original.PartitionId,QueueAction.Rename,"REDRAM_VERIFIED",0),
        new QueueRequest(original.DiskId,original.PartitionId,QueueAction.DriveLetter,newLetter,0),
        new QueueRequest(original.DiskId,original.PartitionId,QueueAction.DriveLetter,original.Letter,0)});
    if(!queue.Allowed)throw new InvalidOperationException(queue.Message);
    await PartitionQueueService.RunAsync(inventory,queue,null,CancellationToken.None);
    await Verify(original.Size);
    Console.WriteLine("PASS real approved rename and drive letter batch with file SHA256");
    var visibilitySnapshot=await PartitionWindowsService.ScanAsync();
    var visible=await Current();
    var receipt=new VisibilityTicket(visible,visibilitySnapshot.Where(x=>x.DiskId==visible.DiskId).ToArray());
    await PartitionWindowsService.ChangeVisibilityAsync(receipt,false);
    var hidden=await PartitionWindowsService.ScanAsync();
    if(!VisibilityPlanner.CanRestore(receipt,hidden)||hidden.Single(x=>x.DiskId==visible.DiskId&&x.PartitionId==visible.PartitionId).Letter!="")throw new Exception("Hidden volume not verified.");
    var saved=PartitionWindowsService.VisibilityTickets().Single(x=>x.Expected.PartitionId==visible.PartitionId);
    await PartitionWindowsService.ChangeVisibilityAsync(saved,true);
    await Verify(original.Size);
    Console.WriteLine("PASS actual virtual disk letter hide/restore and sentinel hash");
    await Do(MaintenanceAction.Create,G,"");
    await Verify(original.Size);
    await Do(MaintenanceAction.Split,G,"");
    await Verify(original.Size-G);
    Console.WriteLine("PASS new unformatted partition and split with original file intact");
    File.Delete(file);
    await Do(MaintenanceAction.Delete,0,"");
    var remaining=await PartitionWindowsService.ScanAsync();
    if(remaining.Any(x=>x.DiskId==original.DiskId&&x.PartitionId==original.PartitionId))throw new Exception("Synthetic deletion not verified.");
    Console.WriteLine("PASS explicitly scoped deletion on disposable virtual disk");
} finally { if(File.Exists(file))File.Delete(file); }
