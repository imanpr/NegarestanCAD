&lt;div dir=&quot;rtl&quot;&gt;

# نگارستان کَد (NegarestanCAD) — نسخه 1.4.0

**سامانه حرفه‌ای ویندوزی نمایش نقشه‌های DWG / DXF، تصاویر ماهواره‌ای زمین، مدیریت چندمحدوده‌ای املاک، تبدیل مختصات UTM و چاپ رسمی مهندسی**

توسعه یافته توسط **شهرداری بریس** — **ایمان پرهیزکار** (سال 1405)

&lt;p&gt;
  &lt;a href=&quot;https://dotnet.microsoft.com/&quot;&gt;&lt;img src=&quot;https://www.google.com/search?q=https://img.shields.io/badge/Platform-Windows%2520(.NET%25208%2520WPF)-0EA5E9&quot; alt=&quot;Platform&quot; /&gt;&lt;/a&gt;
  &lt;a href=&quot;LICENSE&quot;&gt;&lt;img src=&quot;https://img.shields.io/badge/License-MIT-10B981&quot; alt=&quot;License&quot; /&gt;&lt;/a&gt;
  &lt;a href=&quot;https://www.google.com/search?q=https://github.com/imanpr/NegarestanCAD/releases/tag/v1.4.0&quot;&gt;&lt;img src=&quot;https://www.google.com/search?q=https://img.shields.io/badge/Release-v1.4.0-6366F1&quot; alt=&quot;Release v1.4.0&quot; /&gt;&lt;/a&gt;
  &lt;a href=&quot;https://github.com/imanpr/NegarestanCAD/releases/download/v1.4.0/NegarestanCAD-v1.4.0-Setup.exe&quot;&gt;&lt;img src=&quot;https://www.google.com/search?q=https://img.shields.io/badge/Download-Windows%2520Setup%2520v1.4.0-16A34A&quot; alt=&quot;Download Setup&quot; /&gt;&lt;/a&gt;
&lt;/p&gt;

---

&lt;p&gt;
  &lt;img src=&quot;docs/screenshot-main.png&quot; alt=&quot;نمای اصلی نگارستان کَد&quot; width=&quot;100%&quot; /&gt;
&lt;/p&gt;
&lt;p&gt;
  &lt;img src=&quot;docs/screenshot-print.png&quot; alt=&quot;نمای پیش‌نمایش پرینت نگارستان کَد&quot; width=&quot;100%&quot; /&gt;
&lt;/p&gt;

## دانلود مستقیم (ویندوز 64 بیتی)

- **نسخه نصبی استاندارد (پیشنهادی):** [دانلود مستقیم NegarestanCAD-v1.4.0-Setup.exe](https://github.com/imanpr/NegarestanCAD/releases/download/v1.4.0/NegarestanCAD-v1.4.0-Setup.exe) *(شامل شورت‌کات دسکتاپ/استارت و ثبت خودکار فایل‌های `.cadproj`)*
- **نسخه پرتابل بدون نیاز به نصب (ZIP):** [دانلود مستقیم NegarestanCAD-v1.4.0-win-x64.zip](https://github.com/imanpr/NegarestanCAD/releases/download/v1.4.0/NegarestanCAD-v1.4.0-win-x64.zip)

---

## ویژگی‌های جدید نسخه 1.4.0

- **پشتیبانی کامل از چند محدوده و مسیر همزمان (مدیریت املاک و مالکین):**
  - تعریف همزمان چند ملک یا مسیر با **نام مالک، رنگ متمایز، تیک نمایش/مخفی کردن (چشم)** و دبل‌کلیک برای زوم فوری روی هر محدوده
  - نمایش زنده **نام مالک + مساحت یا طول مسیر** روی هر قطعه در نقشه CAD، نقشه ماهواره‌ای و خروجی پرینت رسمی
  - **تشخیص خودکار همپوشانی (تداخل املاک):** محاسبه دقیق مساحت تداخل بین محدوده‌های بسته (محدب و مقعر) همراه با هشدار متنی و هاشور قرمز روی نقشه
  - **چاپ رسمی انعطاف‌پذیر:** انتخاب بین **چاپ همه محدوده‌های روشن** (همراه با جدول خلاصه مالکین و گزارش تداخل) یا **انتخاب و چاپ یک مالک مشخص** (با تکمیل خودکار نام مالک و جداول کامل مختصات و اضلاع)
  - خروجی چندمحدوده‌ای **Google Earth (KML/KMZ)** با رنگ و نام هر مالک و خروجی **DXF** با لایه مجزا برای هر محدوده + حفظ سازگاری کامل با فایل‌های `.cadproj` نسخه‌های قبلی
- **انتخاب خودکار قطعه از روی DWG (`✨ انتخاب قطعه DWG`):**
  - با حرکت موس روی مرز هر قطعه یا مسیر در فایل DWG و یک کلیک، تمام رئوس آن به‌صورت خودکار وارد لیست نقاط شده و مساحت، جدول مختصات و موقعیت ماهواره‌ای آن فوراً آماده می‌شود
- **حریم‌گذاری و عقب‌نشینی خودکار (`Offset / Buffer`):**
  - وارد کردن مقدار حریم (عدد مثبت، مثلاً حریم ۶۰ متری دریا یا ۵ متری معبر) یا عقب‌نشینی داخلی (عدد منفی، مثلاً `-2` متر) با رسم مرز موازی روی نقشه CAD، ماهواره و چاپ و محاسبه جداگانه **مساحت نوار حریم/عقب‌نشینی**
- **جستجوی متن داخل نقشه DWG (`Ctrl+F`):**
  - جستجوی فوری شماره پلاک، نام محله یا کاربری در تمام متون فارسی، انگلیسی و SHX نقشه DWG و زوم مستقیم همراه با نشانگر روی نتیجه انتخاب‌شده
- **بازگشت به عقب و جلو (`Undo / Redo` با `Ctrl+Z` و `Ctrl+Y`):**
  - ثبت خودکار تاریخچه برای تمام عملیات افزودن، جابجایی، حذف، مرتب‌سازی، تغییر حریم و مدیریت محدوده‌ها
- **بهینه‌سازی عمیق سرعت رندر DWG (موتور ۶۰ فریم واقعی):**
  - پیاده‌سازی **شاخص فضایی شبکه‌ای (Spatial Grid 64×64)** برای رندر فوق‌سریع و OSNAP آنی روی نقشه‌های ۴۰۰+ هزار المانی
  - **زوم و جابجایی فوری بدون تاخیر (Smart Debounce)** + حذف جزئیات زیر یک پیکسل (**LOD**) و کش پایدار قلم‌ها و رنگ‌ها

## ویژگی‌های نسخه 1.3.0

- **موتور بومی رندر فونت‌های برداری فارسی AutoCAD (`.shx`):** خواندن مستقیم فونت‌های قدیمی `FARSI.SHX`، `MITRA.SHX`، `nazanin.shx` و... از پوشه `CadFonts` با اصلاح خودکار جهت راست‌به‌چپ
- **حالت مسیر باز (`Open Route`):** امکان رسم و اندازه‌گیری مسیرها و معابر بدون بستن پلیگون و محاسبه مساحت در نقشه و چاپ رسمی
- **خط‌کش چندنقطه‌ای (Polyline Ruler):** اندازه‌گیری مسیرهای چندضلعی با نمایش طول هر قطعه و مجموع کل در هر دو نقشه CAD و ماهواره
- بهبود رندر `Hatch` (الگودار، بیضی و ماسک)، فیلتر بلوک‌های خاموش/فریز (`Insert`)، اصلاح نمایش تک‌نقطه در پرینت رسمی و بهبود کنتراست جداول در تم تیره

---

## امکانات کامل سامانه

- **نمایش DWG و DXF بدون نیاز به AutoCAD:** رندر ۶۰ فریم با شاخص فضایی و کش تصویری، پشتیبانی از `Line`، `LwPolyline` (با Bulge و عرض واقعی `ConstantWidth`)، `Polyline2D/3D`، `Circle`، `Arc`، `Ellipse`، `Spline`، `Solid`، `Hatch`، `Text/MText` و فونت‌های فارسی `.shx`، بلوک‌های تودرتو (`Insert`)، مدیریت لایه‌ها و **OSNAP زنده**.
- **نقشه ماهواره‌ای بومی با همگام‌سازی زنده دوطرفه (CAD ↔ زمین):** پشتیبانی از Google Hybrid (فارسی)، Google Satellite، Esri World Imagery و OpenStreetMap با کش حافظه/دیسک، سه حالت نمایش با اسپلیتر و قابلیت کار مستقل بدون فایل DWG.
- **تبدیل دقیق دوطرفه UTM ↔ Lat/Lon (WGS84):** تمام ۶۰ زون (پیش‌فرض **41N**)، ورودی اعشاری و DMS، ورود سریع با کلید `+`، درگ نقاط روی هر دو نقشه، مرتب‌سازی ساعتگرد و محاسبه مساحت واقعی زمین (با ضریب مقیاس UTM).
- **ذخیره پروژه و خروجی/ورودی چندفرمته:** `.cadproj` (چندمحدوده‌ای)، **Excel (`.xlsx`)**، **CSV / TXT**، **DXF** و **KML / KMZ** (Google Earth).
- **پرینت رسمی مهندسی:** A4/A3 افقی و عمودی، چاپ دوگانه (CAD + ماهواره)، چاپ تکی یا گروهی محدوده‌ها، کارتوش کامل با تاریخ شمسی و لوگو، فلش شمال، خط‌کش مقیاس گرافیکی و خروجی 300 DPI PNG.

---

## نصب و اجرا

### ۱. نصب سریع روی ویندوز (توصیه‌شده)
فایل نصبی [NegarestanCAD-v1.4.0-Setup.exe](https://github.com/imanpr/NegarestanCAD/releases/download/v1.4.0/NegarestanCAD-v1.4.0-Setup.exe) را دانلود و اجرا کنید.

### ۲. اجرای نسخه پرتابل (بدون نصب)
فایل [NegarestanCAD-v1.4.0-win-x64.zip](https://github.com/imanpr/NegarestanCAD/releases/download/v1.4.0/NegarestanCAD-v1.4.0-win-x64.zip) را دانلود، استخراج و `NegarestanCAD.exe` را اجرا کنید.

### ۳. بیلد از سورس‌کد
پیش‌نیاز: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) یا Visual Studio 2022

```bat
git clone https://github.com/imanpr/NegarestanCAD.git
cd NegarestanCAD
build.bat
```
فایل اجرایی مستقل در مسیر `publish\win-x64\NegarestanCAD.exe` ساخته می‌شود.

---

## کتابخانه‌های متن‌باز

- [ACadSharp 3.8.35](https://www.nuget.org/packages/ACadSharp) — خواندن و نوشتن فایل‌های DWG و DXF
- [ClosedXML 0.105.1](https://www.nuget.org/packages/closedxml/) — خروجی و ورودی فایل‌های Excel (`.xlsx`)
- [Vazirmatn](https://github.com/rastikerdar/vazirmatn) — فونت فارسی رابط کاربری و چاپ

---

## درباره سازنده

- **سازمان:** شهرداری بریس — [www.beris.ir](https://www.beris.ir)
- **طراحی و توسعه:** ایمان پرهیزکار — [imanic.ir](https://imanic.ir)
- **سال انتشار:** 1405

&lt;/div&gt;
