using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SmartRAM;

public sealed record RecoveryVolume(string VolumeId,int DiskNumber,long Offset,long Length);
public sealed record RecoveryDestination(RecoveryVolume Source,RecoveryVolume Destination,string Path);
public static class RecoverySafety
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern bool GetVolumeNameForVolumeMountPointW(string path,StringBuilder name,uint length);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle handle,uint code,IntPtr input,uint inputLength,[Out] byte[] output,uint outputLength,out uint returned,IntPtr overlapped);

    [DllImport("kernel32.dll",EntryPoint="DeviceIoControl",SetLastError=true)]
    static extern bool QueryDevice(SafeFileHandle handle,uint code,byte[] input,uint inputLength,[Out] byte[] output,uint outputLength,out uint returned,IntPtr overlapped);
    static void RequireDirectDisk(int disk)
    {
        using var h=CreateFileW(@"\\.\PhysicalDrive"+disk,0,7,IntPtr.Zero,3,0,IntPtr.Zero);
        var query=new byte[12]; // StorageDeviceProperty, PropertyStandardQuery
        var descriptor=new byte[4096];
        if(h.IsInvalid||!QueryDevice(h,0x002D1400,query,(uint)query.Length,descriptor,(uint)descriptor.Length,out var length,IntPtr.Zero)||length<36)
            throw new InvalidOperationException("Direct hardware identity unavailable; recovery write blocked.");
        uint bus=BitConverter.ToUInt32(descriptor,28);
        // ATA, USB, SAS, SATA, NVMe. Unknown, virtual, RAID, iSCSI and Storage Spaces fail closed.
        if(bus is not (3 or 7 or 10 or 11 or 17))throw new InvalidOperationException("Virtual or complex disk backing cannot be proven independent; use a direct external USB disk.");
    }

    public static RecoveryVolume ParseSingleExtent(byte[] bytes,int returned,string volumeId)
    {
        // DISK_EXTENT aligned to 8 bytes; this app targets x64 Windows.
        if(returned<32||returned>bytes.Length||BitConverter.ToUInt32(bytes,0)!=1||string.IsNullOrWhiteSpace(volumeId))
            throw new InvalidOperationException("Unknown or multi-disk volume extent; recovery destination cannot be proven safe.");
        int disk=BitConverter.ToInt32(bytes,8);
        long offset=BitConverter.ToInt64(bytes,16),length=BitConverter.ToInt64(bytes,24);
        if(disk<0||offset<0||length<=0||offset>long.MaxValue-length)throw new InvalidOperationException("Invalid physical volume extent.");
        return new(volumeId,disk,offset,length);
    }
    public static bool IsSeparate(RecoveryVolume source,RecoveryVolume destination)=>
        !string.Equals(source.VolumeId,destination.VolumeId,StringComparison.OrdinalIgnoreCase)&&source.DiskNumber!=destination.DiskNumber;
    public static RecoveryVolume Inspect(string letter)
    {
        letter=letter.TrimEnd('\\').ToUpperInvariant();
        if(letter.Length!=2||letter[0]<'A'||letter[0]>'Z'||letter[1]!=':')throw new InvalidOperationException("Only explicit local drive letters are supported.");
        var volume=new StringBuilder(128);
        if(!GetVolumeNameForVolumeMountPointW(letter+"\\",volume,(uint)volume.Capacity))throw new Win32Exception(Marshal.GetLastWin32Error(),"Volume identity unavailable.");
        using var h=CreateFileW(@"\\.\"+letter,0,7,IntPtr.Zero,3,0,IntPtr.Zero);
        if(h.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Volume device unavailable.");
        var bytes=new byte[4096];
        if(!DeviceIoControl(h,0x00560000,IntPtr.Zero,0,bytes,(uint)bytes.Length,out var returned,IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Physical disk extent unavailable.");
        return ParseSingleExtent(bytes,(int)returned,volume.ToString());
    }
    public static RecoveryDestination Validate(string source,string destination)
    {
        string full=Path.GetFullPath(destination);
        string root=Path.GetPathRoot(full)??throw new InvalidOperationException("Destination root unavailable.");
        if(root.Length!=3||root[1]!=':'||root[2]!='\\')throw new InvalidOperationException("Use a local destination on a different physical disk.");
        // Reject mounted-folder, junction, symbolic-link and other reparse paths.
        for(string? path=full;path!=null;path=Path.GetDirectoryName(path)){
            try{if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Destination reparse or mounted-folder path is not supported.");}
            catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            if(string.Equals(path,root,StringComparison.OrdinalIgnoreCase))break;
        }
        var from=Inspect(source);var to=Inspect(root[..2]);
        if(!IsSeparate(from,to))throw new InvalidOperationException("Recovery destination is on the SAME physical disk. Select a separate drive, not another partition.");
        RequireDirectDisk(from.DiskNumber);RequireDirectDisk(to.DiskNumber);
        return new(from,to,full);
    }
}
