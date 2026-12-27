# HshDetectionEngin.Face

ماژول Face شامل تشخیص YuNet، tracker مبتنی بر IoU، preprocessing اختیاری و شناسایی اختیاری SFace است. SFace مسیر آماده‌سازی اختصاصی خود را دارد و صرفاً resize سادهٔ تصویر نیست. برای رفتار end-to-end به [REBUILD_GUIDE.md](../docs/REBUILD_GUIDE.md) مراجعه کنید.

## مدل‌ها و تنظیمات

[جدول نام‌های مشترک و قرارداد راهنمای تأخیردار](../docs/MODEL-NAMES.fa.md).

نام‌های نمایشی فارسی و انگلیسی مدل‌ها در فایل مشترک
`HshDetectionEngin.Abstractions/Models/face-model-names.json` قرار دارند:
مدل تشخیص معمولی با «چهره‌یاب»، نسخهٔ INT8 با «چهره‌یاب کم‌حجم» و مدل شناسایی
هویت با «شناسایی چهره» نمایش داده می‌شوند. وب و ویندوز، از جمله ویرایشگر مقصد
شناسایی، همین نام‌ها را نشان می‌دهند و مقادیر تنظیمات/نام فایل‌ها حفظ می‌شوند.
طبق درخواست کاربر، نام اصلی مدل فقط پس از ۱۰ ثانیه ماندن موس روی کمبو در
tooltip دیده می‌شود؛ مسیر و پارامترهای نشانی نمایش داده نمی‌شوند. خروج موس،
کلیک، تغییر انتخاب یا خروج از صفحه/پنجره، راهنما و انتظار آن را لغو می‌کند.

- YuNet packageها: `Models/face_yunet_2023mar.hshmodel` (FP32) و `Models/face_yunet_2023mar_int8.hshmodel` (CPU سبک‌تر).
- SFace package: `Models/face_recognition_sface_2021dec.hshmodel` با embedding ورودی 112×112.
- پروژه‌های میزبان `HshVisionLab` و `HshDetectionService` سه بستهٔ همراه چهره را در build/publish به `Models/Face` کپی می‌کنند. lookup داخلی، مسیر flat در `Models` و مسیر قدیمی `Modules/Face/Models` را هم برای سازگاری پشتیبانی می‌کند. در اجرای Debug/Visual Studio، `HshDetectionEngin.Face/Models` نیز fallback است تا مدل‌های repository بدون کپی اضافه قابل استفاده باشند. میزبان سفارشی باید بسته‌ها را در یکی از مسیرهای runtime نصب کند.
- UI مقدار `FaceInputSize` را از catalog مدل می‌گیرد؛ برای packageهای فعلی YuNet که tensor ثابت دارند، فقط `640` معتبر/نمایش‌داده‌شده است. runtime نیز اندازهٔ واقعی مدل را از metadata می‌خواند و ورودی `640×640` می‌سازد؛ مقدارهای قدیمی مانند `320` در فایل‌های legacy ممکن است باقی بمانند اما راه کنترل سرعت مدل فعلی نیستند.
- `Threads` در `SessionOptions.IntraOpNumThreads` برای sessionهای YuNet و SFace اعمال می‌شود و از تنظیم `Threads` همان آیتم Face می‌آید؛ UI کنترل Threads را هنگام انتخاب آیتم بین بخش‌های Plate و Face sync می‌کند. مقدار سطح دوربین فقط هنگام ساخت آیتم Face جدید به‌عنوان default استفاده می‌شود.

`FacePreprocessing` پیش‌پردازش عمومیِ مسیر تشخیص YuNet است، نه پیش‌نیاز SFace. مقدار پیش‌فرض و مقدار توصیه‌شده هنگام فعال‌بودن recognition، `None` است. حالت `Standard` روشنایی/کنتراست را تغییر می‌دهد و `Advanced` تصویر را خاکستری و equalize می‌کند؛ این تغییرات می‌توانند embedding SFace را ناپایدار کنند.

`FaceModule` registration و factory ساخت `FacePipeline` را در اختیار Composition Root می‌گذارد؛ `CameraPipelineCoordinator` مانند Plate آن را برای هر ROI مستقل اجرا می‌کند. `FacePipeline` هنگام ساخت، feature معتبر `Face` می‌خواهد. تصویر ROI پس از preprocessing ابتدا به `FaceInputSize` و سپس به ورودی ثابت `640×640` resize می‌شود و bounds خروجی به مختصات ROI اصلی برمی‌گردد. در مسیر SFace، پنج landmark چهره با تبدیل similarity به crop هم‌تراز `112×112` تبدیل می‌شوند؛ سپس مدل SFace ورودی RGB و embedding را تولید می‌کند و مقایسه با cosine similarity انجام می‌شود. بنابراین `FaceInputSize` اندازهٔ میانی YuNet است و اندازهٔ ورودی SFace نیست. نتیجه `AnalysisKind.Face` با confidence، bounds، TrackId، label و metadata هویت است.

## شناسایی و database

با SFace و `FaceDatabase`، embedding همهٔ نمونه‌های یک شخص مقایسه می‌شود و بالاترین similarity نتیجهٔ آن شخص است. `FaceDatabase` اکنون adapter دیتابیس مرکزی `identity-database.db` است؛ جدول `People` با Palm و پلاک مشترک است و دادهٔ اختصاصی چهره در `FaceSamples` قرار دارد. چهرهٔ ناشناس جدید به‌صورت `Unknown #NNNN` در database ثبت می‌شود؛ برای جلوگیری از ثبت تکراری، از هر فرد ناشناس حداکثر هر 10 ثانیه یک نمونهٔ جدید ذخیره می‌شود. Rename از فرم هویت، فرد را از حالت ناشناس خارج می‌کند و نمونه‌هایش در شناسایی نام‌دار استفاده می‌شوند. `PersonNumber` بین modalityهای یک شخص مشترک و `SampleNumber` برای هر نوع نمونه مستقل است.

```csharp
using HshDetectionEngin.Face;
using HshDetectionEngin.Licensing;

var license = LicenseValidator.Load(
    Path.Combine(AppContext.BaseDirectory, "license.hshlic"));
var database = FaceDatabase.Load(
    Path.Combine(AppContext.BaseDirectory, "identity-database.db"));

using var pipeline = new FacePipeline(
    Path.Combine(AppContext.BaseDirectory, "Models", "Face", "face_yunet_2023mar.hshmodel"),
    recognitionModelPath: Path.Combine(AppContext.BaseDirectory, "Models", "Face", "face_recognition_sface_2021dec.hshmodel"),
    database: database,
    license: license);
```

برای enrollment با تصویر، از `FacePipeline.RegisterIdentity(name, faceImage, databasePath, sourceFileName)` استفاده کنید. API تصویر را بررسی می‌کند، دقیقاً یک چهره می‌خواهد، landmarkها را هم‌تراز می‌کند، crop JPEG و embedding را داخل `identity-database.db` ثبت می‌کند و سقف 10 نمونه را enforce می‌کند. `FaceDatabase` در این نسخه adapter سازگارکنندهٔ جدول `FaceSamples` در دیتابیس مرکزی است؛ فرم Windows با عنوان `Identity database` نیز شخص، پلاک، Face و Palm را یکجا مدیریت می‌کند. تصویر بسیار کوچک، تار یا شدیداً پوشیده ممکن است برای ثبت مناسب نباشد؛ اگر SFace برای pipeline فعال نباشد، enrollment خطا می‌دهد. `FaceDatabase.GetSamples(includeImages: true)` برای نمایش تصویر در گرید و `FindSimilar` برای مقایسهٔ نمونه‌ها استفاده می‌شوند.

## رفتار UI/Runtime

Overlay صورت حدود 2.5 ثانیه باقی می‌ماند. confidence پایین‌تر از `FaceConfidence` در بازهٔ تصویری ۱۰٪ مجاز قرمز است و وارد tracking، recognition یا history نمی‌شود؛ مقدار پذیرفته‌شده سبز است. ثبت history علاوه بر پذیرش detector، عبور از `FaceRecordConfidence` را نیز لازم دارد. فاصلهٔ ثبت مجدد همان هویت از `EventCooldownSeconds` همان پردازش گرفته می‌شود؛ صفر محدودیت را خاموش می‌کند و انتهای دقیق بازه مجاز است. تغییر Track برای هویت ثابت محدودیت را دور نمی‌زند. در نبود هویت، Track در محدودهٔ session پردازش، ROI و آیتم پردازش استفاده می‌شود. تکرارهای حذف‌شده مبدأ زمان را جلو نمی‌برند و فاصلهٔ یک پردازش، سابقهٔ پردازش دیگر را پاک نمی‌کند.
