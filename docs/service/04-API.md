# قرارداد API سرویس

## 1. اصول API

- همهٔ endpointها زیر `/api/v1` باشند.
- زمان‌ها UTC و ISO-8601 باشند.
- شناسه‌ها GUID یا string پایدار باشند.
- پاسخ خطا ساختار ثابت داشته باشد.
- تغییرات از `revision` و `ETag` استفاده کنند.
- API تنظیمات را validate کند و هیچ JSON ناشناخته‌ای را بی‌صدا حذف نکند.
- عملیات طولانی مانند import، restore و reload با `operationId` انجام شوند.

نمونهٔ خطا:

```json
{
  "code": "configuration_conflict",
  "message": "Configuration revision is stale.",
  "details": {
    "expectedRevision": 8,
    "actualRevision": 9
  },
  "traceId": "..."
}
```

## 2. Health و وضعیت سرویس

```text
GET  /health/live
GET  /health/ready
GET  /api/v1/service/status
GET  /api/v1/service/capabilities
POST /api/v1/service/reload
POST /api/v1/service/validate-configuration
```

`ready` فقط وقتی موفق باشد که configuration، license، مدل‌های لازم و Identity Database آماده باشند. status باید وضعیت هر camera، task، pipeline، stream و queue را جداگانه نشان دهد.

در پیاده‌سازی فعلی `GET /api/v1/service/status` علاوه بر `eventSequence` مقدار `droppedEventCount` را برمی‌گرداند. این مقدار تعداد رخدادهایی است که به‌علت پرشدن صف bounded ذخیره‌سازی کنار گذاشته شده‌اند؛ صفر بودن آن نشانهٔ عقب‌نماندن worker ذخیره‌سازی است.

`GET /api/v1/service/models` نباید برای تولید catalog، session کامل ONNX بسازد؛ پاسخ آن باید بدون warm-up مدل و با input sizeهای catalog-safe برگردد تا بارگذاری UI باعث توقف یا timeout سرویس نشود.

## 3. تنظیمات عمومی سرویس

```text
GET  /api/v1/settings
PUT  /api/v1/settings
PATCH /api/v1/settings
GET  /api/v1/settings/revisions
GET  /api/v1/settings/export
POST /api/v1/settings/import
POST /api/v1/settings/validate
```

این بخش شامل موارد زیر است:

- مسیر data root
- HTTP/HTTPS و پورت‌ها
- authentication policy
- WebRTC و ICE serverها
- profileهای ویدئو
- retention
- logging/metrics
- تنظیمات event و webhook

تنظیمات دوربین و task بهتر است endpoint مجزای خود را داشته باشند تا UI مجبور به ارسال کل فایل بزرگ نباشد.

## 4. دوربین‌ها

فرم افزودن و ویرایش دوربین از این مسیرهای احرازهویت‌شده استفاده می‌کند.

| درخواست | نتیجه |
| --- | --- |
| `GET /api/v1/camera-sources/usb` | فهرست دستگاه‌های متصل به سرور با `id`، `name` و `index`. مقدار `id` به‌عنوان `sourceUrl` ذخیره می‌شود. |
| `POST /api/v1/camera-setup/onvif/discover` | کشف محلی IPv4 و بازگرداندن `devices` با شناسه، نام و میزبان. |
| `POST /api/v1/camera-setup/onvif/profiles` | با `deviceId`، `username` و `password`، فهرست `profiles` با `name` و `sourceUrl` دریافت می‌شود. نشانی پخش می‌تواند شامل اطلاعات ورود باشد. |
| `POST /api/v1/camera-sources/test` | با `sourceUrl`، `transport` و `cameraId` اختیاری، یک `image/jpeg` از منبع انتخابی دریافت می‌شود. |

```text
GET    /api/v1/cameras
POST   /api/v1/cameras
GET    /api/v1/cameras/{cameraId}
PUT    /api/v1/cameras/{cameraId}
PATCH  /api/v1/cameras/{cameraId}
DELETE /api/v1/cameras/{cameraId}
POST /api/v1/cameras/{cameraId}/start
POST /api/v1/cameras/{cameraId}/stop
POST /api/v1/cameras/{cameraId}/restart
GET  /api/v1/cameras/{cameraId}/status
GET  /api/v1/cameras/{cameraId}/statistics
```

`PUT/PATCH` باید قبل از apply، source، transport، model reference و processing schema را validate کند. دریافت RTSP در runtime همیشه FFmpeg مستقیم با یک thread decoder و newest-frame است.

`GET/PUT /api/v1/settings` بخش `service.historySubscription` را نیز ذخیره می‌کند.
این بخش شامل `profiles[]` است و هر profile می‌تواند `mode`، `cameraIds`، `roiIds`،
`faceRequired`/`plateRequired`/`palmRequired`، `includeFace`، `includePlate`,
`includePalm`، unknown policy، `includeArtifacts`، `windowMs` و `cooldownSeconds`
داشته باشد. profileها فقط سیاست ثبت داخلی Event Store هستند و query تاریخچه یا
پنل تشخیص را فیلتر نمی‌کنند؛ دوربین خارج از scope همهٔ تشخیص‌های معتبر را ثبت می‌کند.

### کنترل جای پارک‌ها

در تنظیمات هر دوربین، `occupiedConfirmations` و `emptyConfirmations` دو عدد صحیح مثبت برای تعداد بررسی‌های پیاپی لازم برای تأیید پُر و خالی شدن هستند. مقادیر پیش‌فرض به‌ترتیب ۳ و ۲ هستند.

فیلد `ambiguityTimeoutSeconds` یک عدد صحیح از ۰ تا ۳۶۰۰، با پیش‌فرض ۳۰ ثانیه، و برای همهٔ نقاط همان دوربین مشترک است. صفر یعنی پایان فوری مهلت. فایل‌های قدیمی مقدار پیش‌فرض می‌گیرند و درخواست `PUT` بدون این فیلد مقدار ذخیره‌شده را حفظ می‌کند. مقدار نامعتبر با `400` و کد `invalid_ambiguity_timeout` رد می‌شود.

در `spots` پاسخ نمونه، `ambiguityExpired: true` همراه وضعیت `unknown` یعنی مهلت ابهام پایان یافته و هنوز تأیید تازه‌ای نرسیده است. این نتیجه نباید با وضعیت `savedAtUtc` از نمایش اولیه جایگزین شود. این پرچم پس از تأیید تازه حذف می‌شود و پایان ابهام به‌تنهایی رویداد تاریخچه نیست.

| عملیات | مسیر |
| --- | --- |
| گزینه‌های منبع و مدل‌های تشخیص خودروی نصب‌شده | `GET /api/v1/parking/options` |
| فهرست / ایجاد دوربین پارکینگ | `GET` یا `POST /api/v1/parking/cameras` |
| ویرایش / حذف دوربین پارکینگ | `PUT /api/v1/parking/cameras/{id}` یا `DELETE /api/v1/parking/cameras/{id}?revision=…` |
| آخرین نمونه و وضعیت هر جایگاه | `GET /api/v1/parking/cameras/{id}/sample` |
| آخرین وضعیت ذخیره‌شده برای نمایش هنگام انتخاب دوربین | `GET /api/v1/parking/cameras/{id}/checkpoints?revision=…` |
| تاریخچهٔ تغییر وضعیت جایگاه‌های دوربین | `GET /api/v1/parking/cameras/{id}/history?limit=50&before=…` |
| عکس خودروی دورهٔ پارک | `GET /api/v1/parking/history/{eventId}/photo` |
| نمایش زندهٔ دوربین انتخاب‌شده به‌صورت MJPEG | `GET /api/v1/parking/cameras/{id}/live` |
| اجرای مدل انتخابی روی یک عکس از منبع پیش‌نویس | `POST /api/v1/parking/preview` |
| آزمون منبع تصویر دوربین پارکینگ و دریافت یک JPEG پیش از انتخاب مدل | `POST /api/v1/parking/source-test` |

ویرایش دوربین به مقدار جاری `revision` در بدنه نیاز دارد. خواندن نمونه و نمایش زنده نیز می‌توانند `revision` را در query بگیرند. نسخهٔ متعارض پاسخ `409` می‌گیرد. خواندن `sample?includeImage=false` کادرها، زمان و وضعیت را بدون دادهٔ JPEG می‌دهد. نمایش زنده از مدل دوباره نمونه نمی‌گیرد و `preview` در رأی‌گیری اشغال جایگاه‌ها شرکت نمی‌کند. [تنظیمات و رفتار رصد](../PARKING.fa.md)

در تنظیمات دوربین و درخواست `preview`، فیلد `targetType` یکی از `vehicle` (پیش‌فرض) و `person` است. در حالت خودرو کلاس‌های ۲، ۵ و ۷ و در حالت انسان فقط کلاس ۰ مدل COCO پذیرفته می‌شود. مقادیر `occupied` و `empty` در حالت انسان به معنی حاضر و غایب هستند. `checkpoints` وضعیت نوع فعلی دوربین را برمی‌گرداند و هر ردیف `history` دارای `targetType` زمان ثبت است.

فیلد بولی `showVehicleBoxes` در تنظیمات دوربین ذخیره می‌شود و پیش‌فرض آن `true` است. پاسخ‌های `sample` و `preview` در هر دو حالت همهٔ کادرهای تشخیص‌داده‌شده را در `boxes` برمی‌گردانند. وقتی نمایش روشن است، رابط کاربری فقط کادرهایی را رسم می‌کند که دست‌کم یک نقطهٔ جایگاه درون یا روی مرز آن‌ها باشد.

پیش از دریافت اولین نمونه، اگر جایگاهی وضعیت ذخیره‌شده داشته باشد، `sample` با `status: "restored"`، بدون تصویر و کادر، برمی‌گردد. در `spots` فیلد اختیاری `savedAtUtc` زمان تأیید مقدار بازیابی‌شده از جدول `parking_spot_checkpoints` را مشخص می‌کند. پس از تأیید تازهٔ همان جایگاه، این فیلد حذف می‌شود. `status` کیفیت دریافت نمونه را نشان می‌دهد و حتی در حالت `unavailable` یا `stale` می‌توان مقدار دارای `savedAtUtc` را با برچسب «آخرین وضعیت ثبت‌شده» نمایش داد.

رابط وب با هر بار باز کردن نمای رصد یا تعویض دوربین، ابتدا `checkpoints` را می‌خواند. این مسیر مستقیماً وضعیت نقطه‌های فعلی همان دوربین را از پایگاه داده برمی‌گرداند و به دریافت تصویر و اجرای مدل وابسته نیست. سپس رابط از `sample` برای به‌روزرسانی استفاده می‌کند. در نمونهٔ پاسخ `checkpoints` زیر، جایگاه اول قبلاً پُر بوده و جایگاه دوم تازه تعریف شده است.

```json
{
  "status": "restored",
  "capturedAtUtc": null,
  "lastSuccessUtc": null,
  "frameId": 0,
  "boxes": [],
  "spots": [
    { "id": "A1", "state": "occupied", "savedAtUtc": "2026-12-04T08:30:00Z" },
    { "id": "A2", "state": "unknown" }
  ],
  "jpeg": null
}
```

پس از دریافت تصویر، حتی در پاسخ `ok` ممکن است بعضی جایگاه‌ها هنوز `savedAtUtc` داشته باشند. کلاینت برچسب ذخیره‌شده را برای هر عضو `spots` جداگانه تعیین می‌کند. بازخوانی `sample` یک بررسی تازه یا رویداد تاریخچه ایجاد نمی‌کند.

تاریخچه از جدیدترین رکورد شروع می‌شود. درخواست اول `before` ندارد. برای صفحهٔ بعد، مقدار `nextBefore` پاسخ را به‌عنوان `before` بفرستید. مقدار `null` پایان فهرست است. هر عضو `items` شامل `id`، `sequence`، شناسه و نام دوربین و جایگاه (`cameraId`، `cameraName`، `spotId`، `spotName`)، وضعیت جدید (`occupied` یا `empty` در `state`)، زمان اولین و آخرین فریم تأییدکننده (`firstObservedAtUtc` و `confirmedAtUtc`)، شناسهٔ دورهٔ پارک (`periodId`) و `hasPhoto` است. عکس رکورد خالی شدن، خودروی دیده‌شده هنگام پُر بودن همان جایگاه را نشان می‌دهد. زمان‌ها به UTC هستند.

## 5. ROIها و Detection Taskها

```text
GET    /api/v1/cameras/{cameraId}/rois
POST   /api/v1/cameras/{cameraId}/rois
GET    /api/v1/cameras/{cameraId}/rois/{roiId}
PATCH  /api/v1/cameras/{cameraId}/rois/{roiId}
DELETE /api/v1/cameras/{cameraId}/rois/{roiId}

GET    /api/v1/cameras/{cameraId}/tasks
POST   /api/v1/cameras/{cameraId}/rois/{roiId}/tasks
GET    /api/v1/tasks/{taskId}
PATCH  /api/v1/tasks/{taskId}
DELETE /api/v1/tasks/{taskId}
POST   /api/v1/tasks/{taskId}/enable
POST   /api/v1/tasks/{taskId}/disable
```

هر task شامل این موارد باشد:

```json
{
  "id": "stable-task-id",
  "type": "Face",
  "name": "Face recognition",
  "enabled": true,
  "maxFps": 8,
  "threads": 1,
  "options": { }
}
```

`options` با `ProcessingModuleDescriptor.OptionsType` validate می‌شود. API نباید به typeهای concrete ماژول در UI وابسته باشد.

### نیاز به شناسهٔ پایدار ROI

در مدل فعلی `NamedRoi` نام دارد اما شناسهٔ مستقل ندارد. برای API granular، rename کردن ROI نباید resource ID را عوض کند. قبل از فعال‌کردن API جزئی ROI، باید `RoiId` پایدار به مدل اضافه و برای فایل‌های قدیمی هنگام migration تولید شود. نام ROI فقط display name باقی بماند.

## 6. ماژول‌ها و مدل‌ها

```text
GET /api/v1/processing/modules
GET /api/v1/models
GET /api/v1/models/{capability}
```

این endpointها module type، display name، options schema، availability/license status و مدل‌های قابل انتخاب را برمی‌گردانند.

آپلود مدل در نسخهٔ اول از API انجام نشود؛ مدل‌ها بخشی از deployment هستند و API فقط آن‌ها را فهرست و validate می‌کند.

## 7. Identity Database

سرویس تنها مالک `IdentityDatabase` است. این دیتابیس، شخص، پلاک‌ها، نمونه‌های چهره و نمونه‌های کف‌دست را در یک فایل نگه می‌دارد. routeهای `face` برای سازگاری API باقی مانده‌اند، اما personId آن‌ها به همان شخص مشترک با Palm و Plate اشاره می‌کند. API باید به جای دادن embedding خام به UI، enrollment را در خود سرویس انجام دهد تا مدل، alignment و threshold یکسان بمانند.

```text
GET    /api/v1/face/people
POST   /api/v1/face/people
GET    /api/v1/face/people/{personId}
PATCH  /api/v1/face/people/{personId}
DELETE /api/v1/face/people/{personId}
POST   /api/v1/face/people/bulk-delete

GET    /api/v1/face/people/{personId}/samples
POST   /api/v1/face/people/{personId}/samples
GET    /api/v1/face/samples/{sampleId}
GET    /api/v1/face/samples/{sampleId}/image
DELETE /api/v1/face/samples/{sampleId}
POST   /api/v1/face/samples/{sampleId}/move

POST   /api/v1/face/enrollment/preview
POST   /api/v1/face/people/{personId}/samples/import
POST   /api/v1/face/similarity/search
GET    /api/v1/face/database/health
POST   /api/v1/face/database/backup
POST   /api/v1/face/database/restore
```

`POST /samples` باید multipart image بگیرد، یک چهرهٔ معتبر را detect و align کند، embedding را در سرویس تولید و سپس در `IdentityDatabase` ذخیره کند. embedding ارسالی از UI فقط برای migration کنترل‌شده پذیرفته شود.

### Palm و اشخاص مشترک

```text
GET  /api/v1/palm/people
GET  /api/v1/palm/people/summary
GET  /api/v1/palm/people/{personId}/samples
GET  /api/v1/palm/database/health
POST /api/v1/palm/samples
GET  /api/v1/palm/samples/{sampleId}/image
DELETE /api/v1/palm/samples/{sampleId}
POST /api/v1/palm/samples/{sampleId}/move

GET  /api/v1/identity/people/{personId}/plates
POST /api/v1/identity/people/{personId}/plates
DELETE /api/v1/identity/plates/{plateId}
```

در `POST /api/v1/palm/samples`، `personId` می‌تواند به شخصی اشاره کند که قبلاً از Face یا مدیریت پلاک ایجاد شده است؛ در صورت نبود آن، سرویس می‌تواند بر اساس `personName` شخص را ایجاد کند. Palm person database جداگانه‌ای ندارد. وب UI همین شخص مرکزی را در صفحهٔ `مدیریت افراد` و در تب `پالم` نمایش می‌دهد.

`POST /api/v1/face/people/bulk-delete` بدنه‌ای مانند زیر می‌گیرد:

```json
{ "personIds": ["person-id-1", "person-id-2"] }
```

برای فهرست خالی پاسخ `400` و برای درخواست معتبر پاسخ `200` با
`{ "deletedCount": number }` برمی‌گردد. حذف هر شخص، به‌دلیل کلیدهای خارجی با
`ON DELETE CASCADE`، نمونه‌های Face/Palm و پلاک‌های همان `PersonId` را نیز حذف
می‌کند. حذف تکی و گروهی یک قانون داده‌ای یکسان دارند.

## 8. Trigger و Webhook

پیاده‌سازی فعلی ارسال بیرونی را با نام عمومی **Invocation** انجام می‌دهد و مقصد
می‌تواند Web یا SQL باشد. routeهای واقعی مدیریت آن عبارت‌اند از:

```text
GET    /api/v1/invocations
POST   /api/v1/invocations
PATCH  /api/v1/invocations/{invocationId}
DELETE /api/v1/invocations/{invocationId}
GET    /api/v1/invocations/logs?limit=200&invocationId=...&status=...
POST   /api/v1/invocations/{invocationId}/test
POST   /api/v1/invocations/jobs/{jobId}/retry
```

جزئیات مدل `InvocationDefinition`، فیلتر event، روندهای وابسته، mapping
تصاویر، تفاوت JSON و multipart، retry، لاگ و تست در
[08-INVOCATIONS.md](08-INVOCATIONS.md) مستند شده است. مدیریت Triggerهای واقعی
سرویس نیز با routeهای زیر انجام می‌شود؛ routeهای جداگانهٔ `webhooks` پایین‌تر
در این implementation وجود ندارند و نباید توسط client فراخوانی شوند:

```text
GET    /api/v1/triggers
POST   /api/v1/triggers
GET    /api/v1/triggers/{triggerId}
PATCH  /api/v1/triggers/{triggerId}
DELETE /api/v1/triggers/{triggerId}
POST   /api/v1/triggers/{triggerId}/test

GET    /api/v1/webhooks
POST   /api/v1/webhooks
PATCH  /api/v1/webhooks/{webhookId}
DELETE /api/v1/webhooks/{webhookId}
GET    /api/v1/webhooks/dead-letter
POST   /api/v1/webhooks/dead-letter/{deliveryId}/retry
```

## 9. Event Query و replay

```text
GET /api/v1/events
GET /api/v1/events/{eventId}
GET /api/v1/events/{eventId}/artifacts
GET /api/v1/events/{eventId}/artifacts/{artifactId}
DELETE /api/v1/events/{eventId}
DELETE /api/v1/events?fromUtc=...&toUtc=...
POST /api/v1/event-deletions
GET /api/v1/event-deletions/{id}
POST /api/v1/event-deletions/{id}/cancel
```

`GET /api/v1/events` به‌طور پیش‌فرض ۲۰۰ رکورد اخیر را برمی‌گرداند. `limit` از ۱ تا ۲۰۰۰ است. با `afterSequence`، خواندن از بعدِ شمارهٔ داده‌شده آغاز می‌شود. فیلترهای تاریخچه شامل `cameraId`، `scenario`، `recordKind`، `scenarioId`، `triggerId`، `taskId`، `fromUtc` و `toUtc` هستند. مصرف‌کننده‌ای که سیاست تحویل کلاینت می‌خواهد می‌تواند `clientProfiles` یا تنظیمات `clientMode`، modality، محدودهٔ دوربین و ROI و cooldown را بفرستد.

`DELETE /api/v1/events` رکوردهای تاریخچهٔ اصلی را طبق فیلترهای درخواست حذف می‌کند و `deletedCount` را برمی‌گرداند. درخواست بدون فیلتر کل تاریخچهٔ اصلی را انتخاب می‌کند. تاریخ‌ها باید ISO-8601 باشند. برای حذف ناهمزمان، کلاینت می‌تواند درخواست را به `POST /api/v1/event-deletions` بفرستد و پیشرفت را با شناسهٔ عملیات بخواند.

### آرشیو خوانش‌های ردشدهٔ پلاک

| عملیات | مسیر | پاسخ |
| --- | --- | --- |
| فهرست | `GET /api/v1/rejected-plates?limit=50&beforeSequence=...` | آرایهٔ رکوردها به‌ترتیب نزولی با شمارهٔ مستقل آرشیو. `limit` پیش‌فرض ۵۰ و بازهٔ آن ۱ تا ۲۰۰ است. برای صفحهٔ بعد، شمارهٔ آخرین ردیف را بفرستید. |
| جزئیات | `GET /api/v1/rejected-plates/{eventId}` | رکورد و فهرست `artifacts` یا `404` |
| تصویر | `GET /api/v1/rejected-plates/{eventId}/artifacts/{artifactId}` | فایل تصویر همان رکورد یا `404`. کلاینت می‌تواند از `downloadUrl` توصیفگر استفاده کند. |
| حذف تکی | `DELETE /api/v1/rejected-plates/{eventId}` | حذف عکس‌ها و رکورد با پاسخ `204`، شناسهٔ ناموجود با `404` |
| حذف گروهی | `POST /api/v1/rejected-plates/deletions` | `202` با وضعیت عملیات و آدرس پیگیری در هدر `Location` |

برای کل آرشیو بدنهٔ `{"scope":"all"}` را بفرستید. برای بازه، `scope` برابر `range` است و هر دو فیلد `fromUtc` و `toUtc` باید زمان ISO-8601 با منطقهٔ زمانی باشند. هر دو مرز در مقایسه با زمان **اولین مشاهده** لحاظ می‌شوند. سرویس در آغاز آخرین شمارهٔ موجود را ثبت می‌کند. رکوردهایی که بعداً ایجاد شوند حفظ می‌شوند. ارسال مجدد همان `operationId` اختیاری (GUID) و همان درخواست، تا زمانی که وضعیت عملیات در حافظه است، وضعیت همان عملیات را برمی‌گرداند. بدنهٔ نامعتبر `400` و تداخل با حذف درحال‌اجرا یا استفادهٔ متفاوت از همان شناسه `409` می‌دهد. حذف گروهی هر دو آرشیو از یک worker استفاده می‌کند.

وضعیت با `GET /api/v1/event-deletions/{id}` و لغو با `POST /api/v1/event-deletions/{id}/cancel` در دسترس است. لغو، رکوردها و تصاویری را که پیش‌تر حذف شده‌اند بازیابی نمی‌کند. برای ثبت زنده و دریافت تصاویر تکمیل‌شدهٔ آرشیو، پنل از `SubscribeHistory` و پیام `rejectedPlate` استفاده می‌کند. برای همگام‌سازی پس از قطع اتصال، فهرست را دوباره از REST بخوانید.

Hub رخدادهای سرویس در این مسیر است.

```text
/hubs/detections
```

قرارداد کامل event، اطلاعات characterهای پلاک، وضعیت ناشناس/شناخته‌شدهٔ چهره، artifactهای فریم و ROI و association پلاک/چهره در [07-DETECTION-EVENT-CONTRACT.md](07-DETECTION-EVENT-CONTRACT.md) آمده است.

## 10. Stream و WebRTC

```text
GET  /api/v1/streams/{cameraId}/snapshot
GET  /api/v1/streams/{cameraId}/overlay
POST /api/v1/streams/{cameraId}/webrtc/offer
PATCH/DELETE /api/v1/streams/webrtc/{sessionId}
GET /api/v1/streams/diagnostics
POST/PATCH/DELETE /api/v1/streams/{cameraId}/webrtc/whep/{viewerId}
```

برای source معتبر RTSP و فعال، endpointهای WHEP خروجی خام path مستقل سرویس
را می‌دهند؛ `CameraStatusDto.CanWhep` این قابلیت را با `canWhep` اعلام می‌کند.
موتور تشخیص مستقیماً از دوربین دریافت می‌کند. endpoint `overlay` فقط state لازم برای رسم سمت
کلاینت را برمی‌گرداند:

```json
{
  "width": 1920,
  "height": 1080,
  "rois": [
    { "id": "roi-id", "name": "ROI 1", "enabled": true,
      "points": [{ "x": 0.1, "y": 0.2 }, { "x": 0.9, "y": 0.2 }] }
  ],
  "detections": [
    {
      "kind": "Face",
      "label": "Unknown #12",
      "text": null,
      "confidence": 0.91,
      "bounds": { "x": 100, "y": 120, "width": 240, "height": 300 },
      "trackId": 12,
      "accepted": true
    }
  ],
  "processingOverlays": []
}
```

`bounds` و نقاط primitiveها در فضای پیکسلی فریم اصلی هستند و نقاط ROI در فضای
نرمال‌شدهٔ `0..1`. Overlayهای پویا حدود 2.5 ثانیه TTL دارند؛ ROI ثابت expiry
ندارد. کلاینت باید این داده را با refresh کوتاه بخواند و روی WHEP خام رسم کند.

offer/answer اختصاصی و `WebRtcGateway` خروجی کامپوزیت‌شده را ارائه می‌کنند و
مسیر فعال tile، focus و ROI زندهٔ UI فعلی‌اند. مصرف‌کنندهٔ WHEP خام از
endpointهای `/webrtc/whep/{viewerId}` و Overlay جداگانه استفاده می‌کند.

در offer اختصاصی، فیلدهای اختیاری `maxWidth/maxHeight` سقف اندازهٔ محل نمایش
را اعلام می‌کنند. پاسخ سرویس جدید `supportsViewportUpdates: true` دارد؛
کلاینت با `PATCH /api/v1/streams/webrtc/{sessionId}` همان فیلدها را هنگام
resize و هر ۱۰ ثانیه برای heartbeat می‌فرستد. پاسخ `204` موفقیت و `404`
منقضی‌شدن یا نبودن session است. session جدید دارای اندازه پس از ۴۵ ثانیه
بی‌خبری و مذاکرهٔ ناتمام پس از ۳۰ ثانیه پاک می‌شود. offer قدیمی بدون اندازه،
برای اتصال برقرارشده heartbeat اجباری ندارد. `DELETE` همچنان اتصال را می‌بندد.

`GET /api/v1/streams/diagnostics` آمار bounded هر دوربین دارای viewer را
می‌دهد: تعداد viewer، اندازه، `encodedFps`، `lastEncodeMs`، فریم‌های جایگزین و
تکراری، `inFlightFrames/pendingFrames` و خطای خلاصه‌شده بدون URL منبع.
فریم منتظر حداکثر یکی است. encode هر دوربین مستقل و بین viewerهایش مشترک است.

## 11. ارتباط پلاک و چهره و subscription کلاینت

ارتباط پلاک و چهره در همان event canonical انجام می‌شود و در نسخهٔ فعلی endpoint جداگانهٔ association وجود ندارد. پنجرهٔ اتصال از `service.Association.MaxWindowMs` (پیش‌فرض 1500ms) و `RequireSameRoi` کنترل می‌شود. `RequireSameRoi` به‌صورت پیش‌فرض `true` است؛ در این حالت Plate و Face باید از یک `RoiId` باشند. اگر `RequireSameRoi=false` شود، componentهای یک دوربین می‌توانند از دو ROI متفاوت نیز در همان فریم یا پنجرهٔ زمانی pair شوند.

این pair شدن به معنی رابطهٔ قطعی چهره با خودرو نیست: runtime فاصله، هم‌پوشانی bounding box یا مالکیت خودرو را بررسی نمی‌کند. در همان فریم، اگر برای یک Plate بیش از یک Face مخالف وجود داشته باشد، association مبهم تلقی شده و pair ساخته نمی‌شود؛ در association زمانی نیز باید دقیقاً یک component مخالف در پنجرهٔ زمانی وجود داشته باشد.


در نسخهٔ فعلی، policy تحویل هر اتصال با متد SignalR به نام `Subscribe(lastSequence, subscription)` تعیین می‌شود و تنظیمات inference یا Event Store را تغییر نمی‌دهد. فیلدهای اصلی subscription عبارت‌اند از `mode` (`All`، `Plate`، `Palm`، `KnownFace`، `KnownPalm`)، `cameraIds`، `roiIds`، `faceRequired`، `plateRequired`، `palmRequired`، `includeFace`، `includePlate`، `includePalm`، `includeUnknownFace`، `includeUnknownPalm`، `includeArtifacts`، `windowMs` و `cooldownSeconds`. `cooldownSeconds` فقط برای همان اتصال اعمال می‌شود و پنل عمومی و query عمومی تاریخچه را فیلتر نمی‌کند؛ برای مصرف‌کنندهٔ REST اختصاصی نام query آن `clientCooldownSeconds` است. اگر required مربوط به یک modality برابر false باشد، component اختیاری است و در صورت وجود به همان client ارسال می‌شود. رخداد match‌شدهٔ trigger با componentهای موجود Plate، Face و Palm به‌صورت کامل تحویل می‌شود.

endpointهای `/api/v1/associations` در نسخهٔ فعلی پیاده‌سازی نشده‌اند و نباید توسط client فراخوانی شوند؛ client باید eventهای `PlateOnly`، `FaceRecognition` یا `PlateFaceAssociation` را از Event API/SignalR مصرف کند.

## 12. امنیت

در نسخهٔ فعلی، middleware سرویس روی API، تصاویر آرشیو، حذف و Hub یک کنترل مشترک اعمال می‌کند. درخواست با هدر معتبر `X-Hsh-Api-Key` مجاز است. اتصال loopback با `security.allowLoopbackWithoutApiKey=true` (پیش‌فرض) نیز مجاز است. درخواست غیرمجاز `401` می‌گیرد. مسیرهای `/health` از این بررسی مستثنا هستند.

موارد زیر الزامات طراحی دسترسی نقش‌محورند.

- endpoint مدیریتی loopback با Windows Integrated Authentication یا token نصب‌شدهٔ محلی محافظت شود.
- دسترسی remote فقط با HTTPS و bearer token/role انجام شود.
- scopeهای جداگانه تعریف شود: `service.admin`, `configuration.write`, `face.write`, `events.read`, `stream.read`.
- رمز RTSP در response عمومی برگردانده نشود.
- path مدل، export و restore به root مجاز محدود شود.
- snapshot، crop و event image نیز authorization داشته باشند.
