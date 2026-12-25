using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
namespace SmartRAM;
internal sealed record DiskImageReview(PartitionEntry Anchor,RecoveryDestination Placement,IReadOnlyList<PartitionEntry> Inventory);
internal static class PhysicalDiskImageService
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sec,uint create,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle h,uint code,IntPtr input,uint inputLength,out long output,uint outputLength,out uint returned,IntPtr overlapped);
    internal static DiskImageReview Review(PartitionEntry p,IReadOnlyList<PartitionEntry> inventory,string file)
    {
        if(!PartitionWindowsService.IsAdmin())throw new InvalidOperationException("Administrator access required for read-only disk imaging.");
        if(p.Letter.Length!=1||string.IsNullOrWhiteSpace(p.DiskId)||p.DiskSize<=0||p.DiskOffline||p.DiskClustered||p.DiskOperational!="Online"||p.Bus is not ("USB" or "NVMe" or "SATA" or "ATA" or "SAS"))throw new InvalidOperationException("Direct, readable disk identity required.");
        if(inventory.Any(x=>x.DiskId==p.DiskId&&x.DiskNumber!=p.DiskNumber)||!inventory.Any(x=>x.DiskId==p.DiskId&&x.PartitionId==p.PartitionId&&x.Offset==p.Offset&&x.Letter==p.Letter))throw new InvalidOperationException("Missing or duplicate disk identity.");
        var placement=RecoverySafety.Validate(p.Letter+":",file);
        if(placement.Source.DiskNumber!=p.DiskNumber||placement.Source.Offset!=p.Offset||placement.Source.Length!=p.Size)throw new InvalidOperationException("Volume extent does not match the selected disk anchor.");
        if(new DriveInfo(Path.GetPathRoot(placement.Path)!).AvailableFreeSpace<p.DiskSize)throw new IOException("Destination lacks free space for the entire disk image.");
        if(File.Exists(placement.Path)||File.Exists(placement.Path+".manifest.json")||File.Exists(placement.Path+".manifest.pending")||File.Exists(placement.Path+".badblocks.csv"))throw new IOException("Choose a new image filename; no resume or overwrite.");
        return new(p,placement,PartitionQueue.Copy(inventory));
    }
    internal static async Task<VerifiedImage> CreateAsync(DiskImageReview review,IProgress<string>? progress,CancellationToken ct)
    {
        var p=review.Anchor;var placement=review.Placement;string dest=placement.Path;
        var inventory=await PartitionWindowsService.ScanAsync();
        if(!PartitionQueue.SameState(review.Inventory,inventory,p.DiskId))throw new InvalidOperationException("Source disk layout changed; review again.");
        var live=inventory.Single(x=>x.DiskId==p.DiskId&&x.PartitionNumber==p.PartitionNumber&&x.Offset==p.Offset);
        if(Review(live,inventory,dest).Placement!=placement)throw new InvalidOperationException("Physical mapping changed.");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if(RecoverySafety.Validate(p.Letter+":",dest)!=placement)throw new InvalidOperationException("Physical mapping changed.");
        using var handle=CreateFileW(@"\\.\PhysicalDrive"+p.DiskNumber,0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid||!DeviceIoControl(handle,0x0007405C,IntPtr.Zero,0,out long length,8,out uint returned,IntPtr.Zero)||returned<8||length!=p.DiskSize)
            throw new IOException("Physical disk read handle/size could not be confirmed.");
        using var input=new FileStream(handle,FileAccess.Read,1024*1024,false);
        using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1024*1024,true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[1024*1024];long done=0,nextCheck=0;
        while(done<length){
            ct.ThrowIfCancellationRequested();
            if(done>=nextCheck){if(RecoverySafety.Validate(p.Letter+":",dest)!=placement)throw new IOException("Source or destination mapping changed.");nextCheck=done+64L*1024*1024;progress?.Report($"Reading whole disk: {done*100d/length:F1}%");}
            int want=(int)Math.Min(buffer.Length,length-done);
            int n=await input.ReadAsync(buffer.AsMemory(0,want),ct);
            if(n!=want)throw new IOException("Short disk read; incomplete image preserved.");
            await output.WriteAsync(buffer.AsMemory(0,n),ct);hash.AppendData(buffer,0,n);done+=n;
        }
        await output.FlushAsync(ct);output.Flush(true);output.Position=0;
        string intended=Convert.ToHexString(hash.GetHashAndReset());progress?.Report("Verifying complete disk image SHA-256…");
        string actual=Convert.ToHexString(await SHA256.HashDataAsync(output,ct));
        if(done!=length||intended!=actual||RecoverySafety.Validate(p.Letter+":",dest)!=placement)throw new IOException("Image verification failed.");
        var final=await PartitionWindowsService.ScanAsync();
        if(!PartitionQueue.SameState(review.Inventory,final,p.DiskId))throw new IOException("Source geometry changed during imaging.");
        // Only a fully read and hashed file receives a final manifest. No physical restore or raw writes.
        string pending=dest+".manifest.pending";
        using(var stream=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){
            await JsonSerializer.SerializeAsync(stream,new{Version=2,Kind="PhysicalDisk",SourceDisk=p.DiskId,SourceModel=p.DiskModel,LogicalSectorSize=p.LogicalSectorSize,SourceLength=length,BytesCopied=done,ReadErrors=0,StreamSha256=intended,FileSha256=actual,VerifiedStreamCopy=true,LiveDisk=true,RestoreVerified=false,Partitions=review.Inventory.Where(x=>x.DiskId==p.DiskId).Select(x=>new{x.PartitionId,x.Offset,x.Size,x.GptType,x.MbrType})},cancellationToken:ct);
            stream.Flush(true);
        }
        File.Move(pending,dest+".manifest.json",false);
        return new("PhysicalDisk",length,actual,true,"Whole disk image matches read stream; live disk may have changed while reading. Not boot-tested or restore-tested.");
    }
}
