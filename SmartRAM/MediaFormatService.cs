using System.Text;
using System.Text.Json;
namespace SmartRAM;
internal static partial class PartitionWindowsService
{
    internal static async Task FormatMediaAsync(PartitionEntry selected,MediaFormatPlan approved,bool disposableTest=false)
    {
        if(disposableTest&&(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"))throw new InvalidOperationException("Virtual format tests require hosted CI.");
        if(!IsAdmin()||!approved.Allowed)throw new InvalidOperationException("Admin and explicit approved format required.");
        var block=PowerBlock()??PendingBlock();if(block!=null)throw new InvalidOperationException(block);
        var all=await ScanAsync();var p=all.Single(x=>x.DiskNumber==selected.DiskNumber&&x.PartitionNumber==selected.PartitionNumber);
        if(!MediaFormatPlanner.SameIdentity(p,selected)||MediaFormatPlanner.Build(p,all,approved.FileSystem,approved.Label,disposableTest)!=approved)throw new InvalidOperationException("Volume changed; rescan and approve again.");
        var encoded=Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{Expected=p,approved.FileSystem,approved.Label,Test=disposableTest})));
        await RunAsync(Common+"\n$job=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+encoded+"'))|ConvertFrom-Json\n"+"""
        $e=$job.Expected
        $folder=Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'RED RAM\PartitionSafety'
        [IO.Directory]::CreateDirectory($folder)|Out-Null
        $lock=[IO.File]::Open((Join-Path $folder 'write.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        $marker=Join-Path $folder 'pending.json'
        try{
          if(Test-Path -LiteralPath $marker){throw 'Unresolved prior write.'}
          if((Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')){throw 'Windows restart required.'}
          $ds=@(Get-Disk|Where-Object{[string]$_.UniqueId -ceq $e.DiskId})
          if($ds.Count -ne 1 -or $ds[0].Number -ne $e.DiskNumber){throw 'Disk identity changed.'}
          $d=$ds[0]
          $test=$job.Test -and $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and [string]$d.BusType -in @('Virtual','File Backed Virtual')
          if((!$test -and ([string]$d.BusType -ne 'USB' -or ![string]$d.SerialNumber)) -or $d.IsBoot -or $d.IsSystem -or $d.IsReadOnly -or $d.IsOffline -or $d.IsClustered -or $d.HealthStatus -ne 'Healthy' -or ($d.OperationalStatus -join ',') -ne 'Online' -or $d.Size -ne $e.DiskSize -or [string]$d.SerialNumber -cne $e.DiskSerial -or [string]$d.PartitionStyle -cne $e.Style){throw 'Disk protection/identity check failed.'}
          $parts=@(Get-Partition -DiskNumber $d.Number)
          if($parts.Count -ne 1 -or $d.NumberOfPartitions -ne 1){throw 'Disk layout changed.'}
          $p=$parts[0];$c=Describe $d $p
          foreach($name in @('PartitionNumber','PartitionId','MbrType','GptType','Offset','Size','VolumeId','Letter','FileSystem','VolumeLabel','IsActive')){if($c.$name -cne $e.$name){throw "Volume identity changed: $name"}}
          if($c.Protected -or $p.IsBoot -or $p.IsSystem -or $c.Letter -notmatch '^[D-Z]$' -or ($c.Letter+':') -eq $env:SystemDrive -or $c.Encryption -ne 'Decrypted' -or $c.Health -ne 'Healthy' -or $c.VolumeOperational -ne 'OK' -or $c.FileSystem -notin @('NTFS','FAT','FAT32','exFAT') -or ($c.FileSystem -eq 'NTFS' -and $c.DirtyState -ne 'Clean')){throw 'Protected or unhealthy volume.'}
          if(($c.Style -eq 'GPT' -and ($c.GptType.Trim([char[]]'{}') -ne 'ebd0a0a2-b9e5-4433-87c0-68b6b72699c7' -or !$c.PartitionId)) -or ($c.Style -eq 'MBR' -and $c.MbrType -notin @(6,7,11,12,14)) -or $c.Style -notin @('GPT','MBR')){throw 'Not a data partition.'}
          if(@(Get-CimInstance Win32_PageFileUsage|Where-Object{$_.Name -like ($c.Letter+':\*')}).Count -gt 0){throw 'Pagefile uses this volume.'}
          if($job.FileSystem -notin @('NTFS','exFAT','FAT32') -or $job.Label -cnotmatch '^[A-Z0-9 _-]{1,11}$' -or ($job.FileSystem -eq 'FAT32' -and $c.Size -gt 32GB)){throw 'Format parameters invalid.'}
          $v=@(Get-Volume -Partition $p)
          if($v.Count -ne 1 -or [string]$v[0].UniqueId -cne $e.VolumeId){throw 'Volume mapping changed.'}
          $bytes=[Text.Encoding]::UTF8.GetBytes(($job|ConvertTo-Json -Depth 6 -Compress))
          $stream=[IO.File]::Open($marker,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read);try{$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
          Format-Volume -InputObject $v[0] -FileSystem $job.FileSystem -NewFileSystemLabel $job.Label -Confirm:$false -ErrorAction Stop|Out-Null
          $after=@(Get-Partition -DiskNumber $d.Number)
          if($after.Count -ne 1 -or $after[0].Offset -ne $e.Offset -or $after[0].Size -ne $e.Size -or [string]$after[0].Guid -cne $e.PartitionId -or [string]$after[0].DriveLetter -cne $e.Letter){throw 'Unexpected geometry after format.'}
          $result=@(Get-Volume -Partition $after[0])
          if($result.Count -ne 1 -or $result[0].FileSystem -ne $job.FileSystem -or $result[0].FileSystemLabel -ne $job.Label -or $result[0].HealthStatus -ne 'Healthy' -or ($result[0].OperationalStatus -join ',') -ne 'OK'){throw 'Format verification failed.'}
          [IO.File]::Move($marker,(Join-Path $folder ('completed-format-'+[guid]::NewGuid().ToString('N')+'.json')))
          'Format verified.'
        }finally{$lock.Dispose()}
        """);
    }
    internal static async Task<string> DiskHealthAsync()=>await RunAsync("""
        $ErrorActionPreference='Stop'
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        foreach($d in Get-Disk){
          "Disk $($d.Number) · $($d.FriendlyName) · $($d.BusType) · $([math]::Round($d.Size/1GB,2)) GiB"
          "Status: $($d.HealthStatus) / $($d.OperationalStatus -join ','); partition style: $($d.PartitionStyle); read-only: $($d.IsReadOnly)"
          try{
            $c=@(Get-StorageReliabilityCounter -Disk $d -ErrorAction Stop)
            if($c.Count -ne 1){throw 'Counters unavailable'}
            foreach($name in @('Temperature','Wear','PowerOnHours','ReadErrorsUncorrected','WriteErrorsUncorrected')){
              $val=$c[0].$name
              if($null -eq $val){"${name}: unavailable"}else{"${name}: $val"}
            }
          }catch{'Reliability counters unavailable (controller/provider may not expose them).'}
          ''
        }
        'Read-only report. Missing counters do not establish health; no write, repair, surface scan or performance benchmark performed.'
        """,readOnly:true);
}
