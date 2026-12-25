#!/usr/bin/env bash
# LAB ONLY. Creates its own image; accepts no input device, no arguments.
set -euo pipefail
[[ $# -eq 0 && ${GITHUB_ACTIONS:-} == true && ${RUNNER_ENVIRONMENT:-} == github-hosted ]] || { echo "Only a disposable hosted CI environment is allowed"; exit 2; }
[[ $EUID -eq 0 ]] || { echo "Requires root on hosted test runner"; exit 2; }
root="$(mktemp -d)"
image="$root/redram-synthetic.img"
loop=""
cleanup() {
  if [[ -n "$loop" ]] && losetup -j "$image" | grep -qF "$loop:"; then losetup -d "$loop" || true; fi
  rm -rf -- "$root"
}
trap cleanup EXIT
truncate -s 1536M "$image"
loop="$(losetup --find --show --partscan "$image")"
[[ "$loop" =~ ^/dev/loop[0-9]+$ ]]
assert_image() {
  [[ -b "$loop" && -f "$image" ]]
  losetup -j "$image" | grep -qF "$loop:"
  [[ "$(lsblk -dn -o TYPE "$loop")" == loop ]]
  [[ "$(blockdev --getss "$loop")" -eq 512 ]]
  [[ -z "$(lsblk -nr -o MOUNTPOINTS "$loop" | sed '/^[[:space:]]*$/d')" ]]
}
assert_image
# Layout in 512-byte sectors; only the newly created disposable loop is initialized.
sfdisk "$loop" <<PARTITIONS
label: gpt
unit: sectors
start=2048, size=524288, type=EBD0A0A2-B9E5-4433-87C0-68B6B72699C7
start=526336, size=65536, type=DE94BBA4-06D1-4D40-A16A-BFD50179D6AC
start=591872, size=1572864, type=EBD0A0A2-B9E5-4433-87C0-68B6B72699C7
PARTITIONS
udevadm settle
for i in 1 2 3; do
  for wait in {1..30}; do [[ -b "${loop}p$i" ]] && break; sleep 1; done
  [[ -b "${loop}p$i" ]]
done
assert_part() {
  assert_image
  [[ "$(lsblk -dn -o PKNAME "${loop}p$1")" == "${loop##*/}" ]]
}
for i in 1 2 3; do
  assert_part "$i"
  mkntfs -F -Q -L "REDRAM_TEST_$i" "${loop}p$i"
  printf 'REDRAM synthetic file %s\n' "$i" > "$root/file$i"
  ntfscp "${loop}p$i" "$root/file$i" /probe.txt
done
sfdisk --json "$loop" > "$root/before.json"
assert_part 3
# Shrink filesystem first, without force or bad-sector bypass.
ntfsresize --no-action --size 671088640 "${loop}p3"
ntfsresize --size 671088640 "${loop}p3" <<< y
# Shrink partition at existing start, then move same-sized partition right.
assert_part 3
printf 'start=591872, size=1310720\n' | sfdisk -N 3 "$loop"
udevadm settle
assert_part 3
printf 'start=854016, size=1310720\n' | sfdisk --move-data -N 3 "$loop"
udevadm settle
# Move recovery partition right into newly freed space, preserving its size.
assert_part 2
printf 'start=788480, size=65536\n' | sfdisk --move-data -N 2 "$loop"
udevadm settle
assert_image
sfdisk --verify "$loop"
sfdisk --json "$loop" > "$root/after.json"
python3 - "$root/before.json" "$root/after.json" <<'PY'
import json,sys
before=json.load(open(sys.argv[1]))['partitiontable']
after=json.load(open(sys.argv[2]))['partitiontable']
assert before['id']==after['id'] and before['label']==after['label']=='gpt'
assert len(before['partitions'])==len(after['partitions'])==3
expected=[(2048,524288),(788480,65536),(854016,1310720)]
for old,new,(start,size) in zip(before['partitions'],after['partitions'],expected):
    assert old['uuid']==new['uuid'] and old['type']==new['type']
    assert (new['start'],new['size'])==(start,size)
print("PASS automated synthetic GPT donor shrink, donor move and recovery move: exact geometry and identities")
PY
# Freeze this synthetic block image read-only before content inspection.
blockdev --setro "$loop"
for i in 1 2 3; do
  assert_part "$i"
  blockdev --setro "${loop}p$i"
  [[ "$(blockdev --getro "${loop}p$i")" -eq 1 ]]
  if ! ntfscat "${loop}p$i" /probe.txt > "$root/result$i" 2>"$root/read$i.err"; then
    # ntfsresize intentionally schedules a Windows check. Only inspect the disposable,
    # OS-enforced read-only image; never clear the dirty bit or force a resize.
    [[ "$i" -eq 3 ]]
    grep -q 'Volume is scheduled for check' "$root/read$i.err"
    echo "EXPECTED: donor requires Windows filesystem check after offline resize"
    ntfscat --force "${loop}p$i" /probe.txt > "$root/result$i"
  fi
  cmp "$root/file$i" "$root/result$i"
  sha256sum "$root/result$i"
done
echo "PASS synthetic NTFS file contents after offline movement (read-only inspection)"
echo "NOT VERIFIED: Windows boot, scheduled filesystem check, and WinRE boot"
