$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Disposable runner only.'}
$root=Join-Path $env:RUNNER_TEMP ('redram-vhd-restore-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root|Out-Null
$seed=Join-Path $root 'seed.vhd';$raw=Join-Path $root 'raw.img';$restored=Join-Path $root 'restored.vhd';$cmd=Join-Path $root 'diskpart.txt'
try{
    Set-Content -LiteralPath $cmd -Encoding ASCII -Value ('create vdisk file="'+$seed+'" maximum=128 type=fixed')
    & diskpart.exe /s $cmd
    if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $seed)){throw 'New VHD creation failed.'}
    Mount-DiskImage -ImagePath $seed -Access ReadWrite -NoDriveLetter|Out-Null
    $d=@(Get-DiskImage -ImagePath $seed|Get-Disk)
    if($d.Count -ne 1 -or $d[0].Number -le 0 -or $d[0].Size -ne 128MB -or $d[0].IsBoot -or $d[0].IsSystem -or $d[0].PartitionStyle -ne 'RAW' -or [string]$d[0].BusType -notin @('Virtual','File Backed Virtual')){throw 'Not new disposable disk.'}
    Initialize-Disk -InputObject $d[0] -PartitionStyle MBR|Out-Null
    $d=@(Get-DiskImage -ImagePath $seed|Get-Disk)
    $p=New-Partition -DiskNumber $d[0].Number -UseMaximumSize -AssignDriveLetter
    if(!$p.DriveLetter -or $p.DriveLetter -eq 'C' -or $p.DiskNumber -ne $d[0].Number){throw 'Invalid synthetic partition.'}
    Format-Volume -Partition $p -FileSystem NTFS -NewFileSystemLabel 'VHD_TEST' -Confirm:$false|Out-Null
    $test=($p.DriveLetter+':\sentinel.txt')
    Set-Content -LiteralPath $test -Encoding ASCII -Value 'RED RAM verified test file.'
    $hash=(Get-FileHash -LiteralPath $test -Algorithm SHA256).Hash
    Dismount-DiskImage -ImagePath $seed
    if((Get-Item -LiteralPath $seed).Length -ne (128MB+512)){throw 'Unexpected fixed VHD size.'}
    $src=[IO.File]::OpenRead($seed);$out=[IO.File]::Open($raw,[IO.FileMode]::CreateNew)
    try{$remaining=128MB;$buffer=New-Object byte[] (1MB);while($remaining -gt 0){$n=$src.Read($buffer,0,[Math]::Min($buffer.Length,$remaining));if($n -le 0){throw 'Short read.'};$out.Write($buffer,0,$n);$remaining-=$n};$out.Flush($true)}finally{$src.Dispose();$out.Dispose()}
    $digest=(Get-FileHash -LiteralPath $raw -Algorithm SHA256).Hash
    [IO.File]::WriteAllText(($raw+'.manifest.json'),(@{Version=2;Kind='PhysicalDisk';LogicalSectorSize=512;SourceLength=128MB;BytesCopied=128MB;ReadErrors=0;StreamSha256=$digest;FileSha256=$digest;VerifiedStreamCopy=$true;LiveDisk=$false;RestoreVerified=$false}|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    dotnet run --project tests/VhdRestore/VhdRestore.csproj -c Release -- $raw $restored
    if($LASTEXITCODE -ne 0){throw 'New VHD restoration failed.'}
    Mount-DiskImage -ImagePath $restored -Access ReadOnly|Out-Null
    $copy=@(Get-DiskImage -ImagePath $restored|Get-Disk)
    if($copy.Count -ne 1 -or $copy[0].Number -le 0 -or $copy[0].IsBoot -or $copy[0].IsSystem -or $copy[0].Size -ne 128MB -or [string]$copy[0].BusType -notin @('Virtual','File Backed Virtual')){throw 'Restored VHD identity invalid.'}
    $part=@(Get-Partition -DiskNumber $copy[0].Number|Where-Object{$_.DriveLetter -match '^[D-Z]$'})
    if($part.Count -ne 1 -or (Get-FileHash -LiteralPath ($part[0].DriveLetter+':\sentinel.txt') -Algorithm SHA256).Hash -ne $hash){throw 'Restored sentinel missing or hash changed.'}
    Write-Output 'PASS Windows mounted restored fixed VHD read-only and sentinel SHA256 matched.'
}finally{
    foreach($image in @($restored,$seed)){
        if(Test-Path -LiteralPath $image){$mounted=Get-DiskImage -ImagePath $image -ErrorAction SilentlyContinue;if($mounted -and $mounted.Attached){Dismount-DiskImage -ImagePath $image}}
    }
    Remove-Item -LiteralPath $root -Recurse -Force
}
