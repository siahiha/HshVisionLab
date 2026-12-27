# پیکربندی runtime

## زبان رابط کاربری

رابط برنامه از فارسی و انگلیسی پشتیبانی می‌کند. دکمهٔ زبان در نوار بالای پنجرهٔ اصلی بین دو زبان جابه‌جا می‌شود؛ پس از انتخاب زبان، برنامه برای اعمال کامل تغییرات دوباره راه‌اندازی می‌شود. انتخاب زبان در فایل `ui-language.txt` کنار executable ذخیره می‌شود. مقادیر فنی تنظیمات مانند `TCP`، `FFmpeg`، نام مدل‌ها و کلیدهای JSON تغییر نمی‌کنند.

قانون فونت رابط: در زبان فارسی خانوادهٔ فونت `Tahoma` با اندازهٔ پیش‌فرض ۸ استفاده می‌شود؛ در زبان انگلیسی خانوادهٔ `Segoe UI` و اندازهٔ پیش‌فرض فعلی حفظ می‌شود. اندازه‌های اختصاصی تیترها، دکمه‌های کوچک و آیکون‌ها طبق طراحی همان کنترل باقی می‌مانند.

آیکون دکمه‌های اصلی، عملیات دوربین، ROI و بانک اطلاعات چهره از Material Icons رسمی انتخاب شده‌اند؛ فونت در resource داخلی برنامه قرار دارد و برنامه برای نمایش آیکون‌ها به دسترسی اینترنت یا نصب Material Icons روی سیستم مقصد نیاز ندارد.

دکمه‌های `Start`، `Stop`، `Edit` و `Delete` روی کارت‌های دوربین به‌صورت آیکون‌محور و کم‌عرض هستند؛ متن آن‌ها در Tooltip نمایش داده می‌شود.

راهنمای بازسازی رفتار و سازگاری فایل‌ها در [REBUILD_GUIDE.md](REBUILD_GUIDE.md) است. این فایل مرجع سریع `settings.json` است.

## نام نمایشی مدل و مقدار تنظیمات

وب و ویندوز برای همهٔ انتخابگرهای مدل از نام‌های مستعار محلی‌شده استفاده می‌کنند؛
فهرست کامل و محل نگاشت‌ها در [مرجع نام‌های مدل](MODEL-NAMES.fa.md) است.
برای نمونه، `best.onnx` با «پلاک‌خوان کامل ۱»، `face_yunet_2023mar_int8.onnx`
با «چهره‌یاب کم‌حجم» و `yolox_nano.onnx` با «اشیایاب ۱» نمایش داده می‌شوند.
نام‌های فنی جدول‌های تنظیمات این سند، مقدارهای واقعی ذخیره‌شده‌اند؛ نام مستعار
در `ModelFile`، `CharacterModelFile`، `RecognitionModelFile`،
`DetectorModelFile`، `VehicleDetectorModelFile` یا `ParkingCamera.Model`
ذخیره نمی‌شود. تغییر زبان یا عنوان، انتخاب مدل و اندازهٔ ورودی را عوض نمی‌کند.

نام اصلیِ فایل مدل انتخاب‌شده تنها پس از ۱۰ ثانیه ماندن موس روی کمبو در راهنما
دیده می‌شود. خروج موس، کلیک یا تغییر انتخاب، انتظار و راهنما را لغو می‌کند؛
ورود بعدی به انتظار کامل تازه نیاز دارد. نام فایل بدون مسیر و پارامترهای نشانی
نمایش داده می‌شود. این استثنا به tooltip تأخیردار کمبو محدود است.

## محل و ساختار

برنامهٔ Windows تنظیمات دوربین را در `settings.json` کنار `HshVisionLab.exe` ذخیره می‌کند. سرویس فایل مستقل `config/settings.json` را کنار فایل اجرایی خودش نگه می‌دارد. نمونهٔ ساختار ریشه در هر دو فایل به شکل زیر است.

```json
{
  "Cameras": [ /* CameraSettings مستقل */ ],
  "SelectedCameraId": "camera-id"
}
```

نمونهٔ کامل و قابل‌ویرایش در [settings.optimized.example.json](../settings.optimized.example.json) قرار دارد. نقطه‌های ROI نرمال‌شده‌اند: `0..1` نسبت به عرض و ارتفاع تصویر اصلی.

### تنظیمات دوربین پارکینگ

تنظیمات «پایش جایگاه» در برنامهٔ مستقل ویندوز در `parking.json` و در سرویس در `config/parking.json` کنار فایل اجرایی ذخیره می‌شوند. قرارداد کد در [ParkingSettings.cs](../HshDetectionEngin.Abstractions/Configuration/ParkingSettings.cs) و قواعد پذیرش در [ParkingStore.cs](../HshDetectionEngin.Abstractions/Configuration/ParkingStore.cs) هستند. مقادیر زیر نام فیلدهای JSON سرویس‌اند؛ هر دوربین تنظیمات مستقل دارد.

| فیلد | پیش‌فرض | دامنه و کاربرد |
| --- | --- | --- |
| `targetType` | `vehicle` | `vehicle` برای خودرو و `person` برای حضور انسان؛ مقدارهای وضعیت در هر دو نوع `occupied`/`empty` هستند. |
| `sourceKind` / `transport` | `shared` / `tcp` | منبع `shared`، `rtsp`، `usb` یا `snapshot`؛ انتقال `tcp` یا `udp`. |
| `enabled` / `reconnectDelaySec` | `true` / ۳ | فعال بودن و فاصلهٔ اتصال مجدد ۱ تا ۱۲۰ ثانیه. |
| `model` / `inputSize` | `yolox_nano.onnx` / ۰ | مدل نصب‌شده و اندازهٔ اعلام‌شده در catalog؛ صفر یعنی اندازهٔ پیش‌فرض مدل. مقدار غیرصفر فقط ۴۱۶، ۶۴۰ یا ۹۶۰ و با پشتیبانی مدل پذیرفته می‌شود. |
| `intervalSeconds` | ۵ | ۱ تا ۳۶۰۰ ثانیه بین نوبت‌های بررسی. نمایش زندهٔ دوربین مستقل از این فاصله است. |
| `confidence` | ۰٫۳۰ | ۰٫۰۱ تا ۱ برای حداقل اطمینان کادر خودرو یا انسان، مطابق نوع رصد. |
| `showVehicleBoxes` | `true` | نمایش کادر خودروها یا افراد در رابط؛ روی تشخیص، وضعیت و ثبت تاریخچه اثر ندارد. |
| `occupiedConfirmations` | ۳ | تعداد صحیح و مثبتِ بررسی‌های معتبر و پیاپی لازم برای تأیید پُر بودن. |
| `emptyConfirmations` | ۲ | تعداد صحیح و مثبتِ بررسی‌های معتبر و پیاپی لازم برای تأیید خالی بودن. |
| `ambiguityTimeoutSeconds` | ۳۰ | عدد صحیح ۰ تا ۳۶۰۰ ثانیه؛ یک مهلت مشترک برای همهٔ نقاط همان دوربین. صفر یعنی ابهام فوراً «نامشخص» شود. |

همین دو حد برای تغییر رنگ و ثبت رویداد استفاده می‌شوند؛ دامنهٔ هر شمارش ۱ تا `Int32.MaxValue` است. در تنظیمات قدیمی که فیلدهای شمارش را ندارند، پیش‌فرض هر فیلد اعمال می‌شود. مدل خالی فقط هنگام ذخیرهٔ دوربین بدون جایگاه مجاز است؛ چنین دوربینی پایش وضعیت ندارد.

هر عضو `spots` شامل `id`، `name`، `x` و `y` و آرایهٔ اختیاری `supportPoints` از `{ id, x, y }` است. مختصات باید متناهی و در بازهٔ ۰ تا ۱ باشند. نام جایگاه پس از trim در همان دوربین بدون حساسیت به بزرگی حروف یکتاست. هر جایگاه صفر تا هشت نقطهٔ فرعی با شناسه‌های یکتا و موقعیت متفاوت از هم و نقطهٔ اصلی دارد؛ یک نقطه قابل ذخیره است ولی تصمیم اکثریت فرعی به حداقل دو نقطه نیاز دارد. هنگام ویرایش، نبودن `supportPoints` یا `null` نقاط قبلی همان شناسهٔ جایگاه را حفظ می‌کند و `[]` آن‌ها را پاک می‌کند.

گزینه‌های تعریف خودکار جزو `ParkingCamera` و تنظیمات پایش نیستند: `ParkingDiscoveryOptions` پیش‌فرض‌های `label="A"`، `startNumber=1` و `durationSeconds=10` دارد؛ برچسب پس از trim حداکثر ۳۲ نویسه، بدون نویسهٔ کنترلی، شمارهٔ شروع ۱ تا ۱٬۰۰۰٬۰۰۰٬۰۰۰ و مدت ۵ تا ۳۰ ثانیه است. نتیجه فقط پیش‌نویس جایگاه‌ها را تغییر می‌دهد و برای ماندگاری به ذخیرهٔ دوربین نیاز دارد. [راهنمای نمایش اولیه، تعریف خودکار و تاریخچه](PARKING.fa.md) و [قرارداد API](service/04-API.md).

## خواندن پلاک و OCR تکمیلی

در پردازش مستقیم، مدل ترکیبی مانند `EOS_IDR` ابتدا نویسه‌های خودش را می‌خواند. `Confidence` آستانهٔ کادر است. اگر هشت نویسه با امتیاز برابر یا بالاتر از `CharacterConfidence` پلاک ایرانی معتبری بسازند، همان متن پذیرفته می‌شود. با فعال بودن `CharacterRecognitionEnabled`، برش پلاک در صورت خوانش ناقص یا نامعتبر به مدل `CharacterModelFile` فرستاده می‌شود. برای مدل صرفاً کادر، این گزینه امکان خواندن متن را فراهم می‌کند. `CharacterMaxFps` نرخ اجرای OCR مستقل را به‌ازای هر مسیر ردیابی محدود می‌کند. صفر یعنی اجرای OCR در هر نوبت تشخیصِ نیازمند خواندن. منبع متن در `RecognitionSource` ثبت می‌شود.

گزینهٔ «OCR تکمیلی» (`SupplementaryOcr`) به‌صورت پیش‌فرض روشن است، از جمله هنگام بارگذاری تنظیمات قدیمی که این فیلد را ندارند. آستانه و محل تنظیم آن به روش اجرای پردازش بستگی دارد.

| روش اجرا | محل تنظیم گزینه و آستانه |
| --- | --- |
| مستقیم (`Inline`) | در پردازش پلاکِ ROI، `Options.SupplementaryOcr` و `Options.CharacterConfidence` را تنظیم کنید. این قاعده برای خواندن نویسه‌ها با مدل ترکیبی هم کاربرد دارد. |
| صف‌دار (`TrackAndQueue`) | در تعریف تشخیص پلاکِ انتخاب‌شده برای همان دوربین، `RecognitionDefinitions[].SupplementaryOcr` و `Confidence` را تنظیم کنید. آستانهٔ کادر همچنان از وظیفهٔ ROI خوانده می‌شود. |

خوانش کامل و معتبر با همهٔ نویسه‌ها در آستانه یا بالاتر فوراً پذیرفته می‌شود. متن ناقص یا دارای یک یا دو نویسهٔ زیر آستانه می‌تواند با فریم تازهٔ همان مسیر تکمیل شود. برای متن ترکیبی هر جایگاه باید در دست‌کم یک فریم امتیاز کافی داشته باشد و ترتیب نویسه‌ها تنها یک متن معتبر بسازد. خوانش کامل با سه نویسهٔ ضعیف یا بیشتر در ترکیب چندفریمی شرکت نمی‌کند. اگر فقط یک فریم در دسترس بماند، متن کامل و معتبر با میانگین امتیاز نویسه‌ها سنجیده می‌شود. مهلت تصمیم مستقیم سه ثانیه پس از آخرین خوانش تازهٔ در انتظار است. در حالت صف‌دار، `MaxSampleAgeMs` و `MaxAttemptsPerTrack` همان دوربین مهلت و سقف تلاش را تعیین می‌کنند. با خاموش‌کردن گزینه، خوانش‌ها مستقل ارزیابی می‌شوند. [مدل‌ها، پیش‌پردازش و قواعد ترکیب شواهد](../HshDetectionEngin.Plate/README.md)

ثبت تاریخچهٔ «تشخیص نادرست» از تنظیمات سرویس کنترل می‌شود. در `config/service-settings.json`، مقدار پیش‌فرض `Runtime.RecordRejectedPlates` روشن و `Runtime.RejectedPlateMinimumBoxConfidence` برابر `0.80` است. برای ثبت، امتیاز کادر باید به هر دو آستانهٔ کادرِ وظیفه و حداقل ثبت برسد و علت نهایی خوانش تازه `IncompleteText` یا `LowRecognitionConfidence` باشد. این دو تنظیم روی انتخاب متن OCR اثری ندارند.

## Identity database

`identity-database.db` کنار `HshVisionLab.exe` ساخته می‌شود و دیتابیس مرکزی SQLite است. جدول‌های `People`، `PersonPlates`، `FaceSamples` و `PalmSamples` به‌ترتیب شخص، پلاک‌های مرتبط، نمونه‌های چهره و نمونه‌های کف‌دست را نگه می‌دارند. هر modality از `PersonId` مشترک استفاده می‌کند؛ بنابراین یک نفر می‌تواند چند پلاک و چند نمونهٔ Face/Palm داشته باشد. فرم Windows و صفحهٔ وب `مدیریت افراد`، ایجاد/rename/delete شخص، مدیریت پلاک و افزودن/حذف نمونه‌های Face/Palm را انجام می‌دهند؛ صفحهٔ وب برای هر فرد سه تب `چهره`، `پالم` و `پلاک` دارد و حذف گروهی نیز ارائه می‌کند. `face-database.db` و `palm-database.db` قدیمی در هر بار load به‌صورت مستقل برای migration بررسی می‌شوند و نمونه‌های تکراری دوباره وارد نمی‌شوند.

## گروه‌های تنظیمات هر دوربین

| گروه | فیلدها | نکتهٔ رفتاری |
| --- | --- | --- |
| هویت و اتصال | `Id`، `Name`، `SourceUrl`، `Transport`، `ReconnectDelaySec` | در ویندوز و سرویس، RTSP مستقیماً با FFmpeg و یک thread decoder دریافت می‌شود. TCP/UDP قابل انتخاب است. برای وب‌کم، شناسهٔ `usb:` بر اساس مسیر دستگاه ویندوز ذخیره و هنگام اتصال به شمارهٔ DirectShow تبدیل می‌شود. شماره‌های ذخیره‌شدهٔ قبلی هم معتبرند. |
| دریافت فریم | newest-frame | source همیشه فقط جدیدترین فریم را نگه می‌دارد و فریم منتظر قبلی را آزاد می‌کند. بافر تکمیل تشخیص Face/Plate ظرفیت و سقف حافظهٔ جداگانه دارد. |
| مسیرهای پردازش | `Rois[].Processing[]`، `Rois[].ProcessingMode`، `PlateEnabled`، `FaceEnabled`، `ProcessingSchemaVersion` | ROIهای فعال یک دوربین موازی اجرا می‌شوند. `ProcessingMode` برای taskهای داخل همان ROI مقدار `Sequential` یا `Parallel` دارد؛ مقدار پیش‌فرض `Sequential` است. فقط ROIهایی که زیرمجموعهٔ Processing فعال دارند تحلیل می‌شوند؛ Booleanها برای سازگاری و خلاصهٔ فعال‌بودن نگه داشته می‌شوند. `CameraSettings.Processing` فقط legacy است. |
| Plate | `Options: PlateProcessingOptions` به‌همراه `MaxFps` و `Threads` | مدل کادر (`ModelFile`)، اندازهٔ ورودی (`InputSize`)، `Preprocessing`، `Confidence`، `NmsIoU`، تنظیمات OCR مستقیمِ بالا، `TrackMaxMisses` و `EventCooldownSeconds`. مدل کادر و مدل OCR از فهرست مدل‌های مربوط به خود انتخاب می‌شوند. اندازه‌های قابل انتخاب کادر از `inputSizes` همان مدل می‌آیند. OCR طبق قرارداد دیکودر و manifest هم‌نام `.ocr.json` برش پلاک را آماده می‌کند. `Preprocessing` فقط در مسیر خواندن نویسه‌ها با مدل ترکیبی و OCR مستقل خاموش کاربرد دارد. مدل کادر بسته به قراردادش از حاشیه‌گذاری یا تغییر اندازهٔ مستقیم استفاده می‌کند. نام مدل‌ها منطقی است و در زمان اجرا به بستهٔ هم‌نام `.hshmodel` تبدیل می‌شود. |
| Face | `Options: FaceProcessingOptions` به‌همراه `MaxFps` و `Threads` | شامل مدل YuNet، preprocessing، confidence، recognition، NMS، TopK، tracking، record confidence و cooldown است و در UI در گروه‌های جداگانهٔ Face detection، Face identification و Tracking/recording نمایش داده می‌شود. `FacePreprocessing` در مدل typed با نام `Preprocessing` نگه‌داری می‌شود. Face به‌صورت pipeline ساخته می‌شود؛ هنگام فعال‌بودن SFace مقدار `None` توصیه می‌شود. SFace به‌صورت مستقل landmark alignment و ورودی `112×112` خود را دارد. `Threads` در تنظیمات همان آیتم پردازش ذخیره می‌شود و به `IntraOpNumThreads` sessionهای ONNX Runtime وصل می‌شود؛ `MaxFps` فقط سقف همان آیتم Face است. مدل‌ها ابتدا از `Models/Face`، سپس `Models` و در نهایت مسیر قدیمی `Modules/Face/Models` خوانده می‌شوند؛ در Debug، `HshDetectionEngin.Face/Models` نیز fallback است. |
| Palm | `Options: PalmProcessingOptions` به‌همراه `MaxFps` و `Threads` | شامل detector model، input size، detection confidence، NMS، حداکثر دست، recognition model، recognition input size، known threshold، unknown threshold، tracking و cooldown است و در UI در بخش‌های Palm detection، Palm identification و Palm tracking/recording نمایش داده می‌شود. `DetectorKind` از نام مدل انتخابی به‌صورت خودکار تعیین می‌شود و ComboBox جداگانه ندارد؛ BlazePalm ورودی 192 و RTMDet ورودی 320 دارد. runtime فقط packageهای `.hshmodel` را از `Models/Palm` و مسیرهای Debug مجاز می‌خواند و ONNX خام را رد می‌کند. Palm شناخته‌شده با نام شخص و Palm ناشناس با رکورد `Unknown Palm #NNNN` در دیتابیس مرکزی نگه‌داری می‌شود؛ حتی در حالت detector-only، crop ناشناس ثبت می‌شود تا از فرم Windows به شخص اختصاص یابد. |
| Identity | `identity-database.db` با جدول‌های `People`، `PersonPlates`، `FaceSamples` و `PalmSamples` | هر شخص یک `PersonId` مشترک دارد و می‌تواند چند پلاک، نمونهٔ چهره و نمونهٔ کف دست داشته باشد. فرم Windows با عنوان `Identity database` مدیریت اشخاص، پلاک‌ها، نمونه‌های Face و Palm و حذف/rename آن‌ها را انجام می‌دهد. |
| Motion و نمایش | `DrawBoxes`، `DetectionOverlayHoldMs`، `MotionGateEnabled`، `MotionFps`، `MotionThreshold`، `MotionChangedPercent`، `MotionRoiScalePercent`، `MotionHoldMs`، `ActiveDetectionFps`، `IdleDetectionFps` | `DetectionOverlayHoldMs` مدت نمایش آخرین کادر/نتیجهٔ تشخیص برحسب میلی‌ثانیه است و مقدار پیش‌فرض آن `2500` است؛ برای هر نوع تشخیص مستقل اعمال می‌شود. در idle با مقدار `0` برای `IdleDetectionFps` inference متوقف می‌شود. |
| ROI و هدف پردازش | `Rois[]`، `Rois[].Points`، `Rois[].ProcessingMode`، `Rois[].Processing[]` و `RoiEnabled` | بدون ROI هیچ inferenceای انجام نمی‌شود. ROIهای یک دوربین موازی‌اند؛ هر ROI می‌تواند صفر، یک یا چند آیتم Plate/Face/Palm با مدل و ورودی مستقل داشته باشد. در `Sequential` taskهای همان ROI زنجیره می‌شوند و در `Parallel` مستقل اجرا می‌شوند. |

## تشخیص رنگ از کادر کامل خودرو

با عبور امتیاز کادر پلاک از `Options.Confidence`، اگر `VehicleColor.Enabled` فعال باشد، رنگ مستقل از معتبر بودن متن و موفقیت OCR محاسبه می‌شود. رنگ شرط پذیرش پلاک نیست و هیچ حداقل امتیاز یا فاصلهٔ دو رنگ برتر ندارد؛ بالاترین خروجی معتبر مدل همراه امتیازش ثبت می‌شود. خطای اجرای OCR نیز کادر را برای تحلیل تکمیلی حفظ می‌کند.

روی همان فریم رنگی اصلی، مدل `VehicleDetectorModelFile` خودروی متناظر را پیدا می‌کند. پیش‌فرض YOLOX-Nano است. کلاس‌های car، bus و truck در نظر گرفته می‌شوند. مرکز پلاک باید داخل خودرو و حداقل ۹۰٪ کادر پلاک داخل آن باشد. کوچک‌ترین کادر مناسب انتخاب می‌شود؛ کادرهای مشابه و مبهم یا نبود خودرو نتیجهٔ `Unknown` با علت `VehicleNotFoundOrAmbiguous` دارند. هیچ نوار تخمینی بالای پلاک یا کل صحنه‌ای جایگزین تصویر خودرو نمی‌شود. خودروی ناقص در لبهٔ تصویر فقط با پیکسل‌های موجود ارزیابی می‌شود.

مدل رنگ پیش‌فرض Intel OMZ 0039 است؛ ورودی ۷۲×۷۲ BGR با مقادیر ۰ تا ۲۵۵ و هفت رنگ White، SilverGray، Yellow، Red، Green، Blue و Black دارد. درستی رنگ روی همهٔ شرایط نور و زوایای خودرو تضمین نشده است. مدل تشخیص خودرو ورودی BGR با مقادیر ۰ تا ۲۵۵ می‌گیرد. تصویر با حفظ نسبت ابعاد در گوشهٔ بالا و چپ قرار می‌گیرد و باقی ورودی با مقدار ۱۱۴ پُر می‌شود. ابعاد ورودی YOLOX-Nano برابر ۴۱۶×۴۱۶ و برای YOLOX-S و YOLOX-M برابر ۶۴۰×۶۴۰ است. [منبع، SHA-256 و مجوز وزن‌های تشخیص خودرو](../HshDetectionEngin/Models/VehicleDetection/NOTICE.txt)

مدل‌های نصب‌شده برای مقایسه:

| نام منطقی قابل انتخاب | ورودی (عرض×ارتفاع) | رنگ‌ها | حجم بسته |
| --- | --- | --- | --- |
| vehicle-attributes-recognition-barrier-0039.onnx | 72×72، BGR، مقیاس خام | 7 | حدود 2.5 MB |
| vehicle-attributes-recognition-barrier-0042.onnx | 72×72، BGR، مقیاس خام | 7 | حدود 44.7 MB |
| PP-LCNet_x1_0_vehicle_attribute.onnx | 256×192، RGB، نرمال‌سازی ImageNet | 10 | حدود 6.9 MB |

مدل 0042 از وزن رسمی Intel پس از تطبیق checksum منبع تبدیل شده است. مدل PP-LCNet از فایل inference رسمی PaddleClas، با Paddle2ONNX به ONNX تبدیل و batch آن روی ۱ ثابت شده است؛ نصب Paddle در runtime برنامه لازم نیست. خروجی اولی softmax هفت رنگ و خروجی دومی sigmoid مستقل ۱۹ ویژگی است؛ در PP-LCNet فقط ۱۰ رنگ اول مصرف می‌شوند: زرد، نارنجی، سبز، نقره‌ای/خاکستری، قرمز، آبی، سفید، طلایی، قهوه‌ای، مشکی. ۹ خروجی نوع خودرو در امتیاز رنگ دخالت ندارند. همهٔ مدل‌ها بدون حداقل امتیاز رنگ، با argmax کار می‌کنند. امتیازهای مدل‌های مختلف کالیبراسیون مشترک ندارند؛ امتیاز بالاتر به‌تنهایی دلیل دقیق‌تر بودن مدل نیست.

برای مقایسهٔ منصفانه، مدل رنگ را در تنظیمات همان پردازش عوض کنید و فایل ویدئو یا تصاویر یکسان، مدل تشخیص خودرو، Median و نرخ پردازش یکسان را نگه دارید. صرفاً مدل انتخاب‌شده در هر task بارگذاری و اجرا می‌شود؛ اضافه‌شدن فایل مدل‌ها باعث اجرای هم‌زمان هر سه یا افزایش sessionهای آن task نمی‌شود. انتخاب پیش‌فرض 0039 حفظ شده است. منبع، مجوز، SHA و گزارش تطبیق عددی هر مدل در پوشهٔ `HshDetectionEngin/Models/VehicleColor` قرار دارد؛ بررسی عددی تبدیل، ارزیابی دقت با برچسب واقعی رنگ نیست.

در Windows: تنظیمات دوربین ← ROI ← پردازش Plate ← تنظیمات رنگ خودرو. در وب: همان پردازش ← زبانهٔ رنگ خودرو. هر دو از catalog یکسان با قابلیت‌های `VehicleColor` و `VehicleDetection` استفاده می‌کنند. تنظیمات preprocessing مخصوص مدل از manifest خوانده می‌شود و در متن رابط نمایش داده نمی‌شود؛ رابط نام محلی‌شدهٔ مدل و کنترل‌های قابل تنظیم را نشان می‌دهد.

| تنظیم در VehicleColor | پیش‌فرض | کاربرد |
| --- | --- | --- |
| Enabled / DrawSampleRegion | true / true | فعال‌سازی و نمایش کادر واقعی خودرو در فریم تحلیل‌شده |
| ModelFile | vehicle-attributes-recognition-barrier-0039.onnx | مدل رنگ انتخابی |
| VehicleDetectorModelFile | yolox_nano.onnx | مدل پیدا کردن خودرو |
| VehicleDetectionConfidence | 0.30 | حداقل امتیاز کادر **خودرو**؛ آستانهٔ رنگ نیست |
| VehicleNmsIoU | 0.45 | حذف کادرهای تکراری خودرو |
| MaxFps | 2 | سقف اجرای مکمل رنگ برای هر task/ROI؛ محدودهٔ ۱ تا ۱۰ |
| MedianFilterEnabled | true | Median ۳×۳ روی کپی برش خودرو پیش از resize |
| TrackTimeoutMs | 3000 | انقضای cache پس از آخرین مشاهدهٔ Track |

تشخیص خودرو در هر نوبت مجاز فقط یک‌بار برای همهٔ پلاک‌های آن task اجرا می‌شود؛ رنگ خودروهای مشترک نیز در همان نوبت تکرار نمی‌شود. بین نوبت‌ها نتیجهٔ آخر همان Track با `VehicleColorCached=true` استفاده می‌شود؛ Track جدید در فاصلهٔ محدودیت نرخ، `Pending/RateLimited` می‌گیرد تا نوبت بعدی. نتیجه در طول ردیابی به‌روزرسانی می‌شود و Unknown اولین مشاهده دائمی نیست. کادر cacheشده روی فریم بعدی رسم نمی‌شود. cache حداکثر ۴۰۹۶ Track دارد و هیچ Mat یا فریم دوربین را نگه نمی‌دارد. sessionهای مکمل روی CPU و با یک thread اجرا می‌شوند؛ زمانشان به زمان پردازش همان فریم افزوده می‌شود. مسیر دریافت مستقیم FFmpeg و مالکیت newest-frame تغییر نکرده است.

مدل رنگ جدید باید package هم‌نام `.hshmodel` و manifest `.color.json` در `Models/VehicleColor` داشته باشد. قرارداد نسخهٔ ۱: ورودی float NCHW ثابت با batch=1؛ `inputName`، `outputName`، `inputWidth`، `inputHeight`، ترتیب RGB/BGR، `scale`، `mean`، `std`، `labels`، `outputOffset` و `outputKind` از نوع Probabilities، Logits یا IndependentProbabilities. فرمول ورودی `(pixel*scale-mean[channel])/std[channel]` است. crop با resize مستقیم به ابعاد قرارداد می‌رود. خروجی باید بردار رنگ در batch اول باشد؛ offset برای بردار رنگ در خروجی مشترک چند ویژگی است. Logits یک‌بار softmax می‌شود و Probabilities دوباره softmax نمی‌شود. IndependentProbabilities امتیاز sigmoid خام هر رنگ را بدون جمع‌زدن به یک یا softmax مجدد حفظ می‌کند. قرارداد ناسازگار صریحاً خطا می‌دهد. آشکارساز خودرو گونه‌های Nano، S و M از YOLOX را می‌پذیرد. افزودن آشکارساز با معماری دیگر به adapter متناسب با آن نیاز دارد.

فیلدهای قدیمی هندسهٔ بالای پلاک، ModelConfidence، ModelMinimumMargin، MinimumRegionCoverage و فیلدهای رأی‌گیری فقط برای سازگاری JSON باقی مانده‌اند و اثری ندارند. کنترل رد White بر اساس روشنایی حذف شده است. نبود یا خرابی مدل فقط مکمل رنگ را Failed می‌کند و pipeline پلاک را متوقف نمی‌کند. تاریخچهٔ قبلی بازنویسی نمی‌شود؛ رنگ همراه نتیجهٔ همان مشاهده و در مسیر TrackAndQueue همراه snapshot آن حمل می‌شود. ایجاد رویداد جداگانه یا به‌روزرسانی پسینی رکورد قبلی برای تغییر رنگ انجام نمی‌شود. برای دوربین IR رنگ را غیرفعال کنید.

metadata شامل VehicleColor، VehicleColorStatus، VehicleColorScore، VehicleColorModel، VehicleColorMethod=`DetectedWholeVehicle`، VehicleColorVehicleDetectorModel، VehicleDetectionScore، VehicleColorFilter، VehicleColorSamples، VehicleColorAttempts، VehicleColorReason، VehicleColorSampleBounds، VehicleColorDisplayBounds، VehicleColorSampledAt و VehicleColorCached است. سرویس همین اطلاعات را در `components.plate.vehicleColor` منتشر می‌کند و وب رنگ و امتیازش را در جزئیات رخداد نمایش می‌دهد.

## جهت حرکت مشترک پردازش‌ها

هر `CameraProcessingSettings` دارای `MotionDirection` است. این بخش در coordinator مشترک اجرا می‌شود و برای Plate، Face، Palm و هر ماژول دیگری که `AnalysisDetection.TrackId` پایدار تولید کند قابل استفاده است. شناسه‌ها بین دوربین‌ها، ROIها، taskها و نوع تشخیص مخلوط نمی‌شوند. مدل جدید یا تصویر اضافی برای این قابلیت ذخیره نمی‌شود.

در Windows، پردازش موردنظر را در ROI انتخاب کنید و دکمهٔ **تنظیمات جهت حرکت / Motion settings** را بزنید. این بخش هم در روش مستقیم و هم در روش ردیابی و بافر فعال است و وابسته به انتخاب تشخیص مقصد نیست.

| فیلد | پیش‌فرض | کاربرد |
| --- | --- | --- |
| `Enabled` | `true` | محاسبهٔ جهت برای خروجی‌های دارای TrackId |
| `WindowMs` | `600` | بازهٔ جابه‌جایی مرکز کادر؛ در FPS پایین، آخرین مشاهدهٔ پیش از شروع بازه نیز نگه داشته می‌شود |
| `MinimumObservations` | `3` | حداقل مشاهدات واقعی همان Track از شروع آن |
| `MinimumObservationMs` | `200` | حداقل زمان لازم برای محاسبهٔ جهت |
| `MinimumDisplacementPixels` | `3` | جابه‌جایی کمتر از این مقدار در مختصات تصویر ورودی ROI، ثابت محسوب می‌شود؛ حاشیهٔ تحمل اطراف خط نیز همین مقدار است |
| `TrackTimeoutMs` | `2000` | فاصلهٔ بیش از این مقدار میان مشاهدات، تاریخچهٔ حرکت را پاک می‌کند؛ باید از WindowMs بزرگ‌تر باشد |
| `LineEnabled` | `false` | محاسبهٔ ورود/خروج از خط محدود به دو سرخط |
| `LineStartX/Y`، `LineEndX/Y` | `(0.1,0.5)` تا `(0.9,0.5)` | مختصات صفر تا یک، نسبت به مستطیل ورودی ROI؛ دو سرخط باید متفاوت باشند |
| `PositiveCrossingIsEntry` | `true` | عبور از سمت منفی به مثبت خط، ورود است؛ سمت مثبت با علامت ضرب خارجی بردار start→end و start→point تعیین می‌شود. برای خط پیش‌فرض، عبور از بالا به پایین ورود است؛ خاموش‌کردن گزینه، ورود/خروج را برعکس می‌کند |

metadata خروجی شامل `MotionState` (`Unknown`، `Stationary` یا `Moving`)، `MotionDirection`، `MotionDx`، `MotionDy` و `MotionAngleDegrees` است. کد جهت: **۰ ثابت، ۱ راست، ۲ پایین‌راست، ۳ پایین، ۴ پایین‌چپ، ۵ چپ، ۶ بالا‌چپ، ۷ بالا، ۸ بالا‌راست**. در تصویر X به راست و Y به پایین افزایش می‌یابد. زاویهٔ حرکت با مبدا راست، در جهت ساعت و بر حسب درجه است؛ برای ثابت یا نامشخص، زاویه null است. برای جسم ثابت Dx و Dy دقیقاً صفر هستند. بدون TrackId یا پیش از جمع‌شدن مشاهدات کافی، جهت null است؛ «نامشخص» به معنی «ثابت» نیست.

وقتی خط فعال است، `LineCrossing` (`None`، `Entry`، `Exit`)، `LineCrossingAtUtc` و `LineCrossingCount` نیز ضمیمه می‌شوند. آخرین عبور معتبر تا عبور بعدی یا پایان Track حفظ می‌شود؛ حضور همان مقدار در چند خروجی، رویداد عبور جدید نیست. حاشیهٔ تحمل مانع شمارش لرزش روی خط می‌شود. خط فیروزه‌ای و پیکان زرد حرکت روی preview دیده می‌شوند؛ `Dir: 0` ثابت و `Dir: ?` نامشخص است.

در حالت بافر، metadata جهتِ **زمان نمونه‌برداری** همراه نمونه به موتور تکمیل تشخیص می‌رود؛ تکمیل OCR زودهنگام ممکن است قبل از معلوم‌شدن جهت رخ دهد. جهت روی preview با مشاهدات بعدی به‌روز می‌شود، اما تغییر جهت یا عبور بعدی، رویداد تشخیص تکمیل‌شده را دوباره منتشر نمی‌کند. این قابلیت جهت حرکت در تصویر را نشان می‌دهد و جهت فیزیکی جهان، سرعت واقعی یا ارتباط چهره و پلاک را تعیین نمی‌کند. توقف دوربین، reconnect، تغییر اندازهٔ ورودی یا انقضای Track، سابقهٔ جهت را پاک می‌کند. اگر MotionGate یا سقف FPS مانع پردازش فریم شوند، مشاهدهٔ جدیدی برای به‌روزرسانی جهت وجود ندارد.

## طرح تنظیمات Tracking و بافر تکمیل تشخیص

در برنامهٔ ویندوز، در تب پردازش‌ها، بخش تنظیمات پردازش و Camera recognitions یک تعریف تشخیص بسازید. سپس در وظایف ROI برای وظیفهٔ چهره یا پلاک، روش Tracking and camera buffer و یک مقصد هم‌نوع را انتخاب کنید. در رابط وب، گزینهٔ OCR تکمیلی برای پردازش مستقیم در تنظیمات وظیفهٔ پلاک و برای مقصدهای صف‌دار در تب پردازش‌های همان دوربین قابل تغییر است. [معماری پردازش](ARCHITECTURE.md)

انتخاب مسیر در سطح task با `Rois[].Processing[].ExecutionMode` انجام می‌شود: `Inline` برای رفتار مستقیم و `TrackAndQueue` برای localization/tracking و تکمیل ناهمزمان. نبودن این فیلد در فایل قدیمی معادل `Inline` است. `Rois[].ProcessingMode` همچنان فقط `Sequential/Parallel` است و تغییر معنا نمی‌دهد. `TrackAndQueue` فعلاً فقط برای Face و Plate قابل انتخاب است؛ task وابسته به خروجی recognition مرحلهٔ قبل باید Inline بماند.

تعریف‌های تکمیل تشخیص در `CameraSettings.RecognitionDefinitions[]` ذخیره می‌شوند. در تب پردازش‌های دوربین می‌توان این تعریف‌ها را ایجاد، ویرایش، فعال یا حذف کرد.

| فیلد تعریف تشخیص | معنا |
| --- | --- |
| `Id`، `Name`، `Enabled` | شناسهٔ پایدار، نام نمایشی و فعال‌بودن تعریف |
| `Kind` | نوع نمونهٔ قابل قبول، فعلاً Face یا Plate |
| `Revision` | نسخهٔ تعریف؛ از ۱ شروع می‌شود و در ویرایش UI افزایش می‌یابد |
| `ModelFile` | نام منطقی مدل SFace یا OCR؛ فقط package معتبر بارگذاری می‌شود |
| `Confidence` | برای Face، حداقل شباهت هویت نام‌دار. برای Plate، آستانهٔ OCR با قواعد گزینهٔ تکمیلی و قالب تعریف‌شده برای الفبای مدل |
| `SupplementaryOcr` | گزینهٔ OCR تکمیلی همان مقصد پلاک. مقدار پیش‌فرض `true` |
| `UnknownMatchThreshold` | آستانهٔ تطبیق با اشخاص ناشناس Face؛ برای Plate مصرف نمی‌شود |
| `Threads` | تعداد threadهای IntraOp recognizer؛ مستقل از detector ROI |

هر task دارای `ExecutionMode=TrackAndQueue` با `RecognitionDefinitionId` به یک تعریف فعال هم‌نوع در همان دوربین اشاره می‌کند. چند task/ROI می‌توانند یک مقصد مشترک داشته باشند؛ چند تعریف هم‌نوع نیز مجازند، اما task دقیقاً یک مقصد انتخاب می‌کند. مدل localization و confidence کادر در Options پردازش ROI می‌مانند؛ مدل/thresholdهای تکمیل از تعریف عمومی خوانده می‌شوند. در Inline تنظیمات قبلی همان task مصرف می‌شوند. حذف/غیرفعال‌کردن تعریف مورد استفادهٔ task فعال تا اصلاح ارجاع‌ها رد می‌شود.

تنظیمات بافر در `CameraSettings.TrackingCompletion` قرار می‌گیرند. `MaxMemoryBytes` بودجهٔ کل بافر دوربین است و `SampleTypes[]` برای هر `Kind` دقیقاً یک تنظیم ظرفیت/حافظه/زمان‌بندی دارد. سهم‌های نوع‌ها مستقل‌اند و مجموع `SampleTypes[].MaxMemoryBytes` نباید از بودجهٔ کل عبور کند. فیلدهای هر آیتم `SampleTypes[]`:

| فیلد | معنا |
| --- | --- |
| `Kind` | Face یا Plate؛ هر نوع فقط یک ردیف تنظیمات در دوربین دارد |
| `Capacity` | حداکثر تعداد نمونه‌های منتظر همان نوع؛ مثبت و محدود، بدون قرض‌گرفتن از نوع دیگر |
| `MaxMemoryBytes` | سقف حافظهٔ همان نوع، شامل نمونهٔ در حال پردازش و سهم فریم‌های مشترک |
| `MaxSampleAgeMs` | حداکثر عمر نمونه از زمان مشاهده تا اجرا/انتشار؛ مثبت |
| `MinTrackObservations` | حداقل مشاهدات برای enqueue یک track؛ حداقل ۱ |
| `MinEnqueueIntervalMs` | فاصلهٔ حداقل تولید نمونه برای همان track |
| `RetryDelayMs` | فاصلهٔ حداقل تلاش مجدد روی نمونهٔ تازه |
| `MaxAttemptsPerTrack` | سقف تلاش completion برای track، شامل نخستین تلاش؛ مثبت |
| `RefreshIntervalMs` | فاصلهٔ ارزیابی مجدد track تکمیل‌شده؛ صفر یعنی بدون refresh تا پایان track |

چند تعریف تشخیص هم‌نوع همگی از سهم همان نوع استفاده می‌کنند؛ افزودن تعریف جدید ظرفیت را زیاد نمی‌کند. ظرفیت فقط pending است و in-flight جدا نمایش داده می‌شود؛ حافظهٔ in-flight نیز در سهم همان نوع حساب می‌شود. پرشدن Face فقط replacement/eviction در Face ایجاد می‌کند و Plate را حذف نمی‌کند. در UI تنظیمات و وضعیت هر نوع جدا نمایش داده می‌شوند.

نسخهٔ Windows برای هر دوربین دقیقاً یک Completion Worker دارد؛ بین نوع‌ها round-robin و داخل هر نوع صف با جایگزینی بدون تغییر نوبت اجرا می‌شود. تعداد worker تنظیم‌پذیر نیست. پیش‌فرض‌ها: Face برابر ۳۲ و Plate برابر ۶۴ نمونهٔ منتظر، برای هر نوع ۱۲۸ MiB حافظه، TTL برابر ۵۰۰۰ms، حداقل یک مشاهده، فاصلهٔ enqueue برابر ۲۵۰ms، retry برابر ۵۰۰ms، سقف ۵ تلاش و refresh صفر. بودجهٔ کل پیش‌فرض ۲۵۶ MiB است و UI پس از ویرایش سهم‌ها آن را برابر مجموع سهم‌های حافظه تنظیم می‌کند. این‌ها پیش‌فرض اجرایی‌اند، نه نتیجهٔ benchmark دوربین واقعی. cache و bookkeeping trackهای بدون مشاهده پس از حداقل ۶۰ ثانیه یا دو برابر TTL پاک می‌شوند و تعداد کلیدها نیز محدود است؛ track فعال با هر مشاهده تازه می‌ماند.

آستانهٔ کادر از Options وظیفهٔ ROI و آستانه‌های OCR، شناسایی چهره و تطبیق ناشناس از تعریف تشخیص مقصد خوانده می‌شوند. TrackAndQueue پلاک به تعریف دارای OCR مستقل و Face به تعریف دارای مدل شناسایی معتبر نیاز دارد. مقصد ناموجود یا غیرفعال، نوع ناسازگار یا نبود سهم بافر برای نوع فعال پیش از شروع خطا می‌دهد. ویرایش دوربین با توقف و ساخت دوبارهٔ پردازش، cache و کارهای نسخهٔ قدیمی را لغو می‌کند. در Windows، دکمهٔ «وضعیت بافر نمونه‌ها» روی کارت دوربین جزئیات نوع‌ها و نمونه‌های منتظر یا در حال پردازش را نشان می‌دهد.

## چهار سطح cooldown تاریخچه و تحویل

این فیلد در چهار محل مستقل وجود دارد و هر محل policy خودش را کنترل می‌کند:

- در `Cameras[].Rois[].Processing[].Options` برای هر آیتم Plate یا Face، `EventCooldownSeconds` cooldown ثبت canonical در تاریخچه است. وقتی هیچ تریگری برای تشخیص match نشده باشد، runtime برای کلید همان دوربین، ROI و مقدار تشخیص (`plate`، `face` یا هر دو) در جدول indexed تاریخچه جست‌وجو می‌کند؛ رکورد تکراری در این بازه اصلاً در `DetectionEvents` ثبت نمی‌شود. مقدار `0` یعنی بدون محدودیت.
- در `ClientSubscription.CooldownSeconds` cooldown فقط برای replay/live همان اتصال
  کلاینت اعمال می‌شود و روی پنل عمومی، گرید تاریخچه، database مشترک یا triggerها
  اثر ندارد. برای تحویل کلاینت، `includeFace`، `includePlate` و `includePalm`
  هم‌سطح هستند و `includePalm` باید در subscription کلاینت نیز ارسال شود.
- در `ServiceSettingsDocument.HistorySubscription.Profiles[]` سناریوهای ثبت داخلی
  برنامه تعیین می‌شوند. هر profile می‌تواند `mode`، `cameraIds`، `roiIds`،
  requiredهای Face/Plate/Palm، `includeFace`، `includePlate`، `includePalm`،
  unknown policy، `includeArtifacts`، `windowMs` و `cooldownSeconds` داشته باشد.
  دوربینی که در هیچ profileای scope نشده باشد، همهٔ تشخیص‌های معتبر پردازش‌شده‌اش
  را ثبت می‌کند. این policy پنل نمای کلی و تاریخچهٔ عمومی را فیلتر نمی‌کند.
- در برنامهٔ مستقل Windows همین تنظیمات در `desktop-automation.json` و
  `HistorySubscription.Profiles[]` ذخیره می‌شوند. تب `Application subscription`
  امکان انتخاب چند دوربین واقعی و ROI، تعیین محور (`Mode`)، requiredهای
  `Face/Plate/Palm`، `IncludeFace`/`IncludePlate`/`IncludePalm`، unknown policy،
  artifact، `WindowMs` و cooldown را می‌دهد. این profile فیلتر query نیست؛ policy
  ساخت رکورد نهایی Windows است. برای profile ترکیبی، مثلاً محور Plate با
  `FaceRequired=true` و `PlateRequired=true`، componentها تا `WindowMs` در staging
  می‌مانند و فقط association نهایی `PlateFace` در `desktop-events.json`، پنل تشخیص
  و تاریخچه دیده می‌شود. دوربین خارج از scope همهٔ تشخیص‌های معتبر خودش را ثبت می‌کند.
- `TriggerDefinition` مسیر مستقل ارسال به کلاینت است. اگر trigger match شود،
  رخداد با context کامل تشخیص‌های موجود، شامل Plate، Face و Palm، ساخته و به
  action/کلاینت تحویل می‌شود؛ subscription داخلی نمی‌تواند این payload را ناقص کند
  و `includePalm` باید در هر مسیر تحویل کلاینت نیز صریحاً پشتیبانی شود.
- در `TriggerDefinition.CooldownSeconds` cooldown اجرای همان تریگر است. هنگام ارزیابی هر تریگر، runtime در `TriggerHistory` جست‌وجو می‌کند و فقط اگر برای همان `triggerId` و همان کلید هویتی در بازهٔ cooldown رکورد موفق قبلی وجود نداشته باشد، تریگر را match و ثبت می‌کند. اگر فقط تریگرهای موجود suppressed باشند، رخداد تکراری جدید ساخته نمی‌شود.

کلیدهای trigger بر اساس سناریو ساخته می‌شوند: `PlateRecognition` فقط دوربین، ROI و پلاک را در نظر می‌گیرد؛ `FaceRecognition` فقط دوربین، ROI و هویت چهره را؛ و `PlateFaceMatch` یا `PlateFaceAssociation` هر دو مقدار پلاک و چهره را لازم دارد. برای cooldown پردازش و client نیز کلید canonical شامل دوربین، ROI و componentهای موجود است؛ بنابراین plate-only، face-only و plate+face مستقل‌اند و cooldown تریگرهای دیگر با هم تداخل ندارند.

## مقادیر پیش‌فرض مهم

| تنظیم | مقدار |
| --- | --- |
| Plate model / input | `best.onnx` / `416` |
| Plate confidence / NMS / max FPS | `0.35` / `0.45` / `8` |
| OCR مستقل پلاک در حالت مستقیم | `CharacterRecognitionEnabled=false`، مدل `ocr_crnn.onnx`، آستانهٔ نویسه `CharacterConfidence=0.35` و سقف `CharacterMaxFps=4` برای هر مسیر |
| OCR تکمیلی پلاک | `SupplementaryOcr=true` در وظیفهٔ مستقیم و در تعریف تشخیص مقصد صف |
| Face model / input | `face_yunet_2023mar.onnx` / `640` |
| Face confidence / record threshold | `0.80` / `0.80` |
| Face preprocessing | `None` |
| Face recognition / unknown threshold | `0.40` / `0.35` |
| Face match IoU / max misses | `0.25` / `10` |
| Plate / Face history event cooldown | `60` / `60` ثانیه برای هر processing item |
| Client delivery subscription cooldown | `0` ثانیه |
| Motion FPS / threshold / changed percent | `8` / `20` / `0.7` |
| Motion hold / ROI scale | `1200` ms / `85%` |
| Active / idle detection FPS | `8` / `0` |
| دریافت RTSP | FFmpeg مستقیم، یک thread decoder، فقط جدیدترین فریم در Windows و سرویس |

مقادیر بالا default کد یا migration هستند و معمولاً هنگام ساخت تنظیمات جدید یا نبودن مقدار معتبر اعمال می‌شوند. دریافت RTSP در هر دو میزبان یک مسیر ثابت FFmpeg با newest-frame است. در schema فعلی مقدار `ProcessingSchemaVersion` برابر `3` است و آیتم‌های مؤثر باید در `Cameras[].Rois[].Processing[]` قرار داشته باشند؛ `Cameras[].Processing` فقط فهرست legacy است و برای فایل جدید باید خالی باشد. تنظیمات قدیمیِ flat مربوط به هر آیتم هنگام Load به `Options` typed مهاجرت می‌کنند.

اگر `Rois[].ProcessingMode` در فایل قدیمی وجود نداشته باشد، مقدار آن هنگام Load برابر `Sequential` می‌شود تا رفتار زنجیره‌ای قبلی حفظ شود. تغییر حالت در UI پس از Save در فایل تنظیمات ذخیره می‌شود و برای اعمال روی runtime به reload معمول تنظیمات نیاز دارد.

`FaceInputSize` برای YuNetهای فعلی از metadata مدل به `640` محدود می‌شود؛ فرم ویندوزی و UI وب همین مقدار را از catalog مشترک می‌گیرند. `FacePreprocessing` برای تشخیص YuNet است و SFace پس از تشخیص، crop را با پنج landmark به `112×112` هم‌تراز می‌کند و آماده‌سازی ورودی خودش را انجام می‌دهد. با فعال‌بودن recognition مقدار `None` توصیه می‌شود؛ `Advanced` با grayscale و equalization ممکن است embedding را تغییر دهد. در تب `Processing`، لیبل‌های Plate و Face شامل `Model`، `Input size`، `Preprocessing`، `Confidence`، `Max processing FPS` و `Threads (ONNX Runtime IntraOpNumThreads)` هستند. کنترل‌های `Threads` در بخش تشخیص Plate و tracking/recording Face برای آیتم انتخاب‌شده به‌صورت دوطرفه sync می‌شوند و مقدار همان آیتم را ویرایش می‌کنند. دریافت در Windows و سرویس همیشه newest-frame است. فیلدهای Face در سطح `CameraSettings` فقط template پیش‌فرض برای ساخت processing item جدید هستند؛ Save تنظیمات آیتم را به camera default برنمی‌گرداند و تغییر camera default آیتم‌های موجود را overwrite نمی‌کند.

نرخ واقعی Face برابر کمینهٔ نرخ فعال/idle دوربین و `MaxFps` همان آیتم داخل
`Cameras[].Rois[].Processing[]` است. برای افزایش سرعت، فقط `FaceMaxFps` عمومی
را تغییر ندهید؛ `ActiveDetectionFps` دوربین و `MaxFps` آیتم Face باید هر دو به
مقدار هدف برسند. `IdleDetectionFps = 0` در حالت بدون حرکت inference را متوقف
می‌کند. شناسایی SFace برای هر چهرهٔ پذیرفته‌شده در هر اجرای Face انجام می‌شود؛
`EventCooldownSeconds` فقط ثبت/ارسال history را محدود می‌کند و جایگزین کاهش نرخ
inference نیست. برای رسیدن به near-real-time با فشار کنترل‌شده، ابتدا مدل
`face_yunet_2023mar_int8`، نرخ 8 FPS، `Threads = 1`، Motion Gate فعال و
دریافت newest-frame ثابت را در نظر بگیرید؛ سپس فقط در صورت وجود ظرفیت CPU نرخ 10 FPS یا
`Threads = 2` را آزمایش کنید. پروفایل High performance با 15 FPS و 4 thread
برای چند دوربین پرمصرف است و نباید انتخاب پیش‌فرض تلقی شود.

### پروفایل‌های کارایی در تنظیمات دوربین

> نکتهٔ به‌روز: `InputSize` در UI از catalog مدل انتخاب می‌شود و مقدار دلخواه پذیرفته نمی‌شود. مدل‌های YuNet فعلی (`face_yunet_2023mar` و `int8`) ورودی `640×640` دارند و مقدار پیش‌فرض Face نیز `640` است؛ runtime اندازهٔ واقعی مدل را از metadata بررسی می‌کند.

دکمهٔ `Restore Defaults` در فرم تنظیمات دوربین سه پروفایل دارد:

- `Weak / virtual 6-core`: برای سیستم‌های مجازی یا ضعیف؛ مدل‌های INT8 برای Plate و Face، یک thread، حدود ۵ FPS و `TopK` پایین‌تر برای Face. برای قطع‌نشدن تشخیص روی تصویر کم‌تحرک، idle inference نیز با ۲ FPS فعال می‌ماند. نام مدل‌های فعلی `best_416_int8_qdq_experimental.onnx` و `face_yunet_2023mar_int8.onnx` هستند؛ اگر در بستهٔ نصب موجود نباشند، مدل موجود انتخاب می‌شود.
- `Balanced / normal system`: حالت پیشنهادی عمومی؛ دو thread و حدود ۸ FPS، با مصرف متعادل CPU.
- `High performance / realtime`: برای CPU قوی؛ ۴ thread، حدود ۱۵ FPS، ورودی Face بزرگ‌تر و `TopK` بالاتر.

پروفایل انتخاب‌شده روی تنظیمات عمومی دوربین و تمام processing itemهای ROI اعمال می‌شود؛ thresholdهای تشخیص و شناسایی عمداً تغییر نمی‌کنند. بعد از انتخاب پروفایل باید روی `Save` کلیک شود. دریافت در هر سه پروفایل فقط جدیدترین فریم را نگه می‌دارد.

### قرارداد ترسیم خروجی پردازش

وقتی `DrawBoxes` روشن باشد، خروجی هر `AnalysisDetection` روی تصویر preview رسم می‌شود. کادر سبز یعنی detection معتبر/پذیرفته‌شده و کادر قرمز یعنی confidence در بازهٔ حداکثر ۱۰٪ پایین‌تر از آستانهٔ نمایش است؛ confidenceهای ضعیف‌تر اصلاً منتشر نمی‌شوند. مدت ماندگاری آخرین Overlay از `DetectionOverlayHoldMs` خوانده می‌شود. برای جلوگیری از انباشته‌شدن کادرها، در هر لحظه فقط آخرین کادر هر `AnalysisKind` نگه‌داری می‌شود؛ بنابراین یک تشخیص Face جدید، کادر Face قبلی را جایگزین می‌کند، اما Overlay مربوط به Plate زمان مستقل خود را دارد. وقتی `DrawBoxes` خاموش باشد، هیچ‌یک از این ترسیم‌ها روی تصویر انجام نمی‌شود. هر processing module باید در metadata نتیجه، `OverlayThreshold` را به‌عنوان آستانهٔ نمایش قرار دهد؛ در صورت وجود `Accepted`، این وضعیت بر مقایسهٔ عددی اولویت دارد. کلید قدیمی `Threshold` نیز برای سازگاری پشتیبانی می‌شود. کاندید قرمز فقط برای بازخورد تصویری است و نباید وارد tracking، recognition یا history شود. بنابراین پردازش‌های آینده با همین قرارداد، بدون منطق رنگ‌بندی اختصاصی در UI، به‌صورت یکسان سبز/قرمز نمایش داده می‌شوند.

## رفتار UI مرتبط با دوربین و ROI

این بخش دربارهٔ فرم‌ها و کنترل‌های WinForms است و عبارت‌هایی مانند
`CameraManagerForm`، `DockStyle`، دکمهٔ `Delete` روی tile و `Thumbnails` را فقط
برای همان برنامه توضیح می‌دهد. برای بازسازی UI وب، ملاک
[WEB-UI-RECONSTRUCTION-SPEC.md](WEB-UI-RECONSTRUCTION-SPEC.md) است؛ وب routeها،
پنل تشخیص crop+متن، پنل runtime داشبورد و `CameraFocusWorkspace` خود را دارد.

- نوار بالایی شامل دکمه‌های آیکونی `Cameras`، `Save`، `Face database`، `Start All`، `Stop All` و `Thumbnails` است؛ متن عملکرد آن‌ها در Tooltip قرار دارد و `Thumbnails` فقط در نمای بزرگ دوربین نمایش داده می‌شود. دکمهٔ `Cameras` فرم جداگانهٔ مدیریت دوربین‌ها را باز می‌کند؛ در این فرم دکمهٔ `Add camera` و جدول ستون‌های نام، source، status، FPS و کنترل‌های Start/Stop، Edit و Delete قرار دارند.
- نمای چنددوربینه بر اساس تعداد دوربین‌ها شبکهٔ ۱، ۲، ۳ یا ۴ ستونه می‌سازد. بالای هر tile نوار وضعیت و دکمه‌های `Start/Stop`، `Edit` و `Delete` قرار دارد و عملیات دوربین را بدون بازکردن جدول ممکن می‌کند. کلیک روی tile، تصویر یا نوار وضعیت، دوربین را انتخاب می‌کند و دوبارکلیک روی tile، تصویر یا نوار وضعیت نمای دوربین را بزرگ می‌کند. عنوان نمای بزرگ نام دوربین و راهنمای دوبارکلیک برای برگشت را نشان می‌دهد.
- چیدمان اصلی دو ستون دارد: preview در سمت چپ و ستون ثابت ۳۹۰ پیکسلی در سمت راست. `Detected events` در ستون راست قرار دارد و هر رخداد را با crop تصویر و مشخصات متنی نمایش می‌دهد؛ پنل وضعیت تکراری دوربین‌ها از این ناحیه حذف شده است. در نمای بزرگ، پنل ROI کامل در ردیف زیر آن باز می‌شود و روی تصویر overlay نمی‌شود.
- پنل ROI پنج عمل اصلی دارد: افزودن ROI، ویرایش نقاط، تغییر نام، حذف و پاک‌کردن همه. دکمه‌ها در یک نوار افقی با `DockStyle.Left` قرار دارند و هرکدام اندازهٔ `30×27`، فونت `Segoe UI` با اندازهٔ 7.5 و حالت Bold و آیکونِ وسط‌چین‌شده از طریق `Button.Image` دارند؛ این استایل با دکمه‌های کارت دوربین یکسان است. نمای ذره‌بین فقط تصویر دوربین را بزرگ می‌کند و خودکار وارد حالت edit نمی‌شود؛ ابزارهای `ویرایش`، `ROI جدید` و `حذف` حالت جدا دارند و برای هر حالت `ذخیره` و `لغو` نمایش داده می‌شود. مختصات به بازهٔ نرمال `0..1` clamp می‌شوند و پایان ویرایش حداقل سه نقطه می‌خواهد.
- تب `Processing` درختی است: ROIها نمایش داده می‌شوند و زیر هرکدام می‌توان صفر، یک یا چند آیتم Plate/Face/Palm اضافه کرد. انتخاب ROI خواص ROI و انتخاب آیتم خواص همان پردازش را نشان می‌دهد؛ مدل، Input Size و پارامترهای پردازش برای هر آیتم قابل تنظیم است. هر task در وب یک کارت detailed کرکره‌ای و سه تب پردازش دارد. تنظیمات Palm به سه بخش detection، identification و tracking/recording تقسیم شده‌اند و Detector جداگانه ندارد؛ نوع آن از مدل انتخابی می‌آید. ROI بدون آیتم فقط روی تصویر ترسیم می‌شود و inference ندارد.
- دکمهٔ `Identity database` فرم مرکزی اشخاص را باز می‌کند. در وب، این بخش با عنوان `مدیریت افراد` نمایش داده می‌شود؛ فهرست شامل افراد Face-only، Palm-only و `Unknown Palm #…` است و برای هر فرد تب‌های `چهره`، `پالم` و `پلاک` دارد. انتخاب مدل‌ها فقط از catalog همان قابلیت انجام می‌شود و دکمهٔ حذف گروهی افراد، متعلقات Face/Palm/Plate را نیز حذف می‌کند. دیتابیس‌های قدیمی Face و Palm هنگام load به‌صورت مستقل import می‌شوند.

### پنجرهٔ تنظیمات دوربین

- در فرم افزودن و ویرایش دوربین، منبع تصویر «دوربین شبکه» یا «دوربین USB» است. برای دوربین شبکه می‌توان آدرس RTSP را وارد کرد یا در شبکهٔ محلی IPv4 از طریق ONVIF دوربین و پروفایل پخش را انتخاب کرد. فهرست USB دستگاه‌های رایانهٔ میزبان را با نام نمایش می‌دهد. «آزمایش تصویر» پیش از ذخیره یک فریم می‌گیرد. در صورت تطابق منبع و تنظیمات انتقال با دوربین فعال، همان اتصال استفاده می‌شود.
- نام، کد، وضعیت فعال، فاصلهٔ اتصال مجدد و انتخاب منبع در «مشخصات دوربین» قرار دارند. تنظیمات رسم کادر و برچسب، Motion Gate و نرخ Active/Idle در بخش «پردازش‌ها» قرار دارند.
- در `Processing` برای هر ROI می‌توان با انتخاب نوع `Plate`، `Face` یا `Palm` آیتم اضافه یا حذف کرد و ترتیب درخت، ترتیب اجرای پردازش‌هاست. بخش Plate شامل model، input size، preprocessing، confidence، NMS IoU، max FPS، threads و track max misses است. بخش Face علاوه بر تشخیص، تنظیمات identification، مدل SFace، thresholdهای known/unknown و tracking/recording را دارد. Palm نیز بخش‌های detection، identification و tracking/recording دارد؛ `DetectorKind` از مدل انتخابی تعیین می‌شود و کنترل جداگانه ندارد. هر task وب کارت detailed کرکره‌ای و تب‌های مستقل دارد. کنترل‌های Threads برای آیتم انتخاب‌شده همگام‌اند؛ دریافت در هر دو میزبان فقط جدیدترین فریم را نگه می‌دارد. ظرفیت و بودجهٔ بافر نمونه‌های تکمیل تشخیص در تنظیمات پردازش دوربین قابل تنظیم‌اند. تمام تنظیمات مؤثر Face، از جمله record confidence و event cooldown، از همان processing item خوانده می‌شوند؛ تنظیمات سطح دوربین فقط هنگام ساخت آیتم جدید default هستند.
- دکمهٔ `Save` فقط پس از معتبر بودن نام و source و یکتا بودن نام ROIها در همان دوربین تنظیمات را اعمال می‌کند؛ `Cancel` تغییرات ویرایش‌شده را نگه نمی‌دارد. مدل‌ها از catalog سرویس انتخاب می‌شوند و ComboBox هر قابلیت فقط مدل‌های همان قابلیت را نشان می‌دهد؛ در صورت نبود مدل، catalog کامل به‌عنوان fallback نمایش داده نمی‌شود.

### مسیر نمایش زندهٔ Windows

Windows از همان `FrameSource` مستقیم و کم‌تأخیر FFmpeg با یک thread decoder استفاده می‌کند. preview سقف داخلی ۱۵ FPS دارد؛ زمان‌بندی به نوبت‌های ثابت متصل است تا گردکردن فاصلهٔ فریم‌ها نرخ را بی‌دلیل پایین نیاورد. اندازهٔ خروجی از فضای تصویر گرفته می‌شود، نسبت ابعاد حفظ می‌شود و سقف `1280×720` دارد؛ ورودی inference کوچک نمی‌شود. برای دوربین مخفی یا پنجرهٔ minimizeشده، preview غیرفعال و capture/inference فعال می‌مانند.

Matهای preview دوباره استفاده می‌شوند و UI مالکیت Bitmap را بدون clone می‌گیرد. برای هر دوربین قابل مشاهده، حداکثر یک Bitmap منتظر و یک Bitmap در حال نمایش نگه داشته می‌شود و تصویر جایگزین‌شده آزاد می‌شود. سنجهٔ محلی تأخیر از فریم decodeشده تا آماده‌شدن preview و رسم UI، پنجرهٔ ثابت ۱۲۰ نمونه دارد؛ تأخیر شبکه، encoder دوربین و decoder را اندازه نمی‌گیرد. کاربر رفع تأخیر تصویر را تأیید کرده است؛ مقایسهٔ کمی CPU، RAM و تأخیر کامل دوربین همچنان گزارش جداگانه می‌خواهد.

### مسیر نمایش زندهٔ سرویس/وب

- tile، focus و ROI زنده از `CompositeWebRtcStream` و مسیر
  `/api/v1/streams/{cameraId}/webrtc/offer` با Drawing سرویس استفاده می‌کنند.
- در preview صفحهٔ CameraEditor، `canWhep` قابلیت source فعال RTSP را اعلام
  می‌کند؛ RTSP در حال اجرا live composite و sourceهای دیگر latest snapshot دارند.
- درگاه مستقل MediaMTX/WHEP برای source فعال RTSP موجود است. مصرف‌کنندهٔ خام
  می‌تواند `/api/v1/streams/{cameraId}/overlay` را برای ROI، کادر، متن و primitiveها
  بخواند و روی ویدئو رسم کند. موتور تشخیص مستقیماً از دوربین با FFmpeg می‌خواند.

### صفحهٔ مدیریت افراد و تشابه

- صفحهٔ مدیریت افراد فهرست مرکزی Person را نشان می‌دهد. کنار نام هر فرد checkbox انتخاب در سمت راست ردیف قرار دارد؛ با انتخاب چند مورد، `حذف گروهی` پس از تأیید به `POST /api/v1/face/people/bulk-delete` ارسال می‌شود. عملیات `Delete person` و حذف گروهی هر دو متعلقات Face/Palm/Plate را به‌واسطهٔ حذف آبشاری پاک می‌کنند. با انتخاب فرد، سه تب `چهره`، `پالم` و `پلاک` باز می‌شود؛ تب‌های چهره و پالم تصویر crop، افزودن تصویر/پوشه، انتقال و حذف sample را دارند و تب پلاک افزودن، حذف و تعیین پلاک اصلی را ارائه می‌کند. افراد Palm-only و `Unknown Palm #…` نیز در فهرست باقی می‌مانند.
- `Check similarity` پنجرهٔ جداگانه‌ای باز می‌کند که threshold پیش‌فرض آن `0.40` و هماهنگ با threshold شناسایی SFace است. به‌صورت پیش‌فرض نمونه‌های مشابه همان فرد نیز نمایش داده می‌شوند؛ با فعال‌کردن `Only different people` جفت‌هایی که `PersonId` یکسان دارند حذف می‌شوند. هر جفت امکان `Merge into first person` دارد؛ اگر مجموع نمونه‌ها از سقف ۱۰ عبور کند ادغام انجام نمی‌شود. `Export to folder` پوشهٔ زمان‌دار، تصاویر جفت‌ها و `similarity-report.csv` تولید می‌کند.

## سازگاری نسخه‌های قدیمی

فایل‌های قدیمی دوربین و processing item هنگام Load به ساختار `Cameras`، `Rois` و `NamedRoi.Processing` مهاجرت می‌شوند. فیلدهای flat قدیمی Face/Plate نیز یک‌بار به `Options` typed همان item تبدیل می‌شوند تا مدل و thresholdهای موجود از بین نروند.

## افزودن قابلیت جدید

افزودن یک DLL یا یک `IProcessingPipeline` کافی نیست. قابلیت جدید باید با `ProcessingModuleRegistration` در `ProcessingRegistry` ثبت شود؛ `CameraPipelineCoordinator` با `ProcessingType` آن را پیدا می‌کند و UI descriptor ثبت‌شده را برای فهرست نوع‌ها نشان می‌دهد. ماژول جدید باید یک options class typed خودش داشته باشد، آن را از `CameraProcessingSettings.Options` هنگام ساخت pipeline بخواند و در `Process()` دوباره JSON را parse نکند. برای editor خودکار، `OptionsType` را در `ProcessingModuleDescriptor`/registration معرفی کنید؛ فرم تنظیمات برای هر `EditorKey` ناشناخته یک editor عمومی نشان می‌دهد و نیازی به تغییر `CameraSettingsForm` نیست. فقط اگر ماژول editor اختصاصی می‌خواهد باید `EditorKey` اختصاصی و wiring UI آن را اضافه کند. مقدار `CameraProcessingSettings.Type` در JSON همچنان string است تا فایل‌های قبلی سازگار بمانند، اما مقایسه‌های کد باید با `CameraProcessingSettings.Kind` انجام شوند. برای ROIهای موجود که فیلد `Processing` ندارند، migration از مسیرهای پردازش فعال دوربین مقدار اولیه می‌سازد.

در این نمونه، نام `human.onnx` فقط نام منطقی تنظیمات است؛ پیاده‌سازی واقعی
باید قبل از انتشار مدل متناظر را به `human.hshmodel` تبدیل کند و runtime را
فقط به package متصل کند. هیچ مدل خامی نباید در output یا publish برنامه قرار
بگیرد. الگوی ثبت یک قابلیت جدید:

```csharp
public sealed class HumanProcessingOptions
{
    public string ModelFile { get; set; } = "human.onnx";
    public float Confidence { get; set; } = 0.5f;
}

registry.Register(new ProcessingModuleRegistration(
    ProcessingType.Parse("Human"),
    "Human detection",
    AnalysisKind.Object,
    (context, item) =>
    {
        HumanProcessingOptions options = item.GetOptions<HumanProcessingOptions>();
        return [new HumanPipeline(options, item.MaxFps, item.Threads)];
    },
    typeof(HumanProcessingOptions)));
```

در Composition Root نیز همین registration را کنار registrationهای Plate و Face ثبت کنید؛ descriptor از همان registry به UI می‌رسد و editor عمومی فرم properties این کلاس را نمایش و ذخیره می‌کند. اگر قابلیت خروجی بصری هندسی دارد، آن را در `PipelineResult.Overlays` برگردانید و `AnalysisDetection` را فقط برای نتایج معنایی نگه دارید. در نتیجه برای Human نیازی به تغییر `CameraRuntime` یا افزودن branch جدید در `CameraSettingsForm` نیست.
