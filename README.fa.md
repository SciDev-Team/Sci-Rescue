# Sci Rescue

[English](README.md)

[![Latest release](https://img.shields.io/github/v/release/SciDev-Team/Sci-Rescue)](https://github.com/SciDev-Team/Sci-Rescue/releases/latest) [![Downloads](https://img.shields.io/github/downloads/SciDev-Team/Sci-Rescue/total)](https://github.com/SciDev-Team/Sci-Rescue/releases)

اپ ویندوز برای بازیابی فایل از درایوی که پاک، فرمت یا خراب شده. فارسی و انگلیسی، ظاهر تیره و روشن.

**درایو مبدأ فقط خوانده می‌شود.** اپ هیچ‌وقت چیزی روی آن نمی‌نویسد و اجازه‌ی ذخیره روی همان درایو را هم نمی‌دهد.

![انتخاب درایو](docs/drives.png)
![نتیجه‌ی اسکن](docs/results.png)

## اجرا

[SciRescue.exe](https://github.com/SciDev-Team/Sci-Rescue/releases/latest/download/SciRescue.exe) را دانلود و اجرا کنید. نصب نمی‌خواهد. زبان پیش‌فرض انگلیسی است و از بالای پنجره فارسی می‌شود.

> اگر فایل‌ها از روی همین کامپیوتر گم شده‌اند، اپ را روی فلش یا درایو دیگری دانلود کنید تا جای آن‌ها نوشته نشود.

پیش‌نیاز: ویندوز ۱۰ یا ۱۱، ۶۴ بیتی، با WebView2 که معمولاً از قبل روی ویندوز هست.

فلش و کارت حافظه بدون دسترسی مدیر خوانده می‌شوند. برای هارد و SSD داخلی، خود اپ دکمه‌ی «باز کردن با دسترسی مدیر» را نشان می‌دهد.

## سه حالت

| حالت | چه می‌کند |
|---|---|
| فایلی پاک شده | فهرست فایل‌های درایو و سطل بازیافت را می‌خواند. نام و پوشه‌ها حفظ می‌شود |
| فرمت شده، یا باز نمی‌شود | کل سطح را می‌خواند، پارتیشن و پوشه‌ی گم‌شده را پیدا می‌کند و بقیه‌ی فایل‌ها را از روی محتوا می‌شناسد |
| خراب است، یا قطع می‌شود | هر تکه‌ی خوانده‌شده را همان لحظه روی درایو سالم کپی می‌کند، از نقطه‌ی خراب می‌پرد، منتظر وصل شدن دوباره می‌ماند و ادامه می‌دهد. قسمت‌های خالی را آخر می‌خواند و می‌تواند از انتهای درایو شروع کند |

## چه چیزهایی را می‌شناسد

- **فایل‌سیستم:** NTFS (با فایل فشرده و تکه‌تکه)، exFAT، FAT12/16/32، جدول MBR و GPT.
- **از روی محتوا:** JPG، PNG، GIF، BMP، WebP، TIFF، HEIC، AVIF، PSD و خام دوربین (CR2، CR3، NEF، ARW، DNG، RAF، ORF، RW2)؛ MP4، MOV، 3GP، MKV، WebM، AVI، WMV، MPG، TS، FLV؛ MP3، M4A، WAV، FLAC، OGG، Opus، AAC، AMR، WMA؛ PDF، Word، Excel، PowerPoint، RTF، VCF، HTML، XML، PST؛ ZIP، RAR، 7z، APK؛ SQLite و EXE.

## معنی سلامت

| نشان | معنی |
|---|---|
| سالم | ساختار فایل کامل است. در حالت «فایلی پاک شده» فقط ابتدای فایل بررسی می‌شود |
| ناقص | قسمتی خوانده نشده، زیر فایل دیگری رفته یا جای تکه‌ها حدسی است |
| خراب | ابتدای فایل یا بیشتر آن از بین رفته |
| نامشخص | این نوع فایل نشانه‌ی قابل‌بررسی ندارد (مثل متن ساده) |

دکمه‌ی «بررسی داخل فایل» برای ویدیو ۶۴ فریم پراکنده و برای فایل فشرده همه‌ی اعضا را بررسی می‌کند.

## محدودیت‌ها

- فایلی که رویش نوشته شده برنمی‌گردد. SSD هم جای فایل‌های پاک‌شده را معمولاً زود خالی می‌کند.
- فایلی که تکه‌تکه بوده و نامش هم از بین رفته، از روی محتوا کامل ساخته نمی‌شود.
- درایو رمزشده با BitLocker باید اول در ویندوز باز شود و بعد با حرف درایوش اسکن شود. فایل‌سیستم مک و لینوکس خوانده نمی‌شود، ولی جست‌وجو از روی محتوا روی آن‌ها کار می‌کند.
- exe امضای دیجیتال ندارد و SmartScreen ممکن است هشدار بدهد.

## بیلد و تست

پیش‌نیاز: ‎.NET SDK 10.

```powershell
dotnet publish src/App -c Release -r win-x64 --self-contained true -o dist
```

```powershell
dotnet run --project tests/Tests -c Release
```

تست‌های کامل به فایل نمونه نیاز دارند. `tests/Tests/corpus.py` (با Pillow و ffmpeg) آن‌ها را می‌سازد و مسیر پوشه به‌عنوان آرگومان داده می‌شود. `tests/Tests/fat.py` هم ایمیج‌های FAT را برای پر شدن در WSL آماده می‌کند.

| پوشه | محتوا |
|---|---|
| `src/Engine` | خواندن درایو، فایل‌سیستم‌ها، شناسایی محتوا، ذخیره |
| `src/App` | پنجره، پل ارتباطی و رابط کاربری (`ui`) |
| `assets` | لوگو و آیکن |
| `lib/webview2` | فایل‌های Microsoft WebView2 |

پیشرفت اسکن‌ها در `%LOCALAPPDATA%\SciDev\Sci Rescue` ذخیره می‌شود.

## یک قهوه مهمان ما

Sci Rescue رایگان است و رایگان می‌ماند. اگر فایل‌هایتان را برگرداند، می‌توانید با USDT، لایت‌کوین یا بیت‌کوین یک قهوه مهمانمان کنید. حساب کاربری لازم نیست.

<a href="https://scidev.dev/coffee/"><img src="assets/buy-me-a-coffee.png" width="201" alt="Buy me a coffee"></a>

## سازنده‌ها

ساخته‌ی [ابراهیم](https://github.com/ebrahimhaghighat77) و [تیم SciDev](https://github.com/SciDev-Team). [SciDev.dev](https://scidev.dev)، [SciDev.ir](https://scidev.ir)، [تلگرام](https://t.me/SciDevTeam)

[مجوز MIT](LICENSE). فونت‌ها با مجوز [OFL](src/App/ui/fonts/OFL.txt) و WebView2 با [مجوز مایکروسافت](lib/webview2/LICENSE.txt).
