# HshDetectionService

سرویس Windows مبتنی بر .NET 8 برای اجرای headless موتور تشخیص، مدیریت دوربین‌ها و taskها، ارائهٔ preview زنده و انتشار رخدادهای پایدار تشخیص است.

## اجرای نسخهٔ نصب‌شده

[نصب‌کننده](../Setup/README.md) سرویس را با گزینهٔ `--installed-web=true` ثبت می‌کند. در این حالت، سرویس صفحهٔ اصلی را از `../Web/index.html` و فایل‌های وب را از `../Web/assets` نسبت به پوشهٔ فایل اجرایی ارائه می‌کند. رابط وب و API از یک درگاه استفاده می‌کنند. در نصب تازه، دسترسی فقط از همین رایانه برقرار است.

## اجرا در توسعه

```powershell
dotnet run --project .\HshDetectionService\HshDetectionService.csproj
```

بدون گزینهٔ میزبانی وب، مسیر `/` صفحهٔ وضعیت سرویس را نشان می‌دهد. پنل توسعه در پروژهٔ `DetectionManagerUi` جداگانه اجرا می‌شود و از طریق پراکسی توسعه یا با تعیین `VITE_HSH_API_BASE_URL` به سرویس وصل می‌شود. `HshVisionLab` مستقل اجرا می‌شود و مستقیماً به دوربین وصل می‌شود.

دریافت فریم در موتور فقط با FFmpeg مستقیم انجام می‌شود. decoder از یک thread
استفاده می‌کند و پردازش زنده همیشه جدیدترین فریم را برمی‌دارد؛ صف تاریخچهٔ
فریم وجود ندارد. در تنظیمات دوربین فقط transport شبکه (TCP/UDP) و زمان
reconnect قابل تنظیم هستند.

برای build کامل خروجی سرویس:

```powershell
Push-Location .\DetectionManagerUi
npm run build
Pop-Location
dotnet build .\HshDetectionService\HshDetectionService.csproj -c Debug
```

اگر سرویس Windows در حال اجراست، قبل از build باید آن را با دسترسی Administrator متوقف کنید تا فایل executable قفل نباشد، سپس بعد از build دوباره start کنید.

data root سرویس برابر پوشهٔ اجرای `HshDetectionService.exe` است. سرویس هنگام اجرا فایل‌های زیر را در همین پوشه ایجاد می‌کند:

- `config\settings.json`: تنظیمات سرویس با schema سازگار با `AppSettings`؛ فایل مستقل از `HshVisionLab` است
- `config\service-settings.json`: تنظیمات HTTP، امنیت، retention و triggerها
- `config\parking.json`: دوربین‌ها، جایگاه‌ها و تنظیمات پایش پارکینگ
- `database\identity-database.db`: دیتابیس مرکزی SQLite اشخاص، پلاک‌ها، نمونه‌های Face و نمونه‌های Palm
- `database\events.db`: event log ترتیبی برای replay
- `media\event-artifacts`: فریم، ROI، crop تشخیص و aligned face
- `media\rejected-plate-artifacts` برای فریم اصلی و برش پلاکِ خوانش‌های ردشده. جزئیات هر مورد در جدول `RejectedPlateDetections` در `events.db` ذخیره می‌شود.

## پایش پارکینگ بدون رابط کاربری

`ParkingMonitor` به‌صورت hosted service از شروع میزبان اجرا می‌شود؛ پایش به باز شدن `/parking`، polling وضعیت یا اتصال نمایش زنده وابسته نیست. دوربین باید فعال و دارای مدل باشد و میزبان آماده و مجوز معتبر باشد. برای RTSP/USB، نمونه‌بردار تقاضای پایش را روی همان `ParkingFrameHub` نگه می‌دارد: از capture مدیریت‌شدهٔ موجود استفاده می‌کند یا یک decoder مستقل با مالکیت جدیدترین فریم دارد. بستن آخرین بیننده اتصال موردنیاز پایش را آزاد نمی‌کند. بدون بیننده JPEG نمایش زنده ساخته نمی‌شود و بین نمونه‌برداری‌ها فریم پیش‌نمایش خوانده نمی‌شود.

غیرفعال‌سازی یا حذف دوربین و از دست رفتن آمادگی پردازش، تقاضای پایش را آزاد می‌کند؛ با بازگشت آمادگی، پایش بدون درخواست UI از سر گرفته می‌شود. وضعیت اولیه در `parking_spot_checkpoints` ذخیره می‌شود و فقط تغییرهای تأییدشده در `parking_spot_events` ردیف گزارش می‌سازند؛ نبود ردیف جدید به‌تنهایی نشانهٔ توقف سرویس نیست.

اصلاح استقلال اتصال از بیننده باید در خروجی نصب‌شدهٔ سرویس اعمال و سرویس راه‌اندازی مجدد شود. ساخت ایزوله در `.codex-build/verify` یا تازه‌سازی UI، سرویس فعال را ارتقا نمی‌دهد. مراحل آزمون `--parking-background`، بررسی عملی با مرورگر بسته و تفسیر تاریخچه در [راهنمای پایش](../docs/PARKING.fa.md) آمده‌اند.

## APIهای اصلی

```text
GET  /health/live
GET  /health/ready
GET  /api/v1/service/status
GET  /api/v1/service/capabilities
GET  /api/v1/settings
PUT  /api/v1/settings
POST /api/v1/parking/spots/status          (JSON: { "cameraIds": null, "state": 0 })
GET  /api/v1/parking/options
GET/POST /api/v1/parking/cameras
PUT/DELETE /api/v1/parking/cameras/{id}
GET  /api/v1/parking/cameras/{id}/sample|checkpoints|history|live
GET  /api/v1/parking/history/{eventId}/photo
GET  /api/v1/parking/cameras/{id}/presence
GET  /api/v1/parking/cameras/{id}/presence/groups
POST /api/v1/parking/source-test
POST /api/v1/parking/preview
POST /api/v1/parking/discover
POST /api/v1/parking/discover/live         (multipart JPEG + JSON)

GET/POST/PUT/DELETE /api/v1/cameras
POST /api/v1/cameras/{cameraId}/start|stop|restart
GET/POST/PUT/DELETE /api/v1/cameras/{cameraId}/rois
POST/PUT/DELETE /api/v1/cameras/{cameraId}/rois/{roiId}/tasks

GET/POST/PATCH/DELETE /api/v1/face/people
POST /api/v1/face/people/bulk-delete      (JSON: { "personIds": ["..."] })
POST /api/v1/face/people/{personId}/samples   (multipart image)
GET  /api/v1/face/samples/{sampleId}/image
POST /api/v1/face/samples/{sampleId}/move

GET  /api/v1/palm/people
GET  /api/v1/palm/people/summary
GET  /api/v1/palm/people/{personId}/samples
GET  /api/v1/palm/database/health
GET  /api/v1/palm/similar?minimumSimilarity=0.40&onlyDifferentPeople=false
POST /api/v1/palm/samples                 (multipart image)
GET  /api/v1/palm/samples/{sampleId}/image
DELETE /api/v1/palm/samples/{sampleId}
POST /api/v1/palm/samples/{sampleId}/move

GET  /api/v1/identity/people/{personId}/plates
POST /api/v1/identity/people/{personId}/plates
DELETE /api/v1/identity/plates/{plateId}

GET /api/v1/events?afterSequence=0&limit=200
GET /api/v1/events?recordKind=Scenario&scenarioId=...&triggerId=...
GET /api/v1/events?recordKind=Detection&scenario=PlateOnly&taskId=...
DELETE /api/v1/events?recordKind=Scenario&scenario=PlateOnly&fromUtc=...&toUtc=...
DELETE /api/v1/events/{eventId-or-sequence}
GET /api/v1/events/{eventId}/artifacts/{artifactId}
GET/POST/PATCH/DELETE /api/v1/invocations
GET  /api/v1/invocations/logs
POST /api/v1/invocations/{invocationId}/test
POST /api/v1/invocations/jobs/{jobId}/retry
GET /api/v1/triggers
POST /api/v1/triggers
GET /api/v1/streams/{cameraId}/overlay
POST /api/v1/streams/{cameraId}/webrtc/offer
PATCH/DELETE /api/v1/streams/webrtc/{sessionId}
GET /api/v1/streams/diagnostics
POST/PATCH/DELETE /api/v1/streams/{cameraId}/webrtc/whep/{viewerId}
GET /api/v1/streams/{cameraId}/snapshot
```

خواندن و حذف گروهی تاریخچه (`GET/DELETE /api/v1/events`) فیلترهای اختیاری `recordKind=Detection|Scenario|Legacy`، نوع تشخیص `scenario`، شناسهٔ سناریو `scenarioId`، شناسهٔ تریگر `triggerId`، شناسهٔ پردازش `taskId` و بازهٔ `fromUtc`/`toUtc` به‌صورت ISO-8601 را می‌پذیرند. فیلترهای هم‌زمان اشتراک گرفته می‌شوند؛ شناسه‌ها بدون حساسیت به بزرگی حروف و پیش از صفحه‌بندی با اطلاعات ذخیره‌شده تطبیق داده می‌شوند. فیلتر تریگر، انطباق‌های ثبت‌شده در تاریخچه از جمله اعلان‌های متوقف‌شده به علت فاصلهٔ تکرار را شامل می‌شود و از تعریف فعلی تریگر مستقل است. فیلتر پردازش به رکوردهای `Detection` و فیلتر سناریو/تریگر به رکوردهای `Scenario` محدود است.

بدون هیچ فیلتر در درخواست حذف، تمام تاریخچه حذف می‌شود. مسیر `DELETE /api/v1/events/{eventId-or-sequence}` یک رکورد را هدف می‌گیرد؛ شناسهٔ ناموجود `404` و نوع یا بازهٔ نامعتبر `400` برمی‌گرداند. پاسخ موفق `{ "deletedCount": number }` تعداد تمام رکوردهای حذف‌شده، شامل وابستگی‌هاست.

حذف رکورد پردازش، تمام رکوردهای تریگر مرتبط را نیز در همان تراکنش حذف می‌کند؛ حتی اگر تریگر خارج از بازه یا نوع رخداد انتخاب‌شده باشد. حذف تریگر، پردازش‌های مرجع و تصاویر متعلق به آن‌ها را نگه می‌دارد. artifactهای متعلق به رکوردهای حذف‌شده و اطلاعات وابستهٔ تاریخچه و فراخوانی پاک می‌شوند.

حذف گروهی API در دسته‌های حداکثر ۲۰۰ رکورد اصلی، از قدیمی‌ترین `OccurredAtUtc` و سپس `Sequence` انجام می‌شود؛ حذف وابستگی‌های هر دسته اتمیک است و قفل EventStore بین دسته‌ها آزاد می‌شود. شناسه‌های منطبق در آغاز عملیات در صف موقت SQLite ثابت می‌شوند تا ثبت زنده، عملیات «حذف همه» را بی‌پایان نکند؛ سناریوی وابسته به پردازشِ حذف‌شونده حتی پس از این snapshot نیز حذف می‌شود. پاک‌سازی تصاویر بیرون از قفل EventStore است. ایندکس‌های `InvocationLogs(JobId)` و `ScenarioCompletions(EventSequence)` هنگام راه‌اندازی برای پایگاه‌داده‌های موجود نیز ساخته می‌شوند؛ بدون آن‌ها حذف آبشاری برای هر رکورد تمام جدول وابسته را می‌خواند.

وب از `POST /api/v1/event-deletions` با همان فیلترها در JSON، یا `eventId` برای حذف تکی، استفاده می‌کند. `operationId` اختیاری از نوع GUID، تکرار درخواست پس از قطع پاسخ را idempotent می‌کند. پاسخ `202` شامل `id`، `state`، `totalCount`، `processedCount`، `deletedCount` و `isFinished` است. وضعیت با `GET /api/v1/event-deletions/{id}` و لغو با `POST /api/v1/event-deletions/{id}/cancel` در دسترس است. درصد از رکوردهای انتخاب‌شدهٔ بررسی‌شده نسبت به snapshot محاسبه می‌شود؛ `deletedCount` وابستگی‌ها را هم می‌شمارد. وضعیت `Cancelled` تنها پس از اتمام تراکنش و پاک‌سازی تصاویر دستهٔ جاری اعلام می‌شود؛ حذف‌های انجام‌شده بازگردانده نمی‌شوند. قطع ارتباط polling خودبه‌خود عملیات را لغو نمی‌کند. فقط یک عملیات حذف گروهی فعال مجاز است (`409` برای عملیات هم‌زمان) و حداکثر ۳۲ نتیجه در حافظه حفظ می‌شود؛ راه‌اندازی مجدد سرویس، شناسه‌های عملیات قبلی را از دسترس خارج می‌کند. API قدیمی `DELETE` نیز همین صف را اجرا می‌کند و قطع درخواست آن فرمان لغو می‌دهد.

آزمون `ScenarioFlow --history-deletion-load` حذف واقعی HTTP روی تاریخچهٔ مصنوعی حجیم، پاسخ‌گویی هم‌زمان وضعیت، ارتقای ایندکس‌ها، حفظ رکوردهای تازه، ترتیب زمانی مستقل از ترتیب درج، درصد واقعی، تکرار امن درخواست و لغو میان دسته‌ها را بررسی می‌کند. این آزمون در اجرای عادی مجموعهٔ ScenarioFlow نیز اجرا می‌شود.

برای routeهای مدیریتی از `X-Hsh-Api-Key` استفاده می‌شود. به‌صورت پیش‌فرض دسترسی loopback بدون کلید برای ابزار تنظیمات محلی مجاز است و باید برای استقرار remote غیرفعال شود. UI وب صفحهٔ `مدیریت افراد` را برای مدیریت مشترک Face/Palm/Plate مصرف می‌کند.

## قرارداد رخداد

تشخیص‌های معتبر، مستقل از سناریو و تریگر، با `recordKind: Detection` و شناسهٔ عددی `sequence` در `events.db` ثبت می‌شوند. `eventCooldownSeconds` هر آیتم پردازش (metadata: `HistoryEventCooldownSeconds`) ثبت تکرار همان هویت را در محدودهٔ دوربین/ROI/پردازش محدود می‌کند. در این بازه رکورد و JPEG جدید تولید نمی‌شود؛ جدول `RecordSightings` زمان، فریم، session و تعداد آخرین مشاهدات را برای همان رکورد نگه می‌دارد. این وضعیت پس از restart هم حفظ می‌شود. هویت شناخته‌شده و هویت پایدار ناشناس بر TrackId اولویت دارند؛ TrackId بدون هویت فقط در محدودهٔ همان session پردازش معتبر است. برچسب عمومی Face/Unknown مبنای ادغام اشخاص نیست. اطلاعات و تصاویر اصلی هر تشخیص تغییر نمی‌کند. artifactهای تصویری به‌جای Base64 با URL سرویس ارائه می‌شوند.

سناریوهای `historySubscription.profiles` شرط‌های اجباری و اطلاعات تکمیلی را مشخص می‌کنند. فقط با وجود تمام شرط‌های اجباری، رکوردی با `recordKind: Scenario` و `scenarioId`/`scenarioName` تشکیل می‌شود. `detectionIds`، مثلاً `{ "face": 10, "plate": 11 }`، در جدول `ScenarioDetections` رفرنس واقعی به رکوردهای تشخیص دارد؛ payload ذخیره‌شدهٔ سناریو کپی componentها یا تصاویر را ندارد. پاسخ API برای سازگاری componentها و artifactها را از رفرنس‌ها بازسازی می‌کند. `GET /api/v1/events/10` رکورد تشخیص مرجع را بازمی‌گرداند. فیلتر `recordKind=Detection|Scenario|Legacy` در فهرست تاریخچه پشتیبانی می‌شود.

بازهٔ ارتباط برای هر سناریو مستقل است (۰: همان فریم؛ حداکثر ۱۰ ثانیه) و بر اساس آخرین مشاهده ارزیابی می‌شود؛ بنابراین رکورد چهره‌ای که به علت تکرار دوباره ساخته نشده، با مشاهدهٔ تازه می‌تواند در سناریوی جدید استفاده شود. `source.observationTimes` و `source.observationFrames` زمان/فریم مشاهدات تکمیل‌کننده را جدا از زمان تصویر مرجع نگه می‌دارند. دوربین‌ها هرگز با هم ترکیب نمی‌شوند؛ `association.requireSameRoi` محدودیت یکسان‌بودن ROI را کنترل می‌کند. موارد مبهم چندشخصی/چندپلاکی به‌صورت حدسی به هم متصل نمی‌شوند. برای جلوگیری از حافظهٔ نامحدود، خواندن شواهد اخیر حداکثر ۱۰۲۴ رکورد دارد؛ در تراکم بیشتر تشکیل سناریو متوقف می‌شود ولی ثبت مستقل ادامه دارد. `association.maxWindowMs` دیگر بازهٔ سناریوها را کنترل نمی‌کند. صف تصاویر ۱ تا ۸ دسته است و در حالت پر، backpressure به inference اعمال می‌شود؛ دریافت مستقیم FFmpeg و مالکیت جدیدترین فریم تغییر نمی‌کند.

کنترل تکرار دو سطح مستقل دارد: ثبت تشخیص در سطح پردازش، و ثبت/اعلان سناریو و تریگر. cooldown سناریوی محور‌دار برای همان هویت محور اصلی (پلاک، چهره یا کف دست)، رکورد جدید نمی‌سازد؛ تغییر هویت یا Track موارد همراه حتی اگر اجباری باشند، آن را دور نمی‌زند و حضور تمام موارد اجباری همچنان شرط تکمیل است. در حالت All کلید تکرار همان ترکیب اجباری است. محدودهٔ کلید در source.cooldownKinds همراه رخداد ذخیره می‌شود. تکرار در این بازه رکورد جدید نمی‌سازد و تعداد/آخرین مشاهدهٔ رکورد قبلی را به‌روز می‌کند؛ اطلاعات تکمیلی در کلید تکرار آن شرکت نمی‌کنند. cooldown تریگر فقط اعلان همان تریگر را محدود می‌کند و بر مؤلفه‌های مربوط به نوع/شرط آن تریگر محاسبه می‌شود. آخرین تکرار، مبدأ cooldown را جلو نمی‌برد؛ پس از پایان بازه ثبت/اعلان دوباره مجاز است. ۰ محدودیت همان سطح را خاموش می‌کند. شناسه‌های تشخیص و فریم مشاهده مشترک فقط یک تکمیل ایجاد می‌کنند، ولی مشاهدهٔ تازهٔ همان شناسه‌ها پس از پایان cooldown می‌تواند سناریوی تازه بسازد. بدون تعریف سناریو، تشخیص‌ها ثبت می‌شوند و اعلان سناریو نداریم.

محدودیت تکرار یک تریگر میان سناریوهای هم‌پوشان مشترک است؛ تکمیل دو سناریو با همان دوربین، ROI و هویت‌های مرتبط، در بازهٔ مثبت تریگر فقط یک تطبیق مجاز ایجاد می‌کند. کلیدهای قبلی `TriggerHistory` با مهاجرت تراکنشی یک‌باره نرمال می‌شوند تا محدودیت فعال بعد از ارتقا حفظ شود. ثبت سناریوها همچنان مستقل است. تریگر فقط هنگام ثبت سناریوی جدید ارزیابی می‌شود؛ برای مثال با فاصلهٔ سناریو ۴۰ و تریگر ۶۰ ثانیه، مشاهدات ثانیه‌های ۰، ۴۰، ۶۰ و ۸۰ در ثانیه‌های ۰ و ۸۰ اعلان دارند. فاصلهٔ تریگر حداقل فاصله است، نه زمان‌بندی اجرای بعدی.

کلاینت SignalR از `Subscribe(lastSequence, { triggerIds: ["client-trigger-id"] })` استفاده می‌کند. تعریف تریگر `scenarioIds`، شرط‌های تکمیلی و `includePlate/includeFace/includePalm/includeArtifacts` را مشخص می‌کند. پیام `detection` در هر دو مسیر live/replay فقط برای سناریوی کامل و بدون مؤلفه‌ها، رفرنس‌ها یا تصاویر حذف‌شده از خروجی ارسال می‌شود. بدون `triggerIds`، subscription تمام سناریوهای کامل مجاز را با فیلترهای خود دریافت می‌کند. این تنظیمات مسیریابی و انتخاب محتوا هستند و جایگزین احراز هویت API نیستند. پنل مدیریتی برای دریافت همهٔ رکوردها از `SubscribeHistory(lastSequence)` و پیام `history` استفاده می‌کند. Invocation نیز فقط برای سناریوهای کامل مجاز به اعلان صف می‌شود و با انتخاب `triggerIds` محتوای همان تریگر را دریافت می‌کند.

مهاجرت SQLite افزایشی است؛ رکوردهای قبلی با نوع `Legacy` خوانده می‌شوند و به اعلان جدید تبدیل نمی‌شوند. حذف تشخیصی که رخداد سناریو به آن رفرنس دارد، رکورد سناریوی وابسته را نیز حذف می‌کند تا رفرنس شکسته باقی نماند.

آزمون مستقل ذخیره‌سازی SQLite، تکمیل سناریو، live/replay و انتخاب محتوای کلاینت (بدون دوربین و بدون تغییر دادهٔ سرویس جاری):

```powershell
dotnet build tests/ScenarioFlow/ScenarioFlow.csproj --artifacts-path .codex-build/verify --disable-build-servers -m:1 -p:NuGetAudit=false
dotnet .codex-build/verify/bin/ScenarioFlow/debug/ScenarioFlow.dll
```

آزمون‌های مستقل پایش با گزینه‌های `--parking`، `--parking-status`، `--parking-discovery`، `--parking-assignment`، `--parking-cadence` و `--parking-background` از همین خروجی قابل اجرا هستند. پس از بررسی، ابزار `HshDetectionEngin.Tools/Clean-Workspace.ps1` را ابتدا بدون `-Apply` برای پیش‌نمایش و سپس با `-Apply` اجرا کنید. قرارداد تعریف خودکار زنده، نتیجهٔ موقت و فیلتر وضعیت در [مرجع API](../docs/service/04-API.md) آمده است.

کلاینت SignalR به `/hubs/detections` وصل می‌شود و متد `Subscribe(lastSequence)` را صدا می‌زند. اگر cursor در retention موجود نباشد، پیام `cursorExpired` دریافت می‌کند و باید resync کامل انجام دهد.
برای اتصال مرورگر، origin دقیق UI باید در `http.corsOrigins` تنظیمات HTTP سرویس
وجود داشته باشد؛ originهای محلی UI فعلی `http://127.0.0.1:5081` و
`http://localhost:5081` هستند. این CORS policy برای REST و SignalR مشترک است و
پس از تغییر تنظیمات باید سرویس restart شود.

## WebRTC

هر دوربینِ دارای بیننده، یک worker مستقل و یک encoder مشترک بین بیننده‌های
خود دارد. هر worker فقط یک فریم در حال encode و یک فریم منتظر نگه می‌دارد؛
فریم منتظر با تصویر جدید جایگزین می‌شود. فریم تکراری دوباره encode نمی‌شود.
Bitmap مقصد و بافر I420 تا تغییر اندازه دوباره استفاده می‌شوند. timestamp
ویدئو از زمان یکنواخت دریافت فریم می‌آید.

در offer می‌توان `maxWidth` و `maxHeight` فرستاد. UI اندازهٔ محل نمایش را
خودکار اعلام می‌کند؛ سرویس بزرگ‌ترین نیاز بیننده‌های همان دوربین را تا سقف
`1280×720` اعمال و ابعاد encoder را به مضرب ۱۶ تنظیم می‌کند. اندازهٔ فریم
تشخیص تغییر نمی‌کند. پاسخ جدید `supportsViewportUpdates: true` دارد؛ سپس
`PATCH /api/v1/streams/webrtc/{sessionId}` اندازه و heartbeat را به‌روزرسانی
می‌کند. UI هر ۱۰ ثانیه heartbeat می‌فرستد؛ session جدید پس از ۴۵ ثانیه
بی‌خبری منقضی می‌شود. مذاکرهٔ ناتمام پس از ۳۰ ثانیه پاک می‌شود. کلاینت قدیمی
بدون فیلدهای اندازه، مشمول lease اتصال فعال نیست.

نمای مخفی، خارج از دید یا بسته‌شده session را آزاد می‌کند. سرویس بدون تقاضای
ویدئو یا snapshot، preview نمی‌سازد و دریافت/تشخیص ادامه دارند. تقاضای snapshot
سه ثانیه اعتبار دارد و به‌تنهایی حداکثر ۵ FPS می‌خواهد؛ `runtime.previewFps`
سقف ویدئوی سرویس را تا ۱۵ FPS کنترل می‌کند. درخواست اولین snapshot پس از
بیکاری تا ۷۵۰ میلی‌ثانیه برای فریم تازه صبر می‌کند.

`GET /api/v1/streams/diagnostics` تعداد بیننده، اندازه، نرخ و مدت encode،
تعداد فریم‌های جایگزین/تکراری و وضعیت حافظهٔ منتظر را به تفکیک دوربین می‌دهد.
این آمار شامل URL یا رمز دوربین نیست. `fps` در وضعیت عمومی دوربین نرخ پردازش
تشخیص است و نرخ ویدئوی مرورگر محسوب نمی‌شود.

درخواست offer اختصاصی شامل `{ "type": "offer", "sdp": "..." }` است و پاسخ
شامل `sessionId` و answer SDP خواهد بود. این مسیر آخرین فریم composited را
encode می‌کند و تصویر زندهٔ فعلی پنل وب و نتایج پردازش را ارائه می‌دهد؛ session با
`DELETE /api/v1/streams/webrtc/{sessionId}` بسته می‌شود.

برای منبع RTSP معتبر و فعال، `canWhep` در وضعیت دوربین `true` است. API مستقل
WHEP برای این منابع از gateway اختصاصی MediaMTX در خود سرویس استفاده می‌کند:

```text
Camera RTSP → FFmpeg → Engine/Detection
Camera RTSP → MediaMTX browser gateway → WHEP → Browser <video>
GET /api/v1/streams/{cameraId}/overlay → Browser SVG overlay (`LiveOverlaySvg`)
```

`overlay` فقط دادهٔ سبک ROI، bounds و مشخصات detection/processing overlay را
برمی‌گرداند؛ ویدئو در این مسیر از `FrameReady`، تبدیل Bitmap یا `WebRtcGateway`
عبور نمی‌کند. برای جلوگیری از cache شدن وضعیت، کلاینت query timestamp کوتاه
اضافه می‌کند. پنل وب فعلی برای نمای زنده از stream کامپوزیت‌شده استفاده می‌کند.
Snapshot برای webcam، فایل و سایر منابع غیر RTSP در تب پیش‌نمایش تنظیمات و برای
مصرف‌کننده‌هایی که آخرین فریم کامپوزیت‌شده را می‌خواهند فعال است. gateway فقط
هنگام وجود بیننده به دوربین متصل می‌شود؛ همهٔ بیننده‌ها همان اتصال اضافی را
به اشتراک می‌گذارند. دریافت درگاه برای پخش مرورگر با TCP انجام می‌شود؛ تنظیم
TCP/UDP دوربین برای دریافت مستقل FFmpeg در موتور است.

MediaMTX فقط وابستگی سرویس برای پخش مرورگر است؛ فایل اجرایی آن در خروجی
سرویس قرار می‌گیرد. تنظیمات مدیریت‌شدهٔ آن listenerهای API و WebRTC را فعال
می‌کند. متغیرهای محیطی `HSH_MEDIAMTX_PATH`، `HSH_MEDIAMTX_CONFIG`،
`HSH_MEDIAMTX_API_PORT`، `HSH_MEDIAMTX_WEBRTC_PORT`،
`HSH_MEDIAMTX_WEBRTC_UDP_PORT` و `HSH_MEDIAMTX_ADDITIONAL_HOSTS` برای استقرار
gateway در دسترس‌اند.

## نصب Windows Service

پس از publish self-contained یا framework-dependent، فایل خروجی را در مسیر deployment قرار دهید و با `sc.exe create` یا ابزار نصب سازمانی ثبت کنید. اجرای سرویس باید با حسابی انجام شود که به streamهای RTSP، مدل‌ها، license و data root دسترسی داشته باشد.
### استقلال مدل‌های Plate

`ModelFile` مدل کادر و `CharacterModelFile` مدل OCR مستقل را تعیین می‌کند. اگر مدل ترکیبی متن معتبر و مطمئن تولید کند، همان متن استفاده می‌شود. در مدل‌های صرفاً کادر یا هنگام ناکافی بودن متن مدل ترکیبی، OCR فعال برش پلاک را می‌خواند. سرویس در مسیر مستقیم می‌تواند شواهد نویسه‌های همان خودرو را در چند فریم تکمیل کند. [مدل‌های پشتیبانی‌شده و قواعد پذیرش متن](../HshDetectionEngin.Plate/README.md)

بخش «تشخیص نادرست» پنل وب، بایگانی مستقل خوانش‌های واجد شرایط را از `/api/v1/rejected-plates` می‌خواند. ثبت آن با `runtime.recordRejectedPlates` و حداقل امتیاز کادر با `runtime.rejectedPlateMinimumBoxConfidence` کنترل می‌شود. [تنظیمات ذخیره‌سازی](../docs/service/05-CONFIGURATION-DATA.md) و [مسیرهای API](../docs/service/04-API.md)
