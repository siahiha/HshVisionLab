# معماری کلان سرویس تشخیص

## 1. مسئولیت سرویس

> **وضعیت فعلی:** `EventStore`، artifact store، SignalR replay و trigger evaluation فعال هستند. نمودارهای دارای `Outbox`/Webhook در این سند معماری تکمیلی‌اند؛ در نسخهٔ فعلی event پس از ثبت در SQLite از طریق SignalR منتشر می‌شود و webhook dispatcher مستقل پیاده‌سازی نشده است.

`HshDetectionService` یک Windows Service برای اجرای دائمی و headless موتور تشخیص است. این پروژه نباید به WinForms یا هیچ UI خاصی وابسته باشد.

سرویس مسئول موارد زیر است:

- اتصال و reconnect مستقل برای دوربین‌ها
- اجرای pipelineهای Plate، Face و Palm فعلی
- زمان‌بندی و محدودکردن نرخ inference
- نگهداری آخرین فریم و آخرین وضعیت Drawing
- تولید و ذخیرهٔ رخدادهای معتبر
- اجرای Triggerها و تحویل قابل‌اعتماد رخداد
- API مدیریت تنظیمات و Identity Database مشترک اشخاص، پلاک‌ها، Face و Palm
- انتشار stream تصویری از طریق WebRTC
- احراز هویت، health check، logging و metrics

سرویس مسئول نمایش فرم، ویرایش مستقیم فایل‌ها یا نگهداری state مربوط به UI نیست.

## 2. اتصال به موتور فعلی

وابستگی پروژهٔ سرویس:

```text
HshDetectionService
 ├── HshDetectionEngin
 ├── HshDetectionEngin.Abstractions
 ├── HshDetectionEngin.Face
 ├── HshDetectionEngin.Palm
 ├── HshDetectionEngin.Identity
 ├── HshDetectionEngin.Plate
 └── HshDetectionEngin.Licensing
```

سرویس در startup:

1. مسیرهای داده را resolve می‌کند.
2. تنظیمات و license را validate می‌کند.
3. `IdentityDatabase` را یک‌بار باز می‌کند و adapterهای Face/Palm را روی همان storage می‌سازد.
4. `PlateModule`، `FaceModule` و `PalmModule` را در `ProcessingRegistry` ثبت می‌کند.
5. برای هر دوربین یک `CameraRuntime` می‌سازد.
6. از رویدادهای runtime یک adapter سرویس ایجاد می‌کند.
7. دوربین‌ها را مستقل start می‌کند.

دریافت RTSP در تمام runtimeها مستقیماً با `FrameSource` و FFmpeg کم‌تأخیر، یک
thread decoder و نگه‌داری فقط جدیدترین فریم انجام می‌شود. TCP/UDP و فاصلهٔ
reconnect تنظیمات اتصال‌اند؛ Webcam و فایل نیز پشتیبانی می‌شوند.

در طراحی اولیه، `CameraSettings.Rois[].Processing[]` همان فهرست Detection Taskها است. شناسهٔ `CameraProcessingSettings.Id` شناسهٔ task خواهد بود و metadata فعلی `ProcessingItemId` و `RoiName` به event منتقل می‌شود.

## 3. جریان اصلی داده

```text
                         ┌─────────────────────────────┐
                         │       Service API / UI       │
                         └──────────────┬──────────────┘
                                        │ configuration/control
┌──────────────┐       ┌────────────────▼────────────────┐
│ Frame Source │──────▶│ Camera Runtime Manager           │
└──────┬───────┘       │ capture / reconnect / lifecycle  │
       │               └──────────────┬──────────────────┘
       │ latest frame                 │ scheduled inference
       ▼                             ▼
┌──────────────┐       ┌───────────────────────────────┐
│LatestFrame   │       │ Detection Pipelines            │
│Store         │       │ Plate / Face / future modules │
└──────┬───────┘       └──────────────┬────────────────┘
       │                              │ detections/overlays
       ▼                              ▼
┌──────────────┐       ┌───────────────────────────────┐
│Compositor    │◀──────▶│ Overlay State Store            │
│latest frame  │       │ latest completed result        │
│+latest state │       └──────────────┬────────────────┘
└──────┬───────┘                      │ accepted event
       │                              ▼
       │                 ┌─────────────────────────────┐
       │                 │ Event Normalizer + Trigger  │
       │                 └──────────────┬──────────────┘
       │                                ▼
       │                 ┌─────────────────────────────┐
       │                 │ events.db / Outbox          │
       │                 └───────┬───────────┬─────────┘
       │                         │           │
       ▼                         ▼           ▼
┌──────────────┐        ┌─────────────┐ ┌──────────────┐
│ WebRTC video │        │SignalR      │ │Webhook/Replay│
│ subscribers  │        │live clients │ │delivery      │
└──────────────┘        └─────────────┘ └──────────────┘
```

## 4. واحدهای اجرایی

### `DetectionHost`

هماهنگ‌کنندهٔ lifecycle سرویس است. تغییر تنظیمات را به شکل desired state دریافت می‌کند، تفاوت را محاسبه می‌کند و فقط دوربین‌ها یا taskهای متاثر را restart/rebuild می‌کند.

### `CameraRuntimeManager`

برای هر دوربین یک runtime مستقل نگه می‌دارد. خطای یک دوربین نباید باعث توقف دوربین‌های دیگر یا API شود.

### `DetectionScheduler`

فریم‌ها را با توجه به `MaxFps`، Motion Gate و وضعیت task به pipeline می‌دهد. scheduler نباید فریم‌ها را برای مدت طولانی در صف نگه دارد؛ برای تصویر زنده سیاست اصلی `latest frame wins` است.

`CameraPipelineCoordinator` graph فعال را بدون نگه‌داشتن قفل در طول inference snapshot می‌کند. بنابراین endpointهای وضعیت دوربین برای خواندن تعداد pipeline یا وضعیت runtime منتظر پایان ONNX نمی‌مانند. graph قبلی هنگام تغییر تنظیمات تا پایان leaseهای فعال زنده می‌ماند و سپس sessionهای آن آزاد می‌شوند.

ROIهای فعال هر دوربین در coordinator به‌صورت موازی اجرا می‌شوند. `Rois[].ProcessingMode` اجرای taskهای داخل هر ROI را کنترل می‌کند: `Sequential` زنجیرهٔ `PreviousDetections`/`NextImage` را حفظ می‌کند و `Parallel` taskها را روی ورودی‌های مستقل همزمان اجرا می‌کند.

### `OverlayStateStore`

نتیجهٔ آخرین inference کامل‌شده را به‌شکل immutable نگه می‌دارد. این store شامل ROIهای ثابت، detectionهای پویا، زمان انقضا، sequence فریم مبنا و version وضعیت است.

### `EventNormalizer`

نتایج خام pipeline را به eventهای معنی‌دار تبدیل می‌کند. Event خام هر inference الزاماً event قابل ارسال نیست؛ cooldown، identity، plate، track و trigger policy در این لایه اعمال می‌شوند.

### `EventStore`

event را قبل از broadcast ذخیره می‌کند و cursor ترتیبی می‌سازد. این بخش مستقل از اتصال UI کار می‌کند.

ورودی ذخیره‌سازی یک Channel محدود دارد (`Service.Runtime.MaxEventQueueLength`). اگر مصرف‌کننده عقب بماند، رخداد جدید با آزادسازی artifactهایش حذف می‌شود و تعداد حذف‌شده‌ها در `GET /api/v1/service/status` با نام `droppedEventCount` قابل مشاهده است.

### میزبانی رابط وب

`DetectionManagerUi` یک پروژهٔ مستقل Vite/React است. در توسعه، Vite مسیرهای سرویس را پراکسی می‌کند. برای میزبانی جداگانه می‌توان `VITE_HSH_API_BASE_URL` را تعیین کرد و مبدأ پنل را در `http.corsOrigins` مجاز دانست.

[نسخهٔ نصب‌شده](../../Setup/README.md) با `--installed-web=true` فایل‌های `Web/assets` و ورودی `Web/index.html` را روی همان درگاه سرویس ارائه می‌کند. مسیرهای پنل در مراجعهٔ مستقیم به ورودی وب برمی‌گردند. مسیرهای `/api`، `/hubs`، `/health` و `/assets` از این قاعده مستثنا هستند. در اجرای عادی بدون این گزینه، `/` صفحهٔ وضعیت را نشان می‌دهد.

`HshVisionLab` در این معماری client سرویس نیست. برنامهٔ Windows به‌صورت مستقل
engineهای داخل solution را اجرا می‌کند، مستقیماً به دوربین وصل می‌شود و نباید
از API، SignalR، WHEP، Overlay یا دیتابیس سرویس استفاده کند. شباهت امکانات وب و
Windows فقط قراردادی و تجربهٔ کاربری است، نه اشتراک runtime یا مسیر capture.

### `StreamSessionManager`

برای هر دوربین یک منبع تصویری composited دارد و چند کلاینت WebRTC را به همان منبع متصل می‌کند. اتصال یک کلاینت نباید باعث اجرای inference یا compositing جداگانه برای کلاینت‌های دیگر شود.

UI فعلی tile، focus و ROI زنده را از همین خروجی offer/answer کامپوزیت‌شده
می‌گیرد. درگاه مستقل `MediaMtxRuntime` در خود پروژهٔ سرویس، برای درخواست‌های
WHEP روی source فعال RTSP یک path on-demand می‌سازد. این اتصال مرورگر از
اتصال مستقیم FFmpeg موتور تشخیص مستقل است.

## 5. رفتار تغییر تنظیمات

تغییرات از API با `revision` و optimistic concurrency دریافت می‌شوند:

1. API تنظیمات جدید را deserialize و validate می‌کند.
2. اگر revision کلاینت قدیمی باشد، پاسخ `409 Conflict` برمی‌گردد.
3. تنظیمات جدید در فایل موقت نوشته و atomic replace می‌شوند.
4. backup نسخهٔ قبلی نگه داشته می‌شود.
5. runtime متاثر به‌شکل کنترل‌شده stop/rebuild/start می‌شود.
6. تا پایان rebuild، وضعیت جدید `Applying` اعلام می‌شود.

تغییرات مربوط به یک دوربین نباید کل سرویس را restart کند؛ مگر تغییر در مدل‌های shared یا مسیر دادهٔ اصلی.

## 6. اجرای Windows Service

پروژه با Worker/Generic Host ساخته می‌شود و یک HTTP host نیز در همان process اجرا می‌شود. حالت Console برای توسعه و حالت Windows Service برای production هر دو باید فعال باشند.

تنظیمات service account، دسترسی نوشتن به data root کنار executable، دسترسی به مدل‌ها و دسترسی شبکهٔ RTSP بخشی از deployment است. سرویس نباید به desktop session یا UI کاربر وابسته باشد.
