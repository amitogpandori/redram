using SmartRAM;
using System.Security.Cryptography;

if (args.Length!=3 || !int.TryParse(args[0],out int disk) || disk<=0 || !int.TryParse(args[1],out int part) || part<=0)
    throw new InvalidOperationException("Disposable virtual disk number, partition number and exact disk ID are required.");
if (!PartitionWindowsService.IsAdmin()) throw new InvalidOperationException("Admin required.");
const long G=PartitionPlanner.GiB;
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
async Task Verify(long size) {
    var p=await Current();
    if(p.Size!=size || !SHA256.HashData(await File.ReadAllBytesAsync(file)).SequenceEqual(hash))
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
} finally { File.Delete(file); }
