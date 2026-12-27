# تنظیمات، دیتابیس و مالکیت داده

## 1. اصل مالکیت

سرویس تنها processای است که configuration فعال و Identity Database مربوط به runtime سرویس را باز نگه می‌دارد. `DetectionManagerUi` این داده‌ها را فقط از API سرویس مصرف می‌کند. `HshVisionLab` به این سرویس وصل نمی‌شود و configuration، دیتابیس و runtime مستقل خودش را دارد.

این تصمیم برای Identity Database مهم است، چون implementation فعلی باید فقط یک instance مرکزی SQLite را باز نگه دارد تا viewهای People، Plate، Face و Palm بین processها ناسازگار نشوند.

## 2. data root

مسیر پیشنهادی:

```text
<پوشهٔ اجرای HshDetectionService.exe>\
 ├── config\
 │    ├── settings.json
 │    ├── parking.json
 │    ├── service-settings.json
 │    └── settings.backup.*.json
 ├── database\
 │    ├── identity-database.db
 │    ├── events.db
 │    └── backups\
 ├── models\
 │    ├── Face\
 │    └── Plate\
 ├── license\
 │    └── license.hshlic
 ├── media\
 │    ├── event-artifacts\
 │    ├── rejected-plate-artifacts\
 │    └── parking\
 └── logs\
```

تمام state پایدار سرویس، از جمله configuration و database، در همین data root کنار executable نگه‌داری می‌شود و به `%ProgramData%`، `%LocalAppData%` یا پوشهٔ موقت منتقل نمی‌شود.

## 3. تقسیم فایل‌ها

### `settings.json`

همان schema فعلی `AppSettings` و `CameraSettings` را نگه می‌دارد تا migration و compatibility ساده بماند:

- دوربین‌ها
- ROIها
- حالت اجرای ROI (`Rois[].ProcessingMode`)
- processing itemها
- گزینه‌های Plate/Face
- motion و capture

### `parking.json`

سرویس در `config/parking.json` نام، کد اختیاری، وضعیت فعال، فاصلهٔ اتصال مجدد و منبع تصویر را برای هر دوربین پارکینگ ذخیره می‌کند. منبع می‌تواند دوربین موجود، RTSP، دوربین USB میزبان یا عکس تکی باشد. نوع رصد، مدل، جایگاه‌ها، فاصلهٔ نمونه‌برداری و حدهای تأیید در همان رکورد ذخیره می‌شوند. وضعیت تأییدشدهٔ جایگاه‌ها در پایگاه رخدادها نگه‌داری می‌شود. [تنظیمات دوربین پارکینگ](../PARKING.fa.md)

`enabled: true` و مدل غیرخالی، دوربین را وارد زمان‌بندی پایش می‌کنند؛ منبع قابل دسترس و آمادگی میزبان/مجوز نیز برای بررسی موفق لازم‌اند. برای RTSP/USB، تقاضای اتصال از همین تنظیمات فعال تأمین می‌شود و به درخواست `live` یا باز بودن مرورگر وابسته نیست. دوربین بدون مدل تقاضای پایش وضعیت ندارد. ذخیرهٔ تنظیمات یا باز شدن صفحه، به‌تنهایی رویداد تاریخچه ایجاد نمی‌کند.

هر جایگاه نقطهٔ اصلی و `supportPoints` اختیاری با حداکثر هشت عضو دارد. حذف فیلد یا `null` هنگام ویرایش، نقاط فرعی قبلی همان جایگاه را نگه می‌دارد؛ `[]` حذف صریح آن‌هاست. `ambiguityTimeoutSeconds` پیش‌فرض ۳۰ و دامنهٔ ۰ تا ۳۶۰۰ ثانیه دارد. فیلدهای `savedAtUtc` و `ambiguityExpired` متعلق به پاسخ وضعیت‌اند و تنظیمات ورودی دوربین نیستند. [فیلدها و پیش‌فرض‌ها](../CONFIGURATION.md).

`ParkingDiscoveryOptions` و پیشرفت تعریف خودکار در `parking.json` نوشته نمی‌شوند. مسیرهای `discover` و `discover/live` پیش‌نویس را بدون ذخیره بررسی می‌کنند و نتیجهٔ نهایی جایگاه‌ها را برمی‌گردانند؛ لغو، خطا یا قطع اتصال تغییری در تنظیمات ماندگار ایجاد نمی‌کند. کلاینت برای ذخیرهٔ نتیجه، دوربین را با همان سازوکار revision ویرایش می‌کند. [قرارداد تعریف خودکار](04-API.md).

### `service-settings.json`

در implementation فعلی علاوه بر موارد بالا، بخش `association` شامل `maxWindowMs` و `requireSameRoi` است. مقدار پیش‌فرض `maxWindowMs=1500` میلی‌ثانیه و `requireSameRoi=true` است. وقتی `requireSameRoi` روشن باشد، Plate، Face و Palm باید در یک ROI باشند؛ وقتی خاموش باشد، pair شدن بین ROIهای متفاوت همان دوربین در پنجرهٔ زمانی مجاز است. این policy فقط association زمانی/محدوده‌ای را کنترل می‌کند و جایگزین بررسی مکانی خودرو یا رابطهٔ مالکیتی نیست. `ServiceSettingsDocument.HistorySubscription` سناریوی چندپروفایلی ثبت داخلی را نگه می‌دارد؛ `ClientSubscription` در SignalR فقط policy تحویل همان connection است و `TriggerDefinition` مسیر ارسال به کلاینت را کنترل می‌کند.

تنظیمات خاص سرویس را نگه می‌دارد:

- HTTP/HTTPS
- `http.listenUrls`: آدرس‌های bind سرویس؛ برای دسترسی از ماشین دیگر باید آدرس شبکه یا `0.0.0.0` تنظیم شود.
- `http.corsOrigins`: فهرست دقیق originهای UI مستقل، برای fetch و SignalR.
- authentication
- WebRTC/ICE
- stream profiles
- event retention
- triggerها
- webhookها
- logging و metrics

در بخش `runtime`، گزینهٔ `recordRejectedPlates` ثبت خوانش‌های ناموفق پلاک را کنترل می‌کند و پیش‌فرض آن `true` است. `rejectedPlateMinimumBoxConfidence` به‌طور پیش‌فرض `0.80` است. برای ثبت در این بایگانی، امتیاز **کادر** باید هم به این مقدار و هم به آستانهٔ کادر همان پردازش برسد. آستانهٔ **خواندن نویسه‌ها** در تنظیمات پردازش پلاکِ دوربین قرار دارد. [گزینه‌های OCR](../CONFIGURATION.md)

تغییر `corsOrigins` در زمان start سرویس خوانده می‌شود و پس از ذخیره‌سازی نیازمند
restart سرویس است.

### `identity-database.db`

این فایل مرجع مشترک اشخاص است و جدول‌های زیر را دارد:

```text
People(PersonId, PersonNumber, Name, IsUnknown, CreatedAtUtc, UpdatedAtUtc)
PersonPlates(PlateId, PersonId, PlateText, NormalizedText, IsPrimary, Notes, ...)
FaceSamples(SampleId, PersonId, SampleNumber, FaceImage, Embedding, ...)
PalmSamples(SampleId, PersonId, SampleNumber, PalmImage, Embedding, ...)
```

`PersonId` تنها رابطهٔ هویتی مشترک بین modalityهاست. یک نفر می‌تواند چند پلاک
و چند نمونهٔ Face/Palm داشته باشد. هنگام load، داده‌های `face-database.db` و
`palm-database.db` قدیمی به‌صورت مستقل import می‌شوند؛ افراد هم‌نام یا هم‌شماره
به یک Person مرکزی متصل و نمونه‌های تکراری حذف می‌شوند. پس از migration سرویس
فقط `identity-database.db` را باز نگه می‌دارد. حذف Person به‌صورت آبشاری
FaceSamples، PalmSamples و PersonPlates را نیز پاک می‌کند.

### `events.db`

رخدادهای عادی در `DetectionEvents`، ارجاع سناریو به تشخیص‌ها در `ScenarioDetections` و شمار مشاهدات تکراری در `RecordSightings` نگه‌داری می‌شوند. `InvocationJobs` و `InvocationLogs` به ارسال‌ها و سابقهٔ اجرای آن‌ها تعلق دارند.

خوانش‌های ردشدهٔ پلاک جدول و شمارهٔ ترتیبی مستقل در `RejectedPlateDetections` دارند. فایل‌های JPEG هر دو بایگانی در زیرپوشهٔ تاریخ محلی رخداد و سپس شناسهٔ رخداد قرار می‌گیرند. [قرارداد تصویر و رویداد](07-DETECTION-EVENT-CONTRACT.md) و [عملیات حذف و نگهداری](10-DATABASE-MAINTENANCE.md)

| جدول پارکینگ | کاربرد |
| --- | --- |
| `parking_spot_checkpoints` | آخرین وضعیت تأییدشده و زمان آن به‌ازای ترکیب `camera_id`، `target_type` و `spot_id`. اولین تأیید همین‌جا ثبت می‌شود. سرویس در شروع رصد برای مقدار اولیهٔ هر جایگاه و نوع رصد فعلی این جدول را می‌خواند. |
| `parking_spot_events` | یک ردیف برای هر تغییر تأییدشده، همراه شناسه و نام دوربین و جایگاه در زمان رویداد، وضعیت جدید، زمان اولین مشاهده و زمان تأیید. `period_id` مشترک، پُر و خالی شدن در یک دورهٔ پارک را به هم مرتبط می‌کند. |
| `parking_pending_photos` | نگه‌داری موقت JPEG تا نوشتن فایل در `media/parking`. پس از نوشتن فایل، دادهٔ موقت حذف می‌شود. |

تغییر وضعیت و به‌روزرسانی آخرین وضعیت در یک تراکنش ثبت می‌شوند. مقدار `photo_path` نسبت به پوشهٔ `media/parking` است. رکورد خالی شدن به عکس همان دورهٔ پارک ارجاع می‌دهد. [راهنمای گزارش پارکینگ](../PARKING.fa.md)

اولین تأیید فقط مبنای مقایسه را می‌سازد و ردیف `parking_spot_events` ندارد. تداوم یک وضعیت ثابت نیز ردیف تکراری تولید نمی‌کند. زمان checkpoint نشان‌دهندهٔ آخرین تأیید ذخیره‌شده است و زمان هر نمونه‌برداری را گزارش نمی‌کند؛ بنابراین فاصله میان رویدادها یا زمان checkpoint، به‌تنهایی معیار توقف پایش نیست.

دیتابیس رخداد نباید در transactionهای inference یا Identity Database قفل ایجاد کند.

## 4. revision و atomic write

هر دو فایل JSON یک envelope یا metadata داخلی برای revision داشته باشند:

```json
{
  "schemaVersion": 1,
  "revision": 42,
  "updatedAtUtc": "2026-09-20T10:00:00Z",
  "data": { }
}
```

اگر حفظ root فعلی `AppSettings` برای compatibility ضروری باشد، revision در `service-settings.json` یا header metadata نگه داشته شود؛ اما API همچنان revision را به‌صورت رسمی expose کند.

نوشتن:

1. JSON جدید در فایل `.tmp` نوشته شود.
2. JSON دوباره deserialize و validate شود.
3. فایل قبلی با timestamp backup شود.
4. replace اتمیک انجام شود.
5. revision افزایش یابد.

در صورت خراب بودن فایل جدید، سرویس باید آخرین backup معتبر را امتحان کند و وضعیت degraded اعلام کند.

## 5. migration از HshVisionLab فعلی

روند امن انتقال:

1. UI فایل‌های محلی را صرفاً برای Import انتخاب می‌کند.
2. سرویس schema و model referenceها را validate می‌کند.
3. `settings.json` در config root سرویس ذخیره می‌شود.
4. Identity Database از طریق backup/checkpoint یا import کنترل‌شده منتقل می‌شود.
5. سرویس database را باز می‌کند و تعداد People/Samples را گزارش می‌دهد.
6. UI پس از موفقیت به Service Mode تغییر می‌کند.

کپی مستقیم SQLite در حالی که process دیگری WAL فعال دارد مجاز نباشد؛ برای import باید source database بسته یا با مکانیزم backup امن export شود.

## 6. تنظیمات API و تغییر هم‌زمان

API باید روی همهٔ تغییرات write این موارد را برگرداند:

- revision جدید
- زمان apply
- operationId در صورت asynchronous بودن
- وضعیت runtime متاثر

اگر دو UI هم‌زمان تنظیمات را ویرایش کنند:

- UI اول revision 10 را به 11 تبدیل می‌کند.
- UI دوم با revision 10 درخواست می‌فرستد.
- سرویس `409 Conflict` می‌دهد.
- UI دوم ابتدا diff/reload می‌کند و سپس patch جدید می‌فرستد.

merge خودکار JSON در سرویس انجام نشود؛ چون برای ROI و task می‌تواند نتیجهٔ غیرقابل‌پیش‌بینی بسازد.

## 7. Identity Database API و consistency

تمام عملیات Identity Database از یک service-owned instance انجام شوند:

- rename
- delete person
- bulk delete people with their cascade-owned samples and plates
- add sample
- move sample
- similarity search
- unknown management
- backup/restore

برای add sample، سرویس باید image را بگیرد و detection/alignment/embedding را خودش انجام دهد. این کار مانع اختلاف نسخهٔ مدل و preprocessing بین UI و service می‌شود.

restore باید عملیاتی جدا باشد:

1. ورود به maintenance mode برای Identity recognition
2. validate backup
3. ساخت temporary database
4. اجرای migration/schema check
5. swap اتمیک
6. reload Face/Palm modules and pipelines
7. خروج از maintenance mode

## 8. retention و فضای دیسک

metadata event، crop، backup و log retention مستقل باشند. فضای آزاد قبل از ذخیرهٔ crop و backup کنترل شود. پاک‌سازی در worker کم‌اولویت اجرا شود و هیچ lock سراسری روی inference نگیرد.

## 9. license و مدل

license و مدل‌ها بخشی از deployment هستند، نه داده‌ای که UI در هر لحظه تغییر دهد. API فقط موارد زیر را انجام دهد:

- وضعیت license را گزارش کند.
- featureهای مجاز را اعلام کند.
- مدل‌های موجود و معتبر را فهرست کند.
- تنظیمات را در برابر مدل موجود validate کند.

نام مستعار مدل فقط متن رابط است. تغییر زبان یا عنوان، `modelFile`،
`characterModelFile`، `recognitionModelFile`، `detectorModelFile`، مدل‌های رنگ
و خودرو یا `parking.json.model` و `inputSize` را بازنویسی نمی‌کند. نام فایل در
catalog همچنان اصلی است و نمایش تأخیردار آن فقط در tooltip انتخابگر انجام
می‌شود. [مرجع نگاشت نام‌ها](../MODEL-NAMES.fa.md).

رمز یا credential داخل JSON عمومی API برگردانده نشود. در صورت نیاز به credential، DPAPI/Windows Credential Manager یا secret store نصب‌کننده استفاده شود.
