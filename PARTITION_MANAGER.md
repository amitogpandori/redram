# RED RAM Partition Manager: development preview

## Implemented
- Inventory of Windows disks/partitions, persistent identities, offsets, sizes, free space, health, encryption status and native resize bounds.
- Preview and apply native NTFS shrink/extension via Windows Storage cmdlets. Requires elevation, backup acknowledgment, explicit confirmation, current identity/geometry and health recheck, supported sizes and post-check. No resize of EFI, recovery, or encrypted/unknown partitions.
- Offline C: transfer planner for a basic GPT internal disk, with zero or one intervening Windows recovery partition. For the motivating 182 GiB C:, 1.04 GiB recovery and 293 GiB D: layout, a 100 GiB request produces a 102400 MiB offline plan and later native C: extension.
- Copy the offline plan, open the official free GParted Live page and check Windows recovery status. No automated offline execution.
- Native operations append a journal in LocalAppData; a journal is NOT a rollback or backup.

## Safety and limitations
This is a development preview, **not a released or validated disk surgery engine**. Do not run writes on a personal/system disk before the independent VM gate passes and a verified disk image, boot recovery media and recovery keys are available. Full disk images need separate storage. A partition move can fail or break boot/WinRE. Keep AC connected; never interrupt operations. The planner deliberately blocks unsupported/dynamic/unknown layouts, unconfirmed encryption, non-NTFS volumes, unconfirmed health, and protected partitions. It does not format, delete, merge, initialize, or automatically move partitions. The Windows native shrink route frees space on the right only; it cannot solve the example layout by itself. Offline instructions require user review in GParted, not a hidden automatic write. Recheck WinRE and files afterwards; stop if any problem occurs.

## Validation
- Run dotnet run --project tests/PartitionPlanning/PartitionPlanning.csproj -c Release (pure planning tests).
- Windows build workflow compiles app, publishes a preview artifact.
- Before production release, exercise native shrink and extension on a disposable Windows VM GPT NTFS test disk with known files and hashes, verify exact sizes and file hashes, then test blocked encrypted/protected/read-only layouts, stale geometry, recovery partition move using GParted Live on a bootable VM clone, WinRE and boot verification, failure/recovery procedure, and repeat operations. Do not count simulated tests as these integration tests.

## References
- https://learn.microsoft.com/en-us/powershell/module/storage/resize-partition
- https://learn.microsoft.com/en-us/powershell/module/storage/get-partitionsupportedsize
- https://gparted.org/display-doc.php?name=help-manual

## Blocker audit / safety hardening
The **Check blockers** screen reports administrator access, AC/battery, previous unresolved write, Windows servicing restart, storage services, Fast Startup setting, selected volume health, filesystem dirty status, encryption and supported size ranges. It is read-only and cannot repair or bypass protections.

| Blocker | Handling |
|---|---|
| UAC/admin missing, Storage or WMI service query failure, policy/PowerShell restrictions | Native write unavailable; show query failure or privilege warning. Never bypass policy. |
| Dirty/unknown NTFS, unhealthy/degraded disk or volume, readonly/offline/clustered | Block write. Inspect health and backup first. No automatic CHKDSK repair. |
| BitLocker encryption/status unavailable | Block; require explicitly confirmed fully decrypted state. |
| Insufficient space, Windows immovable files, nonadjacent space, inconsistent/overlapping geometry | Block invalid native request; offline planner only if supported layout. |
| Unsupported MBR, dynamic, Storage Spaces, RAID, removable/USB, protected EFI/recovery partitions | Do not write. Do not force an unsupported disk or change controller mode. |
| AC disconnected/unknown, battery <25% or unknown | Block before launching write. Keep AC attached; no guarantee against sudden power loss. |
| Windows servicing pending restart | Block in write preflight; reboot normally and rescan. |
| Multiple RED RAM writers or stale snapshot | Machine-wide exclusive write lock, identity, geometry and bounds recheck. Other software is not controlled by the RED RAM lock. |
| Crash, power outage or incomplete verification | Flush pending.json **before** write; retain it on failure. Later writes are blocked. Specialist must inspect the partition/filesystem, logs, backup and recovery state before resolving it. No automatic reset or rollback. |
| Read-only scan hangs | 120-second query timeout; terminate only read-only process. Never terminate an in-flight resize. |
| GParted USB cannot boot, Secure Boot compatibility, Intel VMD/RST/RAID/unsupported disk not visible, hibernation | Stop and obtain compatible media/configuration guidance, no security/controller bypass. |
| WinRE missing or disabled after move | Stop; do not extend until Windows recovery configuration and backup are reviewed. |

Real resize verification checks both new partition size and the underlying volume size change (64 MiB tolerance for filesystem overhead), clean state, partition identity and basic health. The lock is for RED RAM only; close unrelated partition tools. This is not proof against physical failures or power loss. The offline boot and recovery movement workflow still needs a true bootable VM-clone test before production release.
