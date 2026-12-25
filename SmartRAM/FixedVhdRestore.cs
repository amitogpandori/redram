using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
namespace SmartRAM;

/// <summary>Convert a complete verified 512-logical-sector raw disk image into a NEW fixed VHD file.
/// No physical drive write or automatic mount. VHD 1.0 footer per the Microsoft published format.</summary>
public static class FixedVhdRestore
{
    const long MaxSize=2040L*1024*1024*1024;
    internal static byte[] Footer(long size,Guid id)
    {
        if(size<3*1024*1024||size>MaxSize||size%512!=0||id==Guid.Empty)throw new InvalidDataException("Fixed VHD requires 3 MiB–2040 GiB, whole 512-byte sectors and a unique ID.");
        var b=new byte[512];Encoding.ASCII.GetBytes("conectix").CopyTo(b,0);
        void U32(int offset,uint number)=>BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(offset,4),number);
        void U64(int offset,ulong number)=>BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(offset,8),number);
        U32(8,2);U32(12,0x00010000);U64(16,ulong.MaxValue);
        U32(24,checked((uint)(DateTime.UtcNow-new DateTime(2000,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds));
        Encoding.ASCII.GetBytes("RDRM").CopyTo(b,28);U32(32,0x00010000);Encoding.ASCII.GetBytes("Wi2k").CopyTo(b,36);
        U64(40,(ulong)size);U64(48,(ulong)size);
        long total=Math.Min(size/512,65535L*16*255);long cylindersTimesHeads;int sectors,heads;
        if(total>=65535L*16*63){sectors=255;heads=16;cylindersTimesHeads=total/sectors;}
        else{
            sectors=17;cylindersTimesHeads=total/sectors;heads=(int)((cylindersTimesHeads+1023)/1024);heads=Math.Max(heads,4);
            if(cylindersTimesHeads>=heads*1024L||heads>16){sectors=31;heads=16;cylindersTimesHeads=total/sectors;}
            if(cylindersTimesHeads>=heads*1024L){sectors=63;heads=16;cylindersTimesHeads=total/sectors;}
        }
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(56,2),checked((ushort)(cylindersTimesHeads/heads)));b[58]=(byte)heads;b[59]=(byte)sectors;
        U32(60,2);id.ToByteArray(bigEndian:true).CopyTo(b,68);U32(64,~(uint)b.Sum(x=>(int)x));return b;
    }
    internal static async Task<VerifiedImage> RestoreAsync(string image,string vhd,Action? guard,IProgress<string>? progress,CancellationToken ct)
    {
        image=FileBackupArchive.SafePath(image);vhd=FileBackupArchive.SafePath(vhd);
        if(!Path.GetExtension(vhd).Equals(".vhd",StringComparison.OrdinalIgnoreCase)||File.Exists(vhd)||Directory.Exists(vhd)||File.Exists(vhd+".partial"))throw new IOException("Choose a NEW .vhd filename. Existing/partial files are not overwritten.");
        guard?.Invoke();var verified=await DiskImageVerification.VerifyAsync(image,progress,ct);
        if(verified.Kind!="PhysicalDisk"||verified.LogicalSectorSize!=512)throw new InvalidDataException("A verified whole-disk image with recorded 512-byte logical sectors is required. Older volume/unknown/4Kn images are blocked.");
        var footer=Footer(verified.Bytes,Guid.NewGuid());
        if(new DriveInfo(Path.GetPathRoot(vhd)!).AvailableFreeSpace<verified.Bytes+512)throw new IOException("Insufficient space for fixed-size VHD.");
        Directory.CreateDirectory(Path.GetDirectoryName(vhd)!);guard?.Invoke();string partial=vhd+".partial";long copied=0,next=0;
        using(var src=new FileStream(image,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,true))
        using(var dst=new FileStream(partial,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1024*1024,true))
        using(var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256)){
            if(src.Length!=verified.Bytes)throw new IOException("Image length changed.");
            var buffer=new byte[1024*1024];int n;
            while((n=await src.ReadAsync(buffer.AsMemory(),ct))!=0){
                ct.ThrowIfCancellationRequested();
                if(copied>=next){guard?.Invoke();progress?.Report($"Restoring into new VHD: {copied*100d/verified.Bytes:F1}%");next=copied+64L*1024*1024;}
                await dst.WriteAsync(buffer.AsMemory(0,n),ct);sha.AppendData(buffer,0,n);copied+=n;
            }
            await dst.FlushAsync(ct);dst.Flush(true);dst.Position=0;
            string hash=Convert.ToHexString(sha.GetHashAndReset());
            if(copied!=verified.Bytes||hash!=verified.Sha256||Convert.ToHexString(await SHA256.HashDataAsync(dst,ct))!=hash)throw new InvalidDataException("Restored payload failed verification.");
            dst.Position=copied;await dst.WriteAsync(footer,ct);await dst.FlushAsync(ct);dst.Flush(true);
            if(dst.Length!=copied+512)throw new IOException("VHD length mismatch.");
            dst.Position=copied;var check=new byte[512];await dst.ReadExactlyAsync(check,ct);if(!check.SequenceEqual(footer))throw new IOException("VHD footer readback mismatch.");
        }
        ct.ThrowIfCancellationRequested();guard?.Invoke();File.Move(partial,vhd,false);
        return new("Fixed VHD",verified.Bytes,verified.Sha256,true,"Raw payload restored into a new fixed VHD and readback verified. Mount or boot only in an isolated test VM; the source image may not be consistent or bootable."){LogicalSectorSize=512};
    }
}
