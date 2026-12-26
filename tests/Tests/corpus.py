import io, os, random, sqlite3, struct, subprocess, sys, zipfile
from PIL import Image, ImageDraw, ImageFilter

out = sys.argv[1]
os.makedirs(out, exist_ok=True)
random.seed(7)


def path(name):
    return os.path.join(out, name)


def picture(w, h, seed):
    r = random.Random(seed)
    im = Image.new("RGB", (w, h), tuple(r.randrange(40, 220) for _ in range(3)))
    d = ImageDraw.Draw(im)
    for _ in range(60):
        x, y, s = r.randrange(w), r.randrange(h), r.randrange(20, max(40, w // 3))
        d.ellipse((x - s, y - s, x + s, y + s), fill=tuple(r.randrange(256) for _ in range(3)))
    noise = Image.effect_noise((w, h), 40).convert("RGB")
    return Image.blend(im.filter(ImageFilter.GaussianBlur(3)), noise, .25)


def exif(n):
    e = Image.Exif()
    e[0x010F], e[0x0110], e[0x0132] = "Xiaomi", "Xiaomi 13", f"2026:0{n % 9 + 1}:14 18:2{n % 10}:05"
    e.get_ifd(0x8769)[0x9003] = f"2026:0{n % 9 + 1}:14 18:2{n % 10}:05"
    return e


for n in range(12):
    picture(1600 + n * 40, 1200, n).save(path(f"photo{n}.jpg"), quality=88, exif=exif(n), progressive=n % 3 == 0)
Image.linear_gradient("L").resize((3000, 2000)).convert("RGB").save(path("sky.jpg"), quality=85)
Image.new("RGB", (4000, 3000), (4, 4, 6)).save(path("night.jpg"), quality=90)
picture(900, 700, 50).save(path("restart.jpg"), quality=80, restart_marker_blocks=8)
picture(800, 600, 51).save(path("shot.png"))
picture(500, 400, 52).save(path("bitmap.bmp"))
picture(700, 500, 53).save(path("web.webp"), quality=80)
picture(700, 500, 54).save(path("scan.tif"), compression="tiff_lzw")
picture(700, 500, 55).save(path("mono.tif"))
frames = [picture(240, 180, 60 + i).convert("P") for i in range(5)]
frames[0].save(path("anim.gif"), save_all=True, append_images=frames[1:], duration=90)
picture(700, 500, 56).save(path("print.pdf"))
try:
    picture(640, 480, 57).save(path("modern.avif"))
except Exception as e:
    print("no avif", e)


def ff(name, *args):
    r = subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=6", "-f", "lavfi", "-i", "anoisesrc=d=6:a=0.2", *args, path(name)], capture_output=True, text=True)
    if r.returncode:
        print("ffmpeg", name, r.stderr.strip()[:200])


AV = ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac"]
ff("clip.mp4", *AV)
ff("fast.mp4", *AV, "-movflags", "+faststart")
ff("fragmented.mp4", *AV, "-movflags", "frag_keyframe+empty_moov")
ff("phone.mov", *AV)
ff("old.3gp", *AV, "-f", "3gp")
ff("show.mkv", *AV)
ff("live.mkv", *AV, "-live", "1")
ff("page.webm", "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "libopus")
ff("camcorder.avi", "-c:v", "mpeg4", "-c:a", "libmp3lame")
ff("broadcast.ts", *AV)
ff("disc.mpg", "-c:v", "mpeg2video", "-c:a", "mp2", "-f", "vob")
ff("flash.flv", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac")
ff("windows.wmv", "-c:v", "wmv2", "-c:a", "wmav2")
A = ["-map", "1:a"]
ff("song.mp3", *A, "-c:a", "libmp3lame", "-metadata", "title=Test song")
ff("song.flac", *A, "-c:a", "flac")
ff("song.ogg", *A, "-c:a", "libvorbis")
ff("voice.opus", *A, "-c:a", "libopus")
ff("song.m4a", *A, "-c:a", "aac")
ff("raw.aac", *A, "-c:a", "aac", "-f", "adts")
ff("tone.wav", *A, "-c:a", "pcm_s16le")
ff("music.wma", *A, "-c:a", "wmav2")


def office(name, folder):
    with zipfile.ZipFile(path(name), "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("[Content_Types].xml", "<Types/>")
        for i in range(5):
            z.writestr(f"{folder}/part{i}.xml", "".join(random.choice("abcdef <>/") for _ in range(20000)))


office("letter.docx", "word")
office("sheet.xlsx", "xl")
office("slides.pptx", "ppt")
with zipfile.ZipFile(path("plain.zip"), "w") as z:
    for i in range(3):
        z.write(path(f"photo{i}.jpg"), f"photo{i}.jpg")


class Pipe(io.RawIOBase):
    def __init__(self, f):
        self.f = f

    def writable(self):
        return True

    def write(self, b):
        return self.f.write(b)


with open(path("streamed.zip"), "wb") as raw, zipfile.ZipFile(Pipe(raw), "w", zipfile.ZIP_DEFLATED) as z:
    for i in range(3):
        z.writestr(f"note{i}.txt", os.urandom(30000).hex())

db = path("chat.db")
if os.path.exists(db):
    os.remove(db)
c = sqlite3.connect(db)
c.execute("create table m(t text)")
c.executemany("insert into m values(?)", [("message %d" % i * 20,) for i in range(3000)])
c.commit()
c.close()

open(path("contacts.vcf"), "wb").write(b"".join(b"BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Person %d\r\nTEL:0912%07d\r\nEND:VCARD\r\n" % (i, i) for i in range(200)))
open(path("memo.rtf"), "wb").write(b"{\\rtf1\\ansi " + b"{\\b bold} text \\{ brace \\} \\par " * 400 + b"}")
open(path("page.html"), "wb").write(b"<!DOCTYPE html><html><body>" + b"<p>hello</p>" * 500 + b"</body></html>")
open(path("draw.svg"), "wb").write(b"<svg xmlns='http://www.w3.org/2000/svg'>" + b"<rect width='4' height='4'/>" * 200 + b"</svg>")
amr = b"#!AMR\n" + b"".join(b"\x3c" + os.urandom(31) for _ in range(300))
open(path("voice.amr"), "wb").write(amr)
print(len(os.listdir(out)), "files")
