using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SmartRAM;

internal static partial class PartitionWindowsService
{
    internal static bool IsAdmin() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus { public byte Ac, Flags, Percent, Saver; public uint Life, FullLife; }
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetSystemPowerStatus(out PowerStatus status);
    internal static string? PowerBlock()
    {
        if (!GetSystemPowerStatus(out var status) || status.Ac != 1) return "Connect AC power; battery-only or unknown power is blocked.";
        if (status.Flags == 255 || (status.Flags & 128)==0 && (status.Percent==255 || status.Percent<25)) return "Battery health/charge is unknown or below 25%; charge before resizing.";
        return null;
    }
    internal static string? PendingBlock()
    {
        try {
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"RED RAM","PartitionSafety");
            return File.Exists(Path.Combine(folder,"pending.json")) ? "An earlier write has no verified completion. Do not retry: inspect the disk and journal with recovery support." : null;
        } catch { return "Unable to inspect the machine-wide operation journal."; }
    }
    const string Common = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        function Encryption($letter) {
          try {
            $b = Get-BitLockerVolume -MountPoint ($letter + ':') -ErrorAction Stop
            if ($b.VolumeStatus -eq 'FullyDecrypted' -and $b.EncryptionPercentage -eq 0) { return 'Decrypted' }
            return 'Encrypted or transitioning'
          } catch {
            try {
              $ev = @(Get-CimInstance -Namespace 'root/CIMV2/Security/MicrosoftVolumeEncryption' -ClassName Win32_EncryptableVolume -Filter ("DriveLetter = '{0}:'" -f $letter) -ErrorAction Stop)
              if ($ev.Count -ne 1) { return 'Unknown' }
              $state = Invoke-CimMethod -InputObject $ev[0] -MethodName GetConversionStatus -ErrorAction Stop
              if ($state.ReturnValue -ne 0) { return 'Unknown' }
              if ($state.ConversionStatus -eq 0 -and $state.EncryptionPercentage -eq 0) { return 'Decrypted' }
              return 'Encrypted or transitioning'
            } catch { return 'Unknown' }
          }
        }
        function Dirty($letter) {
          try {
            $w = @(Get-CimInstance -ClassName Win32_Volume -Filter ("DriveLetter = '{0}:'" -f $letter) -ErrorAction Stop)
            if ($w.Count -ne 1 -or $null -eq $w[0].DirtyBitSet) { return 'Unknown' }
            if ($w[0].DirtyBitSet) { return 'Dirty' }
            return 'Clean'
          } catch { return 'Unknown' }
        }
        function Describe($d,$p) {
          $letter = [string]$p.DriveLetter
          if ($letter -notmatch '^[A-Z]$') { $letter = '' }
          $v = $null; $limits = $null; $enc='Unknown'; $dirty='Unknown'
          if ($letter) {
            try { $v = Get-Volume -DriveLetter $letter -ErrorAction Stop } catch {}
            $enc = Encryption $letter
            if ($v -and $v.FileSystem -eq 'NTFS') {
              $dirty = Dirty $letter
              try { $limits = Get-PartitionSupportedSize -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber -ErrorAction Stop } catch {}
            }
          }
          [pscustomobject]@{
            DiskNumber=[int]$d.Number; PartitionNumber=[int]$p.PartitionNumber
            DiskId=[string]$d.UniqueId; DiskSerial=[string]$d.SerialNumber; MbrType=[int]$p.MbrType; VolumeId=[string]$v.UniqueId; IsActive=[bool]$p.IsActive; DiskModel=[string]$d.FriendlyName; LogicalSectorSize=[int]$d.LogicalSectorSize; DiskSize=[long]$d.Size; PartitionId=[string]$p.Guid; DiskHealth=[string]$d.HealthStatus; Style=[string]$d.PartitionStyle; Bus=[string]$d.BusType
            DiskReadOnly=[bool]$d.IsReadOnly; DiskOffline=[bool]$d.IsOffline; DiskClustered=[bool]$d.IsClustered
            DiskOperational=($d.OperationalStatus -join ','); VolumeOperational=($v.OperationalStatus -join ','); DirtyState=$dirty
            Letter=$letter; Type=[string]$p.Type; GptType=[string]$p.GptType
            FileSystem=[string]$v.FileSystem; VolumeLabel=[string]$v.FileSystemLabel; IsBoot=[bool]$p.IsBoot; IsSystem=[bool]$p.IsSystem; Health=[string]$v.HealthStatus; Encryption=$enc
            Protected=[bool]($p.IsSystem -or $p.IsHidden -or $p.IsReadOnly -or $p.IsOffline)
            Offset=[long]$p.Offset; Size=[long]$p.Size; Free=[long]$v.SizeRemaining
            Min=[long]$limits.SizeMin; Max=[long]$limits.SizeMax
          }
        }
        """;

    internal static async Task<List<PartitionEntry>> ScanAsync()
    {
        var output = await RunAsync(Common + """
            
            $result = @(foreach ($d in (Get-Disk)) {
              $parts = @(Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue)
              if ($parts.Count -ne $d.NumberOfPartitions) { throw "Incomplete partition inventory for disk $($d.Number)." }
              foreach ($p in $parts) { Describe $d $p }
            })
            ConvertTo-Json -InputObject $result -Compress -Depth 4
            """, readOnly:true);
        return JsonSerializer.Deserialize<List<PartitionEntry>>(output) ?? throw new InvalidOperationException("No disk snapshot returned.");
    }

    internal static async Task ResizeAsync(PartitionEntry p, long newSize)
    {
        var plan = PartitionPlanner.Resize(p, checked(newSize-p.Size));
        if (!plan.Allowed || !IsAdmin()) throw new InvalidOperationException("Resize blocked; administrator and valid plan required. " + plan.Message);
        var blocked=PowerBlock() ?? PendingBlock();
        if(blocked!=null) throw new InvalidOperationException(blocked);
        // No user-provided executable text: serialize identity as encoded data and use only validated numeric fields.
        string identity = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p)));
        string target = newSize.ToString(CultureInfo.InvariantCulture);
        var script = Common + "\n$expected = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + identity + "')) | ConvertFrom-Json\n$target = [long]" + target + "\n" + """
            $folder = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'RED RAM\PartitionSafety'
            [IO.Directory]::CreateDirectory($folder) | Out-Null
            $lock = [IO.File]::Open((Join-Path $folder 'write.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
            $marker = Join-Path $folder 'pending.json'
            try {
            if ([IO.File]::Exists($marker)) { throw 'Previous write is unresolved. Recovery review required.' }
            if ((Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')) { throw 'Windows update requires restart; reboot normally and rescan.' }
            $matchingDisks = @(Get-Disk | Where-Object { [string]$_.UniqueId -ceq [string]$expected.DiskId })
            if ($matchingDisks.Count -ne 1 -or $matchingDisks[0].Number -ne $expected.DiskNumber) { throw 'Disk identity is missing, duplicated, or reassigned; rescan.' }
            $d = Get-Disk -Number $expected.DiskNumber
            $p = Get-Partition -DiskNumber $expected.DiskNumber -PartitionNumber $expected.PartitionNumber
            $c = Describe $d $p
            if ($c.DiskId -cne $expected.DiskId -or $c.DiskSize -ne $expected.DiskSize -or $c.PartitionId -cne $expected.PartitionId -or $c.Size -ne $expected.Size -or $c.Offset -ne $expected.Offset -or $c.Letter -cne $expected.Letter) { throw 'Disk layout changed; rescan.' }
            if (!$c.DiskId -or !$c.PartitionId -or $c.DiskReadOnly -or $c.DiskOffline -or $c.DiskClustered -or $c.DiskOperational -ne 'Online' -or $c.VolumeOperational -ne 'OK' -or $c.DirtyState -ne 'Clean' -or $c.DiskHealth -ne 'Healthy' -or $c.Health -ne 'Healthy' -or $c.Style -ne 'GPT' -or $c.Bus -notin @('NVMe','SATA','ATA','SAS','Virtual','File Backed Virtual') -or $c.Protected -or $c.GptType.Trim([char[]]'{}') -ne 'ebd0a0a2-b9e5-4433-87c0-68b6b72699c7' -or $c.Letter -notmatch '^[A-Z]$' -or $c.FileSystem -ne 'NTFS' -or $c.Encryption -ne 'Decrypted') { throw ('Current protection/health checks failed; disk=' + $c.DiskHealth + '/' + $c.DiskOperational + '; volume=' + $c.Health + '/' + $c.VolumeOperational + '; dirty=' + $c.DirtyState + '; encryption=' + $c.Encryption) }
            if ($c.Min -le 0 -or $c.Max -lt $c.Size -or $target -lt $c.Min -or $target -gt $c.Max -or $target -eq $c.Size -or $target -le 0 -or $target -gt ($c.DiskSize-$c.Offset)) { throw 'Unsupported current resize bounds.' }
            if ($target -lt $c.Size -and (($c.Free - ($c.Size-$target)) -lt 10GB -or ($c.Free - ($c.Size-$target)) -lt ($target/10))) { throw 'Insufficient remaining free space.' }
            $parts = @(Get-Partition -DiskNumber $d.Number | Sort-Object Offset)
            if ($parts.Count -ne $d.NumberOfPartitions) { throw 'Incomplete disk geometry.' }
            if (@($parts | Where-Object { [string]$_.Guid -ceq $c.PartitionId }).Count -ne 1) { throw 'Partition identity is duplicated or unavailable.' }
            $previousEnd = 0L
            foreach ($entry in $parts) {
              if ($entry.Offset -lt $previousEnd -or $entry.Size -le 0 -or $entry.Offset -gt ($d.Size-$entry.Size)) { throw 'Invalid/overlapping partition geometry.' }
              $previousEnd = [long]$entry.Offset + [long]$entry.Size
            }
            $next = @($parts | Where-Object { $_.Offset -gt $c.Offset } | Select-Object -First 1)
            if ($next.Count -gt 0 -and $target -gt ($next[0].Offset-$c.Offset)) { throw 'Adjacent partition blocks extension.' }
            $beforeVolume = Get-Volume -DriveLetter $c.Letter
            # A persistent marker is flushed BEFORE the write. It remains after an interrupted or failed verification.
            $record = [Text.Encoding]::UTF8.GetBytes((@{Time=[DateTime]::UtcNow.ToString('O'); DiskId=$c.DiskId; PartitionId=$c.PartitionId; Letter=$c.Letter; OldSize=$c.Size; Target=$target; Offset=$c.Offset} | ConvertTo-Json -Compress))
            $stream = [IO.File]::Open($marker,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
            try { $stream.Write($record,0,$record.Length); $stream.Flush($true) } finally { $stream.Dispose() }
            Resize-Partition -InputObject $p -Size $target -Confirm:$false -ErrorAction Stop
            $after = Get-Partition -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber
            $volume = Get-Volume -DriveLetter $c.Letter
            if ($after.Size -ne $target -or $after.Offset -ne $c.Offset -or [string]$after.Guid -cne $c.PartitionId -or $volume.HealthStatus -ne 'Healthy' -or $volume.FileSystem -ne 'NTFS') { throw 'Post-check failed; do not retry automatically.' }
            if ((Dirty $c.Letter) -ne 'Clean' -or [Math]::Abs(([long]$volume.Size-[long]$beforeVolume.Size)-($target-$c.Size)) -gt 64MB) { throw 'Filesystem size or dirty-state verification failed; recovery review required.' }
            [IO.File]::Delete($marker)
            'Resize completed; partition and filesystem sizes, clean state and basic volume health verified.'
            } finally { $lock.Dispose() }
            """;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RED RAM","PartitionHistory");
        Directory.CreateDirectory(folder);
        string log = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        await File.WriteAllTextAsync(log, $"START {DateTime.UtcNow:O}\n{p.Display}\nOld size: {p.Size}; target: {newSize}\n");
        try { var result = await RunAsync(script); await File.AppendAllTextAsync(log, result + "\n"); }
        catch (Exception e) { await File.AppendAllTextAsync(log, "STOP: " + e.Message + "\n"); throw; }
    }

    internal static async Task<string> PreflightEnvironmentAsync() => await RunAsync("""
        $ErrorActionPreference = 'Stop'
        $restart = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')
        "Windows servicing restart pending: $restart"
        foreach ($name in @('StorSvc','Winmgmt')) {
          $svc=Get-Service -Name $name -ErrorAction SilentlyContinue
          if ($svc) { "$name service: $($svc.Status)" } else { "$name service: unavailable" }
        }
        try { "Fast Startup configured: " + (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -ErrorAction Stop).HiberbootEnabled } catch { 'Fast Startup setting: unknown' }
        """, readOnly:true);

    internal static async Task<string> RecoveryStatusAsync() => await RunAsync("""
        $ErrorActionPreference = 'Stop'
        & "$env:SystemRoot\System32\reagentc.exe" /info
        if ($LASTEXITCODE -ne 0) { throw 'Windows Recovery Environment query failed.' }
        """, readOnly:true);

    static async Task<string> RunAsync(string script, bool readOnly=false)
    {
        string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe");
        var info = new ProcessStartInfo(executable) { UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, StandardInputEncoding=new UTF8Encoding(false), RedirectStandardOutput=true, RedirectStandardError=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8 };
        // Windows CreateProcess has a command-line length limit. Send the generated script as UTF-8 stdin
        // to a constant bootstrap; never interpolate arbitrary user text into executable PowerShell.
        const string bootstrap="[Console]::InputEncoding=[Text.UTF8Encoding]::new($false); $ErrorActionPreference='Stop'; $global:ProgressPreference='SilentlyContinue'; try { & ([ScriptBlock]::Create([Console]::In.ReadToEnd())); exit 0 } catch { [Console]::Error.WriteLine($_.ToString()); exit 1 }";
        foreach (var arg in new[]{"-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap))}) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Windows Storage service could not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(script);process.StandardInput.Close();
        // Never kill an in-progress resize on a timeout. Wait for Windows to report the result.
        if (readOnly) {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch(OperationCanceledException) { try { process.Kill(entireProcessTree:true); } catch {} throw new TimeoutException("Read-only storage query timed out; check Storage/WMI service health and rescan."); }
        } else await process.WaitForExitAsync();
        var output = await stdout; var error = await stderr;
        if (process.ExitCode != 0 || !PowerShellOutput.IsProgressOnly(error)) throw new InvalidOperationException($"Windows reported a problem: {error}\n{output}");
        return output.Trim();
    }
}
