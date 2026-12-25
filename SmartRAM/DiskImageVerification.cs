using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace SmartRAM;
public sealed record VerifiedImage(string Kind,long Bytes,string Sha256,bool LiveSource,string Message){public int LogicalSectorSize {get;init;}}
public static class DiskImageVerification
{
    public static async Task<VerifiedImage> VerifyAsync(string image,IProgress<string>? progress,CancellationToken ct)
    {
        image=FileBackupArchive.SafePath(image);string manifest=FileBackupArchive.SafePath(image+".manifest.json");
        using var meta=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(meta.Length>8*1024*1024)throw new InvalidDataException("Image manifest too large.");
        using var json=await JsonDocument.ParseAsync(meta,cancellationToken:ct);var r=json.RootElement;
        int version=r.GetProperty("Version").GetInt32();if(version is not (1 or 2))throw new InvalidDataException("Unsupported image manifest.");
        string kind=version==1?"Live volume":r.GetProperty("Kind").GetString()??"";
        if(version==2&&kind!="PhysicalDisk")throw new InvalidDataException("Unsupported image kind.");
        long expected=r.GetProperty("SourceLength").GetInt64(),copied=r.GetProperty("BytesCopied").GetInt64();
        string a=r.GetProperty("StreamSha256").GetString()??"",b=r.GetProperty("FileSha256").GetString()??"";
        if(expected<=0||expected!=copied||r.GetProperty("ReadErrors").GetInt32()!=0||!r.GetProperty("VerifiedStreamCopy").GetBoolean()||a.Length!=64||!a.All(Uri.IsHexDigit)||!a.Equals(b,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Image is incomplete, contains read errors, or lacks matching stream and file hashes.");
        using var source=new FileStream(image,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,true);
        if(source.Length!=expected)throw new InvalidDataException("Image length mismatch.");
        progress?.Report("Re-reading complete image and calculating SHA-256…");
        string actual=Convert.ToHexString(await SHA256.HashDataAsync(source,ct));
        if(!actual.Equals(a,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Image hash mismatch.");
        return new(kind,expected,actual,true,"Image bytes match the existing manifest. This is not proof of source consistency, manifest authenticity, restorability or bootability."){LogicalSectorSize=version==2&&r.TryGetProperty("LogicalSectorSize",out var sector)?sector.GetInt32():0};
    }
    public static string MigrationReview(PartitionEntry? source,PartitionEntry? target,IReadOnlyList<PartitionEntry> all)
    {
        if(source==null||target==null)return "Select source and destination disk anchors.";
        if(string.IsNullOrWhiteSpace(source.DiskId)||string.IsNullOrWhiteSpace(target.DiskId)||source.DiskId==target.DiskId||source.DiskNumber==target.DiskNumber)return "Blocked: source and target must have separate stable disk identities.";
        if(all.Any(p=>(p.DiskId==source.DiskId&&p.DiskNumber!=source.DiskNumber)||(p.DiskId==target.DiskId&&p.DiskNumber!=target.DiskNumber)))return "Blocked: duplicate disk identity.";
        if(source.DiskSize<=0||target.DiskSize<=0||target.DiskReadOnly||target.DiskOffline||target.DiskClustered||target.DiskOperational!="Online"||target.DiskHealth!="Healthy"||all.Any(p=>p.DiskNumber==target.DiskNumber&&(p.IsSystem||p.IsBoot||p.Letter=="C")))return "Blocked: protected, unhealthy or invalid destination.";
        if(target.DiskSize<source.DiskSize)return "Blocked for sector-for-sector migration: destination is smaller. Filesystem-aware shrinking and boot reconstruction require a separate tested engine.";
        return $"Review only — {source.DiskModel} ({source.DiskSize/(double)PartitionPlanner.GiB:F2} GiB) → {target.DiskModel} ({target.DiskSize/(double)PartitionPlanner.GiB:F2} GiB).\nA physical clone would overwrite the entire destination and may introduce duplicate GPT identifiers. Boot/EFI/WinRE, encryption, sector geometry, vendor drivers, offline consistency and verified external restoration must be tested. No physical destination write is supported.";
    }
}
