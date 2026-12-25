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
