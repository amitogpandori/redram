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

## Goal-driven automation wizard
The sidebar opens a wizard asking for task, target, donor, amount and preferred execution method (recommended, native Windows only, or attended offline). It shows an ordered plan with effect and method, scans again before executing, and requests explicit approval. Native shrink/extend and read-only diagnosis run automatically after approval. Native-only mode does not silently switch to an offline method. The advanced view is still available when no transfer is pending.

For a C:/D: offline transfer, approval saves a versioned ticket with original stable GPT partition identities, exact byte sizes/offsets and planned amount. The user performs the attended offline move using GParted, then chooses Resume. RED RAM automatically compares the entire original disk geometry with the precise expected result (including untouched EFI/MSR and other partitions), checks current Windows resize bounds, and displays WinRE status. An unexpected partition, recreated donor, incorrect shift, or stale geometry stops the workflow. After explicit final approval of the exact extension and confirmation of boot/files/recovery, Windows resize and final geometry verification run automatically. An already-completed exact result is recognized without another write. The ticket is archived only after completion; archiving an abandoned approval does not undo changes. Nothing writes to the disk at startup or automatically reboots the PC.

### Offline automation lab (not a production executor)
CI creates a brand-new GPT loop image, writes synthetic NTFS files, uses ntfsresize dry-run and resize followed by same-size sfdisk data moves, and checks exact geometry/GPT identity and file contents. The script rejects any device arguments, runs only on a disposable hosted runner and never opens the user's physical disk. A successful synthetic-image test is not proof of bootable Windows recovery or physical-device safety. A production offline backend still needs a signed boot environment, durable external journal, power-loss recovery, supported hardware tests, bootable VM-clone/WinRE verification, and explicit user approval. Until then attended GParted is the production-plan handoff; no raw physical disk movement is exposed.

The wizard also parses the English `reagentc /info` enabled status and resolves its registered location to the actual GPT recovery partition identity before approval, after offline movement, and after the final extension. Disabled, unrecognized/localized output, unresolved locations or a changed recovery identity block automation. This check does not prove the recovery environment can actually boot; that still needs a separate verification.

The first synthetic move run reached exact geometry and preserved the unchanged target and moved recovery files, but the donor NTFS was scheduled for Windows filesystem checking after resize. The lab now freezes the entire temporary image and its partitions read-only, and inspects donor file contents only if that specific check flag is reported. It never clears the dirty flag. The real wizard requires clean Windows filesystem state and will stop on a pending check; the lab does not validate the Windows check/reboot itself.

## Phase 1–2 development preview
- Recovery imaging requires distinct single-volume Windows disk extents with direct hardware bus types; ambiguous, virtual and complex backing is rejected. It creates a new file only; existing images are not resumed or overwritten. Stream/readback SHA-256 and a manifest report read errors and integrity, not a verified restore or snapshot consistency. Signature-carved files can be incomplete. Raw automatic boot-sector/MFT repairs and CHKDSK writes are quarantined.
- Partition maintenance includes a proportional disk map and explicit plan/typed approval for native GPT creation (unformatted), healthy NTFS data-volume split (unformatted new partition), rename, letter change and delete. Deletion requires the operator to confirm a verified external backup; the app does not verify that backup. Merge and hide/unhide are review-only; alignment inspection is read-only. No queued multi-write planner, filesystem formatter, restore or rollback is enabled. On failed writes a persistent marker blocks further writes; never assume rollback.
- Windows hosted CI exercises the maintenance operations on a new disposable VHDX and checks sentinel hashes, identity, extents and geometry. No physical user disk is involved. Recovery imaging itself still needs an external-disk readback/restore test.
- The optional dedicated Hyper-V lab at `tests/BootableWindowsLab/Run-BootableLab.ps1` requires a licensed read-only Windows VHDX fixture, local guest credentials and Hyper-V. Prepare a new differencing guest, Snapshot before the attended transfer, Verify after a normal reboot, then RequestWinRE and manually record console evidence. The helper is not a hosted CI job and has not been executed; its result intentionally never marks WinRE boot verified. Production release remains gated on actual Windows and WinRE boot, restoration, and interruption testing.

## Phase 3 — removable media and storage health
- USB media wizard: supports explicit quick format of a healthy, lettered, single-partition USB data disk with reliable disk/volume identity and fully decrypted status. Supports NTFS, exFAT and FAT32 (conservatively capped at 32 GiB). FAT32 files must be under 4 GiB. Default allocation size. GPT and ordinary MBR data partitions supported, no partition-table conversion, resize, initialization, force format, secure wiping or repair. Existing data is erased: independently verified external backup, exact typed confirmation and second approval required. A shared write lock, persistent journal, fresh disk/partition/volume identity checks and post-format verification protect the operation. USB devices without serial/identity, complex layouts, unhealthy volumes and unknown encryption are blocked. TV compatibility must be checked against the TV model.
- Read-only health report uses Windows disk status and available device reliability counters (wear, temperature, power-on hours, uncorrected errors). Unsupported counters display unavailable; not a surface scan, failure prediction or write benchmark.
- Fixed the oversized PowerShell command-line failure from Phase 2 CI: the shared runner passes generated scripts via redirected UTF-8 stdin to a constant bootstrap, with fixed code and serialized values, rather than a huge encoded command argument. No policy bypass. Test jobs exercise the same writer on disposable images, including a new MBR/exFAT lab.

## Phase 4 — file backup and restore
- Backup selected folders to a new archive on a separately identified direct physical disk, with read-only source access, SHA-256 source-stream/readback checks per file, manifest, empty directories and independent archive verification. Restore first verifies the entire archive, then copies to a new directory on a different physical disk, rechecking hashes. Never overwrites files, never deletes source, rejects same-disk backup, reparse paths, EFS/offline files and invalid or duplicate manifest paths. On failure or cancellation, partial output may remain; never treat a missing final manifest as a backup.
- Not a point-in-time snapshot or system-state backup; does not preserve ACLs, alternate streams, timestamps, hard links, application state or other filesystem metadata. No cryptographic manifest authentication, bare-metal/volume-image restore, automatic rollback, OS migration or disk clone. Corruption verification detects changes relative to the manifest, not a maliciously replaced manifest. Real external-hardware testing remains required.
- Tests: pure format plans and actual temporary-folder archive integrity, restore and corruption/no-overwrite checks; real disposable virtual NTFS-to-exFAT format in Windows CI. Real physical USB and bootable Windows/WinRE remain separate release gates.
