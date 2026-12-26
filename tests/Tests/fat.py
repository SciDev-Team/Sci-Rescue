"""Blank FAT volumes, plus the script that lets the Linux kernel fill them. Run make, then fat.sh as root in WSL."""
import os, struct, sys

out = sys.argv[1]


def blank(name, sectors, per_cluster, bits):
    reserved, fats, root = (32, 2, 0) if bits == 32 else (1, 2, 512)
    clusters = sectors // per_cluster
    fat = (clusters * bits // 8 + 511) // 512 + 1
    b = bytearray(512)
    b[0:11] = b"\xeb\x58\x90MSWIN4.1"
    struct.pack_into("<HBHBHHBHHHII", b, 11, 512, per_cluster, reserved, fats, root, 0, 0xF8, 0 if bits == 32 else fat, 63, 255, 0, sectors)
    if bits == 32:
        struct.pack_into("<IHHIHH", b, 36, fat, 0, 0, 2, 1, 6)
        b[64], b[66] = 0x80, 0x29
        b[67:90] = struct.pack("<I", 0x1234ABCD) + b"RESCUE     FAT32   "
    else:
        b[36], b[38] = 0x80, 0x29
        b[39:62] = struct.pack("<I", 0x1234ABCD) + b"RESCUE     FAT16   "
    b[510:512] = b"\x55\xaa"
    image = bytearray(sectors * 512)
    image[0:512] = b
    if bits == 32:
        image[512:1024] = b"RRaA" + bytes(480) + b"rrAa" + b"\xff" * 8 + bytes(14) + b"\x55\xaa"
        image[6 * 512:7 * 512] = b
    first = struct.pack("<III", 0x0FFFFFF8, 0x0FFFFFFF, 0x0FFFFFFF) if bits == 32 else struct.pack("<HH", 0xFFF8, 0xFFFF)
    for i in range(fats):
        at = (reserved + i * fat) * 512
        image[at:at + len(first)] = first
    open(os.path.join(out, name), "wb").write(image)


blank("fat32.img", 90000, 1, 32)
blank("fat16.img", 40000, 4, 16)
open(os.path.join(out, "fat.sh"), "w", newline="\n", encoding="utf-8").write(r"""set -e
cd "$(dirname "$0")"
for t in fat32 fat16; do
  m=$(mktemp -d); mount -o loop,iocharset=utf8,shortname=mixed $t.img $m
  mkdir -p "$m/DCIM/Camera" "$m/سفر شمال"
  if [ $t = fat32 ]; then head -c 34500000 /dev/urandom > "$m/filler.bin"; sync; fi
  cp corpus/photo0.jpg "$m/DCIM/Camera/IMG_20260101_kept.jpg"
  cp corpus/photo1.jpg "$m/DCIM/Camera/IMG_20260102_deleted.jpg"
  cp corpus/clip.mp4 "$m/سفر شمال/فیلم دریا.mp4"
  cp corpus/letter.docx "$m/LETTER.DOC"
  sync; rm "$m/DCIM/Camera/IMG_20260102_deleted.jpg" "$m/LETTER.DOC"; rm -r "$m/سفر شمال"; sync
  umount $m; rmdir $m
  printf 'DCIM\\Camera\\IMG_20260101_kept.jpg\tcorpus/photo0.jpg\tExisting\tGood\nDCIM\\Camera\\IMG_20260102_deleted.jpg\tcorpus/photo1.jpg\tDeleted\tGood\nسفر شمال\\فیلم دریا.mp4\tcorpus/clip.mp4\tDeleted\tGood\n_ETTER.DOC\tcorpus/letter.docx\tDeleted\tGood\n' > $t.tsv
done
ls -l fat*.img
""")
