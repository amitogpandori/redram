$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This harness is restricted to disposable GitHub-hosted Windows runners.'
}
$root = Join-Path $env:RUNNER_TEMP ("redram-vhd-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$image = Join-Path $root 'test.vhdx'
$commands = Join-Path $root 'create.txt'
try {
    # This creates a NEW disposable virtual file only. Never select any physical disk in DiskPart.
    Set-Content -LiteralPath $commands -Encoding ASCII -Value ('create vdisk file="' + $image + '" maximum=4096 type=expandable')
    & diskpart.exe /s $commands
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $image)) { throw 'Test VHD creation failed.' }
    Mount-DiskImage -ImagePath $image -Access ReadWrite -NoDriveLetter | Out-Null
    $mounted = Get-DiskImage -ImagePath $image
    $disks = @($mounted | Get-Disk)
    if ($disks.Count -ne 1) { throw 'Virtual disk identity ambiguous.' }
    $disk = $disks[0]
    if ($disk.Number -le 0 -or $disk.IsBoot -or $disk.IsSystem -or $disk.PartitionStyle -ne 'RAW' -or [string]$disk.BusType -notin @('Virtual','File Backed Virtual') -or $disk.Size -ne 4GB) { throw 'Not the newly mounted blank virtual disk.' }
    # Initialize/format ONLY the new synthetic test image, never an existing source.
    Initialize-Disk -InputObject $disk -PartitionStyle MBR | Out-Null
    $disk = (Get-DiskImage -ImagePath $image | Get-Disk)
    if ($disk.Number -le 0 -or $disk.IsBoot -or $disk.IsSystem -or [string]$disk.BusType -notin @('Virtual','File Backed Virtual') -or $disk.PartitionStyle -ne 'MBR') { throw 'Test disk recheck failed.' }
    $p = New-Partition -DiskNumber $disk.Number -Size 3GB -AssignDriveLetter
    if (!$p.DriveLetter -or $p.DriveLetter -eq 'C' -or $p.DiskNumber -ne $disk.Number) { throw 'Unexpected test partition.' }
    Format-Volume -Partition $p -FileSystem NTFS -NewFileSystemLabel 'REDRAM_TEST' -Confirm:$false | Out-Null
    dotnet run --project tests/PartitionIntegration/PartitionIntegration.csproj -c Release -- $disk.Number $p.PartitionNumber $disk.UniqueId --format
    if ($LASTEXITCODE -ne 0) { throw 'Disposable media formatting integration test failed.' }
} finally {
    if (Test-Path -LiteralPath $image) {
        $mounted = Get-DiskImage -ImagePath $image -ErrorAction SilentlyContinue
        if ($mounted -and $mounted.Attached) { Dismount-DiskImage -ImagePath $image -ErrorAction Stop | Out-Null }
    }
    Remove-Item -LiteralPath $root -Recurse -Force
}
