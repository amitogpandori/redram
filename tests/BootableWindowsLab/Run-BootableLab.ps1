# Run on a dedicated Hyper-V test host only. Never attach or move a physical disk.
[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidateSet('Prepare','Snapshot','Verify','RequestWinRE')] [string]$Mode,
 [Parameter(Mandatory)][string]$LabDirectory,
 [string]$ParentVhdx,
 [long]$TransferGiB=100,
 [pscredential]$GuestCredential
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($LabDirectory)
$manifest=Join-Path $root 'lab.json'
if($Mode -eq 'Prepare'){
 if(Test-Path -LiteralPath $root){throw 'Use a new lab directory.'}
 if(!$ParentVhdx -or [IO.Path]::GetExtension($ParentVhdx) -ne '.vhdx'){throw 'Supply a licensed disposable Windows GPT VHDX fixture.'}
 $parent=(Get-Item -LiteralPath $ParentVhdx).FullName
 if(!(Get-Item -LiteralPath $parent).IsReadOnly){throw 'Set the dedicated parent fixture read-only first.'}
 $info=Get-VHD -Path $parent
 if($info.Attached -or $info.VhdType -eq 'Differencing'){throw 'Parent must be detached and standalone.'}
 New-Item -ItemType Directory -Path $root|Out-Null
 $name='REDRAM-LAB-'+[guid]::NewGuid().ToString('N')
 $child=Join-Path $root 'guest-difference.vhdx'
 New-VHD -Path $child -ParentPath $parent -Differencing|Out-Null
 $vm=New-VM -Name $name -Generation 2 -MemoryStartupBytes 4GB -VHDPath $child -Path $root
 Get-VMNetworkAdapter -VM $vm|Remove-VMNetworkAdapter
 @{Name=$name;Id=$vm.Id.ToString();Child=$child;Parent=$parent}|ConvertTo-Json|Set-Content -LiteralPath $manifest
 Write-Output "Created isolated lab VM $name. Start it and install the candidate build in the guest only."
 return
}
$m=Get-Content -LiteralPath $manifest -Raw|ConvertFrom-Json
$vm=Get-VM -Id ([guid]$m.Id)
$drives=@(Get-VMHardDiskDrive -VM $vm)
if($vm.Name -cne $m.Name -or $vm.Name -notlike 'REDRAM-LAB-*' -or $drives.Count -ne 1 -or $drives[0].Path -cne $m.Child -or (Get-VHD -Path $m.Child).ParentPath -cne $m.Parent -or !(Get-Item -LiteralPath $m.Parent).IsReadOnly -or @(Get-VMNetworkAdapter -VM $vm).Count -ne 0){throw 'VM isolation could not be verified.'}
if(!$GuestCredential){throw 'Supply local guest credentials (PowerShell Direct).'}
$snapshot=Join-Path $root 'before.json'
if($Mode -eq 'Snapshot'){
 if(Test-Path $snapshot){throw 'Baseline already exists.'}
 $before=Invoke-Command -VMId $vm.Id -Credential $GuestCredential -ScriptBlock {
   $c=Get-Partition -DriveLetter C;$d=Get-Partition -DriveLetter D
   if($c.DiskNumber -ne $d.DiskNumber){throw 'Fixture must have C and D on one disk.'}
   $parts=@(Get-Partition -DiskNumber $c.DiskNumber|Sort-Object Offset)
   $between=@($parts|Where-Object{$_.Offset -gt $c.Offset -and $_.Offset -lt $d.Offset})
   if($between.Count -ne 1 -or $between[0].GptType -ne '{de94bba4-06d1-4d40-a16a-bfd50179d6ac}'){throw 'Required interposed recovery partition missing.'}
   $files=@(foreach($letter in @('C','D')){
     $path=$letter+':\REDRAM-LAB-'+[guid]::NewGuid().ToString('N')+'.bin'
     $bytes=New-Object byte[] (1MB);$rng=[Security.Cryptography.RandomNumberGenerator]::Create();try{$rng.GetBytes($bytes)}finally{$rng.Dispose()}
     [IO.File]::WriteAllBytes($path,$bytes);@{Path=$path;Hash=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}
   })
   $re=@(reagentc /info);if($LASTEXITCODE -ne 0 -or ($re -join ' ') -notmatch 'Windows RE status:\s+Enabled'){throw 'English WinRE enabled fixture required.'}
   @{DiskId=[string](Get-Disk -Number $c.DiskNumber).UniqueId;C=[string]$c.Guid;D=[string]$d.Guid;Recovery=[string]$between[0].Guid;Parts=@($parts|Select-Object Guid,Offset,Size,GptType);Files=$files;WinRE=$re}
 }
 $before|ConvertTo-Json -Depth 8|Set-Content $snapshot
 Write-Output 'Baseline saved. Run the approved attended transfer inside the isolated guest, then shut down and boot normally.'
 return
}
if($Mode -eq 'Verify'){
 if($TransferGiB -lt 1 -or $TransferGiB -gt 1024){throw 'Invalid expected amount.'}
 $before=Get-Content $snapshot -Raw
 $result=Invoke-Command -VMId $vm.Id -Credential $GuestCredential -ArgumentList $before,($TransferGiB*1GB) -ScriptBlock {
   param($json,$amount)
   $b=$json|ConvertFrom-Json
   $c=Get-Partition -DriveLetter C;$d=Get-Partition -DriveLetter D
   $disk=Get-Disk -Number $c.DiskNumber
   if([string]$disk.UniqueId -cne $b.DiskId -or [string]$c.Guid -cne $b.C -or [string]$d.Guid -cne $b.D){throw 'Guest disk or partition identity changed.'}
   $parts=@(Get-Partition -DiskNumber $disk.Number)
   if($parts.Count -ne $b.Parts.Count){throw 'Partition count changed.'}
   foreach($old in $b.Parts){
     $p=@($parts|Where-Object{[string]$_.Guid -ceq [string]$old.Guid})
     $size=[long]$old.Size;$offset=[long]$old.Offset
     if([string]$old.Guid -ceq $b.C){$size+=$amount}
     if([string]$old.Guid -ceq $b.D){$size-=$amount;$offset+=$amount}
     if([string]$old.Guid -ceq $b.Recovery){$offset+=$amount}
     if($p.Count -ne 1 -or $p[0].Size -ne $size -or $p[0].Offset -ne $offset -or [string]$p[0].GptType -ne [string]$old.GptType){throw 'Post-boot geometry mismatch.'}
   }
   foreach($f in $b.Files){if((Get-FileHash -LiteralPath $f.Path -Algorithm SHA256).Hash -ne $f.Hash){throw 'Guest sentinel file changed.'}}
   $re=@(reagentc /info);if($LASTEXITCODE -ne 0 -or ($re -join ' ') -notmatch 'Windows RE status:\s+Enabled'){throw 'WinRE registration unavailable.'}
   @{NormalWindowsBoot=$true;ExactGeometry=$true;SentinelHashes=$true;WinRERegistered=$true;WinREBootVerified=$false;WinRE=$re;RecordedUtc=[DateTime]::UtcNow.ToString('O')}
 }
 $result|ConvertTo-Json -Depth 8|Set-Content (Join-Path $root 'verification.json')
 Write-Output 'Windows guest reachable, geometry and files verified. WinRE boot remains unverified.'
 return
}
if(!(Test-Path (Join-Path $root 'verification.json'))){throw 'Complete post-boot verification first.'}
if((Read-Host 'Type BOOT LAB WINRE to restart ONLY the isolated guest') -cne 'BOOT LAB WINRE'){throw 'Approval not granted.'}
Invoke-Command -VMId $vm.Id -Credential $GuestCredential -ScriptBlock {reagentc /boottore;if($LASTEXITCODE -ne 0){throw 'WinRE boot request failed.'};shutdown.exe /r /t 5}
Write-Output 'Observe the VM console in WinRE, record evidence, then return to Windows. A boot request alone is NOT a passed WinRE test.'
