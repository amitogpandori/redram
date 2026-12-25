using System.Text.Json;
using System.IO;
using System.Text;
namespace SmartRAM;
internal static partial class PartitionWindowsService
{
    static string VisibilityFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"RED RAM","PartitionSafety");
    internal static List<VisibilityTicket> VisibilityTickets()
    {
        if(!Directory.Exists(VisibilityFolder))return new();
        return Directory.EnumerateFiles(VisibilityFolder,"hidden-*.json").Select(path=>JsonSerializer.Deserialize<VisibilityTicket>(File.ReadAllText(path))??throw new InvalidDataException("Invalid visibility receipt.")).ToList();
    }
    internal static async Task ChangeVisibilityAsync(VisibilityTicket ticket,bool restore)
    {
        if(!IsAdmin())throw new InvalidOperationException("Administrator required.");
        var block=PowerBlock()??PendingBlock();if(block!=null)throw new InvalidOperationException(block);
        var live=await ScanAsync();var p=ticket.Expected;
        if(restore){
            if(!VisibilityPlanner.CanRestore(ticket,live))throw new InvalidOperationException("Original partition or letter is not available; no change.");
        }else{
            var match=live.Single(x=>x.DiskId==p.DiskId&&x.PartitionId==p.PartitionId);
            if(VisibilityPlanner.Block(match,live)!=null||!MediaFormatPlanner.SameIdentity(p,match)||!PartitionWorkflow.SameLayout(ticket.Parts,live,p.DiskId))throw new InvalidOperationException("Visibility plan changed.");
        }
        string json=JsonSerializer.Serialize(ticket);
        string encoded=Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        await RunAsync(Common+"\n$raw=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+encoded+"'));$job=$raw|ConvertFrom-Json\n$restore=$"+(restore?"true":"false")+"\n"+"""
        $e=$job.Expected
        $folder=Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'RED RAM\PartitionSafety'
        [IO.Directory]::CreateDirectory($folder)|Out-Null
        $lock=[IO.File]::Open((Join-Path $folder 'write.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        $marker=Join-Path $folder 'pending.json'
        try{
          if(Test-Path -LiteralPath $marker){throw 'Unresolved prior write.'}
          if((Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')){throw 'Windows restart required.'}
          $receipt=Join-Path $folder ('hidden-'+([guid]$e.PartitionId).ToString('N')+'.json')
          if($restore){
            if(!(Test-Path -LiteralPath $receipt)){throw 'Original visibility receipt missing.'}
            $saved=[IO.File]::ReadAllText($receipt)|ConvertFrom-Json
            if($saved.Expected.PartitionId -cne $e.PartitionId -or $saved.Expected.DiskId -cne $e.DiskId -or $saved.Expected.Letter -cne $e.Letter -or $saved.Expected.VolumeId -cne $e.VolumeId -or $saved.Expected.Offset -ne $e.Offset -or $saved.Expected.Size -ne $e.Size){throw 'Visibility receipt mismatch.'}
          }elseif(Test-Path -LiteralPath $receipt){throw 'Existing visibility receipt.'}
          $ds=@(Get-Disk|Where-Object{[string]$_.UniqueId -ceq $e.DiskId})
          if($ds.Count -ne 1 -or $ds[0].Number -ne $e.DiskNumber){throw 'Disk identity changed.'}
          $d=$ds[0]
          if($d.Size -ne $e.DiskSize -or $d.IsReadOnly -or $d.IsOffline -or $d.IsClustered -or $d.HealthStatus -ne 'Healthy' -or ($d.OperationalStatus -join ',') -ne 'Online' -or $d.PartitionStyle -ne 'GPT' -or [string]$d.BusType -notin @('NVMe','SATA','ATA','SAS','Virtual','File Backed Virtual')){throw 'Disk protection failed.'}
          $parts=@(Get-Partition -DiskNumber $d.Number)
          if($parts.Count -ne $job.Parts.Count -or $d.NumberOfPartitions -ne $parts.Count){throw 'Partition count changed.'}
          foreach($old in $job.Parts){
            $found=@($parts|Where-Object{[string]$_.Guid -ceq $old.PartitionId})
            if($found.Count -ne 1 -or $found[0].Offset -ne $old.Offset -or $found[0].Size -ne $old.Size -or [string]$found[0].GptType -ne $old.GptType){throw 'Partition geometry changed.'}
          }
          $p=Get-Partition -DiskNumber $d.Number -PartitionNumber $e.PartitionNumber
          if([string]$p.Guid -cne $e.PartitionId -or $p.IsBoot -or $p.IsSystem -or $p.IsHidden -or $p.IsReadOnly -or $p.IsOffline -or ([string]$p.GptType).Trim([char[]]'{}') -ne 'ebd0a0a2-b9e5-4433-87c0-68b6b72699c7' -or $e.Letter -notmatch '^[D-Z]$' -or ($e.Letter+':') -eq $env:SystemDrive){throw 'Protected or changed partition.'}
          $v=@(Get-Volume -Partition $p)
          if($v.Count -ne 1 -or [string]$v[0].UniqueId -cne $e.VolumeId -or $v[0].FileSystem -ne 'NTFS' -or $v[0].HealthStatus -ne 'Healthy' -or ($v[0].OperationalStatus -join ',') -ne 'OK'){throw 'Volume identity or health changed.'}
          $path=$e.Letter+':\'
          $other=@($p.AccessPaths|Where-Object{$_ -and $_ -ne $path -and !($_.StartsWith('\\?\Volume{') -and $_.EndsWith('}\'))})
          if($other.Count -gt 0){throw 'Additional mount points exist.'}
          if($restore){
            if([string]$p.DriveLetter -match '^[A-Z]$' -or @(Get-Volume|Where-Object{[string]$_.DriveLetter -eq $e.Letter}).Count -ne 0 -or @(Get-PSDrive -PSProvider FileSystem|Where-Object{$_.Name -eq $e.Letter}).Count -ne 0){throw 'Original letter unavailable.'}
          }else{
            if([string]$p.DriveLetter -cne $e.Letter -or $path -notin $p.AccessPaths -or (Encryption $e.Letter) -ne 'Decrypted' -or (Dirty $e.Letter) -ne 'Clean'){throw 'Volume letter, encryption or filesystem changed.'}
            if(@(Get-CimInstance Win32_PageFileUsage|Where-Object{$_.Name -like ($e.Letter+':\*')}).Count -gt 0){throw 'Pagefile uses this volume.'}
          }
          $bytes=[Text.Encoding]::UTF8.GetBytes($raw)
          $stream=[IO.File]::Open($marker,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read);try{$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
          if($restore){Add-PartitionAccessPath -InputObject $p -AccessPath $path -ErrorAction Stop}
          else{Remove-PartitionAccessPath -InputObject $p -AccessPath $path -ErrorAction Stop}
          $after=Get-Partition -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber
          $afterVolume=@(Get-Volume -Partition $after)
          if([string]$after.Guid -cne $e.PartitionId -or $after.Offset -ne $e.Offset -or $after.Size -ne $e.Size -or $afterVolume.Count -ne 1 -or [string]$afterVolume[0].UniqueId -cne $e.VolumeId){throw 'Identity verification failed.'}
          if($restore){
            if([string]$after.DriveLetter -cne $e.Letter -or (Dirty $e.Letter) -ne 'Clean'){throw 'Restore verification failed.'}
            [IO.File]::Move($receipt,(Join-Path $folder ('restored-'+[guid]::NewGuid().ToString('N')+'.json')))
            [IO.File]::Move($marker,(Join-Path $folder ('completed-visibility-'+[guid]::NewGuid().ToString('N')+'.json')))
          }else{
            if([string]$after.DriveLetter -match '^[A-Z]$' -or $path -in $after.AccessPaths){throw 'Drive letter removal not verified.'}
            [IO.File]::Move($marker,$receipt)
          }
          'Visibility operation verified.'
        }finally{$lock.Dispose()}
        """);
    }
}
