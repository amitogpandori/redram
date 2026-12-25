using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace SmartRAM;

internal static class PartitionWindowsService
{
    internal static bool IsAdmin() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    const string Common = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        function Encryption($letter) {
          try {
            $b = Get-BitLockerVolume -MountPoint ($letter + ':') -ErrorAction Stop
            if ($b.VolumeStatus -eq 'FullyDecrypted' -and $b.EncryptionPercentage -eq 0) { return 'Decrypted' }
            return 'Encrypted or transitioning'
          } catch { return 'Unknown' }
        }
        function Describe($d,$p) {
          $letter = [string]$p.DriveLetter
          if ($letter -notmatch '^[A-Z]$') { $letter = '' }
          $v = $null; $limits = $null; $enc='Unknown'
          if ($letter) {
            try { $v = Get-Volume -DriveLetter $letter -ErrorAction Stop } catch {}
            $enc = Encryption $letter
            if ($v -and $v.FileSystem -eq 'NTFS') {
              try { $limits = Get-PartitionSupportedSize -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber -ErrorAction Stop } catch {}
            }
          }
          [pscustomobject]@{
            DiskNumber=[int]$d.Number; PartitionNumber=[int]$p.PartitionNumber
            DiskId=[string]$d.UniqueId; DiskModel=[string]$d.FriendlyName; DiskSize=[long]$d.Size; PartitionId=[string]$p.Guid; DiskHealth=[string]$d.HealthStatus; Style=[string]$d.PartitionStyle; Bus=[string]$d.BusType
            DiskReadOnly=[bool]$d.IsReadOnly; DiskOffline=[bool]$d.IsOffline
            Letter=$letter; Type=[string]$p.Type; GptType=[string]$p.GptType
            FileSystem=[string]$v.FileSystem; Health=[string]$v.HealthStatus; Encryption=$enc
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
              foreach ($p in (Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue)) { Describe $d $p }
            })
            ConvertTo-Json -InputObject $result -Compress -Depth 4
            """);
        return JsonSerializer.Deserialize<List<PartitionEntry>>(output) ?? throw new InvalidOperationException("No disk snapshot returned.");
    }

    internal static async Task ResizeAsync(PartitionEntry p, long newSize)
    {
        var plan = PartitionPlanner.Resize(p, checked(newSize-p.Size));
        if (!plan.Allowed || !IsAdmin()) throw new InvalidOperationException("Resize blocked; administrator and valid plan required.");
        // No user-provided executable text: serialize identity as encoded data and use only validated numeric fields.
        string identity = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(p)));
        string target = newSize.ToString(CultureInfo.InvariantCulture);
        var script = Common + "\n$expected = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + identity + "')) | ConvertFrom-Json\n$target = [long]" + target + "\n" + """
            $d = Get-Disk -Number $expected.DiskNumber
            $p = Get-Partition -DiskNumber $expected.DiskNumber -PartitionNumber $expected.PartitionNumber
            $c = Describe $d $p
            if ($c.DiskId -cne $expected.DiskId -or $c.PartitionId -cne $expected.PartitionId -or $c.Size -ne $expected.Size -or $c.Offset -ne $expected.Offset -or $c.Letter -cne $expected.Letter) { throw 'Disk layout changed; rescan.' }
            if (!$c.DiskId -or !$c.PartitionId -or $c.DiskReadOnly -or $c.DiskOffline -or $c.DiskHealth -ne 'Healthy' -or $c.Health -ne 'Healthy' -or $c.Style -ne 'GPT' -or $c.Bus -notin @('NVMe','SATA','ATA','SAS','Virtual','File Backed Virtual') -or $c.Protected -or $c.GptType.Trim([char[]]'{}') -ne 'ebd0a0a2-b9e5-4433-87c0-68b6b72699c7' -or $c.Letter -notmatch '^[A-Z]$' -or $c.FileSystem -ne 'NTFS' -or $c.Encryption -ne 'Decrypted') { throw 'Current protection/health checks failed.' }
            if ($c.Min -le 0 -or $c.Max -lt $c.Size -or $target -lt $c.Min -or $target -gt $c.Max -or $target -eq $c.Size) { throw 'Unsupported current resize bounds.' }
            if ($target -lt $c.Size -and (($c.Free - ($c.Size-$target)) -lt 10GB -or ($c.Free - ($c.Size-$target)) -lt ($target/10))) { throw 'Insufficient remaining free space.' }
            Resize-Partition -InputObject $p -Size $target -Confirm:$false -ErrorAction Stop
            $after = Get-Partition -DiskNumber $d.Number -PartitionNumber $p.PartitionNumber
            $volume = Get-Volume -DriveLetter $c.Letter
            if ($after.Size -ne $target -or $after.Offset -ne $c.Offset -or [string]$after.Guid -cne $c.PartitionId -or $volume.HealthStatus -ne 'Healthy' -or $volume.FileSystem -ne 'NTFS') { throw 'Post-check failed; do not retry automatically.' }
            'Resize completed; partition size and basic volume health verified.'
            """;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RED RAM","PartitionHistory");
        Directory.CreateDirectory(folder);
        string log = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        await File.WriteAllTextAsync(log, $"START {DateTime.UtcNow:O}\n{p.Display}\nOld size: {p.Size}; target: {newSize}\n");
        try { var result = await RunAsync(script); await File.AppendAllTextAsync(log, result + "\n"); }
        catch (Exception e) { await File.AppendAllTextAsync(log, "STOP: " + e.Message + "\n"); throw; }
    }

    internal static async Task<string> RecoveryStatusAsync() => await RunAsync("""
        $ErrorActionPreference = 'Stop'
        & "$env:SystemRoot\System32\reagentc.exe" /info
        if ($LASTEXITCODE -ne 0) { throw 'Windows Recovery Environment query failed.' }
        """);

    static async Task<string> RunAsync(string script)
    {
        string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe");
        var info = new ProcessStartInfo(executable) { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8 };
        foreach (var arg in new[]{"-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(script))}) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Windows Storage service could not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        // Never kill an in-progress resize on a timeout. Wait for Windows to report the result.
        await process.WaitForExitAsync();
        var output = await stdout; var error = await stderr;
        if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(error)) throw new InvalidOperationException($"Windows reported a problem: {error}\n{output}");
        return output.Trim();
    }
}
