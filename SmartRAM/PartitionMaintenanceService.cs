using System.Text;
using System.Text.Json;

namespace SmartRAM;

internal static partial class PartitionWindowsService
{
    internal static async Task MaintainAsync(PartitionEntry selected,IReadOnlyList<PartitionEntry> reviewed,MaintenancePlan plan,long amount,string value)
    {
        if(!IsAdmin()||!plan.Allowed||!plan.Executable)throw new InvalidOperationException("Approved supported write and administrator required.");
        var block=PowerBlock()??PendingBlock();if(block!=null)throw new InvalidOperationException(block);
        var current=await ScanAsync();
        if(!PartitionWorkflow.SameLayout(reviewed,current,selected.DiskId))throw new InvalidOperationException("Disk geometry changed; preview again.");
        var p=current.Single(x=>x.DiskId==selected.DiskId&&x.PartitionId==selected.PartitionId);
        var fresh=PartitionMaintenance.Build(plan.Action,p,current,amount,value);
        if(fresh!=plan)throw new InvalidOperationException("Maintenance plan changed; preview and approve again.");
        var payload=Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{Expected=p,Parts=current.Where(x=>x.DiskId==p.DiskId).ToArray(),Action=plan.Action.ToString(),plan.Offset,plan.Size,plan.Value})));
        string script=Common+"\n$job = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+payload+"')) | ConvertFrom-Json\n"+"""
        $e=$job.Expected
        $folder=Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'RED RAM\PartitionSafety'
        [IO.Directory]::CreateDirectory($folder)|Out-Null
        $lock=[IO.File]::Open((Join-Path $folder 'write.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        $marker=Join-Path $folder 'pending.json'
        try {
          if([IO.File]::Exists($marker)){throw 'Unresolved previous write.'}
          if((Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')){throw 'Windows restart required.'}
          $matching=@(Get-Disk | Where-Object {[string]$_.UniqueId -ceq [string]$e.DiskId})
          if($matching.Count -ne 1 -or $matching[0].Number -ne $e.DiskNumber){throw 'Disk identity changed.'}
          $d=$matching[0]
          if($d.Size -ne $e.DiskSize -or $d.IsOffline -or $d.IsReadOnly -or $d.IsClustered -or $d.HealthStatus -ne 'Healthy' -or ($d.OperationalStatus -join ',') -ne 'Online' -or $d.PartitionStyle -ne 'GPT' -or [string]$d.BusType -notin @('NVMe','SATA','ATA','SAS','Virtual','File Backed Virtual')){throw 'Disk protection or health check failed.'}
          $parts=@(Get-Partition -DiskNumber $d.Number | Sort-Object Offset)
          if($parts.Count -ne $job.Parts.Count -or $parts.Count -ne $d.NumberOfPartitions){throw 'Partition count changed.'}
          foreach($old in $job.Parts){
            $found=@($parts|Where-Object{[string]$_.Guid -ceq [string]$old.PartitionId})
            if($found.Count -ne 1 -or $found[0].Size -ne $old.Size -or $found[0].Offset -ne $old.Offset -or [string]$found[0].GptType -ne $old.GptType){throw 'Partition geometry/identity changed.'}
          }
          $p=Get-Partition -DiskNumber $d.Number -PartitionNumber $e.PartitionNumber
          $c=Describe $d $p
          if($c.PartitionId -cne $e.PartitionId -or $c.Size -ne $e.Size -or $c.Offset -ne $e.Offset){throw 'Selected partition changed.'}
          if($job.Action -notin @('Create','Split','Label','Letter','Delete')){throw 'Unsupported write.'}
          if($job.Action -ne 'Create'){
            if($p.IsBoot -or $p.IsSystem -or $c.Protected -or $c.Letter -eq 'C' -or ($c.Letter+':') -eq $env:SystemDrive -or $c.GptType.Trim([char[]]'{}') -ne 'ebd0a0a2-b9e5-4433-87c0-68b6b72699c7' -or $c.FileSystem -ne 'NTFS' -or $c.Encryption -ne 'Decrypted' -or $c.DirtyState -ne 'Clean' -or $c.Health -ne 'Healthy' -or $c.VolumeOperational -ne 'OK' -or $c.Letter -cne $e.Letter -or $c.VolumeLabel -cne $e.VolumeLabel){throw 'Protected, changed, encrypted, dirty or unhealthy volume.'}
            $paging=@(Get-CimInstance Win32_PageFileUsage -ErrorAction Stop | Where-Object { $_.Name -like ($c.Letter+':\*') })
            if($paging.Count -gt 0){throw 'Pagefile uses this volume.'}
          }
          $start=[long]$job.Offset;$size=[long]$job.Size
          if($job.Action -in @('Create','Split')){
            if($start -lt 1MB -or $start%1MB -ne 0 -or $size -lt 1MB -or $size%1MB -ne 0 -or $start -gt ($d.Size-1MB-$size)){throw 'Invalid aligned extent.'}
            foreach($part in $parts){
              if($job.Action -eq 'Split' -and $part.PartitionNumber -eq $p.PartitionNumber){continue}
              if($start -lt ($part.Offset+$part.Size) -and ($start+$size) -gt $part.Offset){throw 'Approved extent overlaps an existing partition.'}
            }
            if($job.Action -eq 'Split'){
              $target=$c.Size-$size
              if($target -lt $c.Min -or $target -ge $c.Size -or $start -ne ($c.Offset+$target) -or $c.Free-$size -lt 10GB -or $c.Free-$size -lt $target/10){throw 'Current shrink limit blocks split.'}
            }
          }
          if($job.Action -eq 'Letter' -and ($job.Value -notmatch '^[D-Z]$' -or @(Get-Volume | Where-Object {[string]$_.DriveLetter -eq $job.Value}).Count -ne 0 -or @(Get-PSDrive -PSProvider FileSystem | Where-Object {$_.Name -eq $job.Value}).Count -ne 0)){throw 'Drive letter unavailable.'}
          $record=[Text.Encoding]::UTF8.GetBytes(($job|ConvertTo-Json -Depth 5 -Compress))
          $stream=[IO.File]::Open($marker,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
          try{$stream.Write($record,0,$record.Length);$stream.Flush($true)}finally{$stream.Dispose()}
          $new=$null
          switch($job.Action){
            'Label' { Set-Volume -DriveLetter $c.Letter -NewFileSystemLabel $job.Value -ErrorAction Stop }
            'Letter' { Set-Partition -InputObject $p -NewDriveLetter $job.Value -ErrorAction Stop }
            'Delete' { Remove-Partition -InputObject $p -Confirm:$false -ErrorAction Stop }
            'Split' {
              $beforeVolume=Get-Volume -DriveLetter $c.Letter
              Resize-Partition -InputObject $p -Size $target -Confirm:$false -ErrorAction Stop
              $shrunk=Get-Partition -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber
              if($shrunk.Size -ne $target -or $shrunk.Offset -ne $c.Offset -or [string]$shrunk.Guid -cne $c.PartitionId -or (Dirty $c.Letter) -ne 'Clean'){throw 'Shrink verification failed; no new partition created.'}
              $afterVolume=Get-Volume -DriveLetter $c.Letter
              if($afterVolume.HealthStatus -ne 'Healthy' -or $afterVolume.FileSystem -ne 'NTFS' -or [Math]::Abs(([long]$afterVolume.Size-[long]$beforeVolume.Size)+$size) -gt 64MB){throw 'Filesystem shrink verification failed; no new partition created.'}
              $new=New-Partition -DiskNumber $d.Number -Offset $start -Size $size -GptType '{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}' -ErrorAction Stop
            }
            'Create' { $new=New-Partition -DiskNumber $d.Number -Offset $start -Size $size -GptType '{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}' -ErrorAction Stop }
          }
          $after=@(Get-Partition -DiskNumber $d.Number)
          $expectedCount=$parts.Count
          if($job.Action -in @('Create','Split')){$expectedCount++}
          if($job.Action -eq 'Delete'){$expectedCount--}
          if($after.Count -ne $expectedCount){throw 'Post-write partition count differs.'}
          foreach($old in $job.Parts){
            $found=@($after|Where-Object{[string]$_.Guid -ceq [string]$old.PartitionId})
            if($job.Action -eq 'Delete' -and $old.PartitionId -ceq $e.PartitionId){if($found.Count -ne 0){throw 'Delete verification failed.'};continue}
            $expectedSize=[long]$old.Size
            if($job.Action -eq 'Split' -and $old.PartitionId -ceq $e.PartitionId){$expectedSize=$target}
            if($found.Count -ne 1 -or $found[0].Size -ne $expectedSize -or $found[0].Offset -ne $old.Offset -or [string]$found[0].GptType -ne $old.GptType){throw 'Unexpected partition change; recovery review required.'}
          }
          if($job.Action -in @('Create','Split')){
            if($null -eq $new -or $new.Offset -ne $start -or $new.Size -ne $size -or @($after|Where-Object{[string]$_.Guid -ceq [string]$new.Guid}).Count -ne 1){throw 'New partition geometry not verified.'}
          }
          if($job.Action -eq 'Label' -and (Get-Volume -DriveLetter $c.Letter).FileSystemLabel -cne $job.Value){throw 'Label verification failed.'}
          if($job.Action -eq 'Letter'){
            $changed=Get-Partition -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber
            if([string]$changed.DriveLetter -cne $job.Value){throw 'Letter verification failed.'}
          }
          $verified=Join-Path $folder ('completed-'+[guid]::NewGuid().ToString('N')+'.json')
          [IO.File]::Move($marker,$verified)
          'Maintenance operation completed and geometry verified.'
        }finally{$lock.Dispose()}
        """;
        await RunAsync(script);
    }
}
