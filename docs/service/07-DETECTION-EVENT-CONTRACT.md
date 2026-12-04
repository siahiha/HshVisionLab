# قرارداد کامل رخداد تشخیص و Trigger

## 1. هدف قرارداد

> حالت `TrackAndQueue` در برنامهٔ Windows فعال است. سرویس وب دوربین را در حالت `Inline` اجرا می‌کند. در Windows، نمونهٔ درانتظار فقط در نمایش زنده دیده می‌شود. رویداد تکمیل‌شده فریم، زمان مشاهده و کادر نمونهٔ مربوط به تصمیم نهایی را نگه می‌دارد. `SampleId`، `SourceFrameSequence`، `SourceFrameCapturedAtUtc`، `CompletedAtUtc`، `RuntimeInstanceId` و `RuntimeGeneration` جزو metadata محلی Windows هستند. قرارداد سرویس برای زمان و فریم، `occurredAtUtc` و `source.sourceFrameSequence` را منتشر می‌کند. [معماری](../ARCHITECTURE.md)

ظرفیت بافر هر نوع نمونه مستقل است و worker، تعریف تشخیص انتخاب‌شده از تنظیمات عمومی دوربین را اجرا می‌کند. در metadata محلی Windows، `RecognitionDefinitionId`، `RecognitionDefinitionName` و `RecognitionDefinitionRevision` مقصد را جدا از `ProcessingItemId` و `RoiId` مبدا مشخص می‌کنند. اشتراک یک تعریف بین چند ROI نباید منبع نمونه یا کلید track را از بین ببرد؛ تغییر تعریف نیز نباید نتیجهٔ نسخهٔ قدیمی را با نام تنظیمات جدید منتشر کند.

> **وضعیت implementation فعلی:** این سند هم قرارداد موجود و هم بخش‌هایی از طراحی تکمیلی را نگه می‌دارد. در کد فعلی association تاریخی خودرو/شخص و endpointهای `/api/v1/associations` وجود ندارد. ارتباط فعلی با componentهای `plate`، `face` و `palm`، و فیلدهای `source.associationType` و `source.associationAgeMs` ثبت می‌شود.

رخدادهای فعلی از این نوع‌ها استفاده می‌کنند: `PlateDetected`، `FaceRecognized`، `FaceUnknown`، `PalmRecognized`، `PalmUnknown`، `PlateFaceMatched` و `PlatePalmMatched`. سناریوها شامل `PlateOnly`، `FaceRecognition`، `PalmRecognition`، `PlateFaceAssociation` و `PlatePalmAssociation` هستند. association می‌تواند `SameFrame`، `TemporalAssociation` یا `Standalone` باشد.

رخداد فعلی در `DetectionRuntimeHost.BuildEvent` این فیلدهای source را تولید می‌کند: `serviceNodeId`، `cameraId`، `cameraName`، `taskId`، `taskName`، `taskIds`، `roiId`، `roiName`، `roiIds`، `sourceFrameSequence`، `sourceFrameSequences`، `associationType`، `associationAgeMs`، `frameWidth` و `frameHeight`. بخش trigger شامل `matched`، `cooldownApplied`، `matchingTriggerIds` و `suppressedTriggerIds` است.

رخداد Trigger باید یک بستهٔ کامل از نتیجه و شواهد تشخیص باشد؛ نه فقط یک `label` و `confidence`.

برای هر رخداد باید بتوانیم بدون دسترسی به state لحظه‌ای runtime بفهمیم:

- چه چیزی تشخیص داده شد؟
- در کدام فریم، دوربین، ROI و task تشخیص داده شد؟
- مختصات دقیق detection چه بوده است؟
- تصویر فریم و ROI مربوط به آن کجاست؟
- مدل و threshold چه بوده است؟
- اگر چهره بود، ناشناس بود یا به کدام شخص متصل شد؟
- اگر پلاک و چهره با هم بودند، ارتباط آن‌ها با چه نتیجه‌ای ارزیابی شد؟
- آیا نتیجه با رکورد قبلی مطابقت داشت یا جدید/متناقض بود؟

کامل بودن event به این معنی نیست که تصاویر به‌صورت Base64 داخل هر پیام live قرار بگیرند. تمام metadata باید در event باشد و تصاویر به‌صورت artifact پایدار، hashشده و قابل دریافت ارائه شوند.

## 2. سناریوهای رسمی

قرارداد باید از ابتدا این سه سناریو را پشتیبانی کند:

| Scenario | توضیح |
| --- | --- |
| `PlateOnly` | تشخیص پلاک بدون وابستگی به چهره |
| `FaceRecognition` | تشخیص چهره و در صورت امکان شناسایی از Identity Database |
| `PalmRecognition` | تشخیص کف دست و در صورت امکان شناسایی از Identity Database |
| `PlateFaceAssociation` | اتصال componentهای پلاک و چهره در همان فریم یا پنجرهٔ زمانی؛ در نسخهٔ فعلی مقایسه با رکورد تاریخی انجام نمی‌شود |
| `PlatePalmAssociation` | اتصال componentهای پلاک و کف دست در همان فریم یا پنجرهٔ زمانی؛ در نسخهٔ فعلی مقایسه با رکورد تاریخی انجام نمی‌شود |

سناریو فقط نوع رخداد را مشخص می‌کند. هر سناریو می‌تواند چند component تشخیص داشته باشد.

## 3. Envelope عمومی رخداد

```json
{
  "eventId": "event-guid",
  "sequence": 18420,
  "payloadVersion": 1,
  "eventType": "PlateFaceMatched",
  "scenario": "PlateFaceAssociation",
  "occurredAtUtc": "2026-09-20T10:20:30.125Z",
  "receivedAtUtc": "2026-09-20T10:20:30.180Z",
  "source": {
    "serviceNodeId": "node-01",
    "cameraId": "camera-entrance",
    "cameraName": "Entrance",
    "taskId": "task-plate-face",
    "taskName": "Plate and face matching",
    "roiId": "roi-gate",
    "roiName": "Main Gate",
    "sourceFrameSequence": 991238,
    "sourceFrameCapturedAtUtc": "2026-09-20T10:20:30.090Z",
    "frameWidth": 1920,
    "frameHeight": 1080
  },
  "trigger": {
    "triggerId": "trigger-entrance-match",
    "triggerName": "Known vehicle entry",
    "matched": true,
    "cooldownApplied": false
  },
  "components": {
    "plate": { },
    "face": { },
    "association": { }
  },
  "artifacts": [ ]
}
```

## 4. اطلاعات مشترک هر detection component

هر component حداقل این اطلاعات را دارد:

```json
{
  "componentId": "component-guid",
  "kind": "Face",
  "status": "Accepted",
  "label": "Ali Ahmadi",
  "confidence": 0.94,
  "threshold": 0.80,
  "trackId": 12,
  "bounds": {
    "x": 820,
    "y": 220,
    "width": 160,
    "height": 190,
    "xNormalized": 0.427,
    "yNormalized": 0.203,
    "widthNormalized": 0.083,
    "heightNormalized": 0.176
  },
  "roiLocalBounds": {
    "x": 120,
    "y": 80,
    "width": 160,
    "height": 190
  },
  "model": {
    "name": "face_yunet_2023mar.onnx",
    "capability": "Face",
    "version": "deployment-version",
    "preprocessing": "None"
  }
}
```

مختصات هم در فضای فریم اصلی و هم در فضای ROI ارائه می‌شوند تا کلاینت مجبور به محاسبهٔ مجدد نباشد.

## 5. سناریوی `PlateOnly`

جزئیات پلاک باید شامل موارد زیر باشد:

```json
{
  "plate": {
    "componentId": "plate-component",
    "kind": "Plate",
    "status": "Accepted",
    "label": "12ا34567",
    "confidence": 0.92,
    "threshold": 0.35,
    "trackId": 44,
    "bounds": { },
    "plateText": "12ا34567",
    "plateConfidence": 0.92,
    "plateThreshold": 0.35,
    "isValidIranianPlate": true,
    "recognitionConfidence": 0.88,
    "recognitionModel": "ocr_crnn.onnx",
    "hasCharacterDetails": true,
    "characters": [
      {
        "index": 0,
        "symbol": "1",
        "classId": null,
        "confidence": 0.91,
        "bounds": { }
      },
      {
        "index": 1,
        "symbol": "2",
        "classId": null,
        "confidence": 0.89,
        "bounds": { }
      }
    ]
  }
}
```

`plateConfidence` و `plateThreshold` به کادر پلاک مربوط‌اند. `recognitionSource` منشأ متن را نشان می‌دهد. مقدار `Detector` یعنی مدل تشخیص پلاک حروف را خوانده است. `Ocr` برای مدل مستقل و `OcrFallback` برای زمانی است که مدل ترکیبی متن قابل‌اعتماد نداده و خوانش مستقل استفاده شده است. `recognitionModel` نام فایل مدلِ تولیدکنندهٔ شواهد است و `recognitionConfidence` امتیاز خوانش ثبت‌شده است. برای خوانش مستقیم آشکارساز، میانگین امتیاز نویسه‌ها محاسبه می‌شود و در صورت نبود نویسه صفر است. در OCR مستقل، `characters[].classId` تهی است. `bounds` برای نویسه‌ای که مختصات قابل انتساب به فریم ندارد نیز می‌تواند تهی باشد.

متن پلاک ایرانی الگوی دو رقم، یک حرف فارسی و پنج رقم را دارد. وقتی شواهد از OCR لاتین می‌آید، component شامل `plateAlphabet: "latin_plate"` و `isValidIranianPlate: false` است. پذیرش خوانش در هر دو الفبا با `status` (`Accepted` یا `Rejected`) مشخص می‌شود.

## 6. سناریوی `FaceRecognition`

وضعیت چهره باید بین detection و recognition تفاوت بگذارد:

```text
DetectionStatus:
  Rejected / Accepted

RecognitionStatus:
  NotAttempted
  Matched
  Unknown
  NoFaceDatabase
  RecognitionFailed
```

نمونه:

```json
{
  "face": {
    "componentId": "face-component",
    "kind": "Face",
    "status": "Accepted",
    "recognitionStatus": "Matched",
    "label": "Ali Ahmadi",
    "confidence": 0.94,
    "detectionThreshold": 0.80,
    "recognition": {
      "personId": "person-guid",
      "personNumber": 17,
      "name": "Ali Ahmadi",
      "isUnknown": false,
      "similarity": 0.88,
      "minimumSimilarity": 0.40,
      "matchedSampleId": "sample-guid",
      "databaseRevision": 31
    },
    "trackId": 12,
    "bounds": { },
    "landmarks": [
      { "name": "leftEye", "x": 0, "y": 0 },
      { "name": "rightEye", "x": 0, "y": 0 },
      { "name": "nose", "x": 0, "y": 0 },
      { "name": "leftMouth", "x": 0, "y": 0 },
      { "name": "rightMouth", "x": 0, "y": 0 }
    ],
    "model": { }
  }
}
```

برای چهرهٔ ناشناس:

```json
{
  "recognitionStatus": "Unknown",
  "recognition": {
    "personId": "unknown-person-guid",
    "personNumber": 42,
    "name": "Unknown #0042",
    "isUnknown": true,
    "similarity": 0.36,
    "minimumSimilarity": 0.40,
    "matchedSampleId": null
  }
}
```

در این حالت باید مشخص باشد که فرد واقعاً ناشناس تشخیص داده شده است، نه اینکه recognition اصلاً اجرا نشده باشد.

## 7. سناریوی `PalmRecognition`

component کف دست با کلید `palm` تولید می‌شود و علاوه بر فیلدهای عمومی، `recognitionStatus` و شیء `recognition` دارد. فیلدهای شناسایی آن با Face هم‌قرارداد هستند: `personId`، `name`، `personNumber`، `isUnknown`، `similarity`، `minimumSimilarity` و `matchedSampleId`. crop این component با artifact نوع `PalmCrop` ذخیره می‌شود.

## 8. سناریوی `PlateFaceAssociation`

در implementation فعلی association داخل `components.association` به‌صورت رکورد مستقل تولید نمی‌شود. وجود هم‌زمان کلیدهای `components.plate` و `components.face`، به‌همراه `source.associationType` و `source.associationAgeMs` نتیجهٔ ارتباط را نشان می‌دهد. نمونهٔ زیر قرارداد طراحی تکمیلی است و برای مصرف client فعلی باید با این قاعده تفسیر شود.

این سناریو دو detection مستقل و یک نتیجهٔ ارتباطی دارد:

```json
{
  "components": {
    "plate": { },
    "face": { },
    "association": {
      "status": "MatchedPreviousRecord",
      "plateComponentId": "plate-component",
      "faceComponentId": "face-component",
      "plateText": "12ا34567",
      "personId": "person-guid",
      "personName": "Ali Ahmadi",
      "isUnknownPerson": false,
      "associationConfidence": 0.91,
      "matchingPolicy": "SameVehicleRoiAndTimeWindow",
      "timeWindowSeconds": 10,
      "spatialRelation": {
        "sameRoi": true,
        "overlap": 0.62,
        "distancePixels": 340
      },
      "previousRecord": {
        "recordId": "association-record-guid",
        "firstSeenAtUtc": "2026-09-01T08:00:00Z",
        "lastSeenAtUtc": "2026-09-19T17:30:00Z",
        "evidenceEventId": "previous-event-guid",
        "historicalConfidence": 0.87
      }
    }
  }
}
```

مقادیر مجاز `association.status`:

| وضعیت | معنا |
| --- | --- |
| `MatchedPreviousRecord` | پلاک و چهره با رکورد قبلی تطبیق دارند |
| `NewAssociation` | هر دو معتبرند ولی ارتباط قبلی وجود ندارد |
| `Conflict` | پلاک و چهره با رکورد قبلی ناسازگارند |
| `UnknownFace` | پلاک دیده شده ولی چهره ناشناس است |
| `PlateOnly` | چهره برای association کافی نیست |
| `InsufficientQuality` | یکی از دو component کیفیت لازم را ندارد |
| `NoPreviousRecord` | تشخیص انجام شد ولی سابقه‌ای پیدا نشد |

## 9. رکورد ارتباطی قبلی

رکورد ارتباطی خودرو و شخص نباید داخل `People` یا `FaceSamples` قرار گیرد. این یک domain جداست:

```text
VehiclePersonAssociation
 ├── AssociationId
 ├── PlateTextNormalized
 ├── PersonId nullable
 ├── PersonNameSnapshot
 ├── IsUnknownPerson
 ├── FirstSeenAtUtc
 ├── LastSeenAtUtc
 ├── Confidence
 ├── Status
 └── EvidenceEventIds
```

این رکورد می‌تواند از eventهای معتبر ساخته یا توسط API/کاربر تأیید شود. event جدید باید هم نتیجهٔ جاری و هم reference رکورد قبلی را گزارش کند.

## 10. Artifactهای تصویری هر رخداد

برای هر event، بستهٔ artifactها می‌تواند شامل این موارد باشد:

| Artifact | محتوا |
| --- | --- |
| `FullFrameRaw` | فریم اصلی بدون Drawing؛ در مسیر فعلی برای اولین source frame ذخیره می‌شود |
| `AssociatedFrameRaw` | نوع پیش‌بینی‌شده برای فریم همراه در association زمانی |
| `FullFrameAnnotated` | فریم کامل همراه ROIها و کادرهای detection؛ در مسیر فعلی تولید نمی‌شود |
| `RoiRaw` | crop خام ROI؛ در مسیر فعلی تولید نمی‌شود |
| `RoiAnnotated` | crop ROI همراه Drawing محلی؛ در مسیر فعلی تولید نمی‌شود |
| `DetectionCrop` | crop دقیق component چهره |
| `FaceAlignedCrop` | crop aligned چهره، فقط اگر metadata مربوطه تولید شده باشد |
| `PlateCrop` | crop نهایی component پلاک |
| `PalmCrop` | crop نهایی component کف دست |
| `CharacterCrop` | crop یا image sheet characterها؛ در مسیر فعلی تولید نمی‌شود |

هر مشاهدهٔ جدید، `FullFrameRaw` و برش همان تشخیص را ذخیره می‌کند. نوع برش برای پلاک `PlateCrop`، برای چهره `DetectionCrop` و برای کف دست `PalmCrop` است. `FaceAlignedCrop` در صورت وجود تصویر هم‌تراز در metadata اضافه می‌شود. هنگام خواندن سناریو، سرویس descriptorهای مشاهده‌های مرتبط را با `detectionId` آن‌ها برمی‌گرداند، مگر اینکه پروفایل `includeArtifacts=false` داشته باشد. در یک association زمانی، شناسه و شمارهٔ فریم هر تصویر به مشاهدهٔ خودش تعلق دارد.

هر artifact:

```json
{
  "artifactId": "artifact-guid",
  "type": "PlateCrop",
  "contentType": "image/jpeg",
  "width": 640,
  "height": 360,
  "sourceFrameSequence": 991238,
  "sha256": "...",
  "sizeBytes": 48210,
  "retentionUntilUtc": "2026-10-20T10:20:30Z",
  "downloadUrl": "/api/v1/events/event-guid/artifacts/artifact-guid"
}
```

ثبت metadata قبل از نوشتن JPEG انجام می‌شود. اگر نوشتن تصویر شکست بخورد یا سرویس بین دو مرحله متوقف شود، رکورد می‌تواند بدون تصویر یا با بخشی از تصاویر در دسترس بماند.

## 11. Payload live، replay و Webhook

| مصرف‌کننده | پیام یا پاسخ | زمان تحویل |
| --- | --- | --- |
| پنل مدیریت با `SubscribeHistory` | `history` شامل رکورد تشخیص یا سناریو | بلافاصله پس از ثبت metadata. فهرست تصاویر می‌تواند خالی یا ناقص باشد. |
| همان اتصال مدیریت | `historyArtifacts` شامل `eventId`، `sequence` و `artifacts` | پس از مرحلهٔ تصاویر. کلاینت فهرست تصاویر همان رکورد را جایگزین می‌کند. |
| کلاینت با `Subscribe` | `detection` برای سناریوی مطابق اشتراک | پس از مرحلهٔ تصاویر. replay خارجی نیز از شمارهٔ سناریوهای آماده استفاده می‌کند. |
| Invocation | کار مربوط به سناریوی واجد شرایط | پس از پایان مرحلهٔ تصاویر در دسترس worker ارسال قرار می‌گیرد. [قرارداد Invocation](08-INVOCATIONS.md) |

پنل پس از اتصال مجدد می‌تواند آخرین descriptorهای ذخیره‌شده را از API تاریخچه بخواند. پایان مرحلهٔ تصاویر تضمین نمی‌کند که همهٔ JPEGها با موفقیت نوشته شده‌اند.

تصاویر جدید در `media/event-artifacts/yyyy-MM-dd/<eventId>/` ذخیره می‌شوند. نام پوشه تاریخ میلادی مشاهده در منطقهٔ زمانی سرویس است. آدرس دریافت تصاویر قدیمی و جدید از مسیر ثبت‌شده در رکورد به دست می‌آید.

خوانش‌های ناموفق پلاک در جدول `RejectedPlateDetections` در `events.db` ثبت می‌شوند. متن خام، علت رد و میزان اطمینان همراه با زمان، دوربین و مشخصات فریم ثبت می‌شود. فریم کامل و برش پلاک در `media/rejected-plate-artifacts/yyyy-MM-dd/<eventId>/` قرار می‌گیرند. ثبت با خوانش تازهٔ یک کادر پلاک پذیرفته‌شده آغاز می‌شود. بازهٔ جلوگیری از تکرار از تنظیم همان پردازش گرفته می‌شود و از زمان اولین ثبت حساب می‌شود. در این بازه، مشاهده‌های تکراری همان خودرو شمارنده و زمان آخرین مشاهده را به‌روز می‌کنند.

اگر پلاک‌خوان بخشی از پلاک را بخواند، نویسه‌های خوانده‌شده به ترتیب جایگاهشان در تصویر در متن خام ثبت می‌شوند. اگر پلاک‌خوان مستقل هیچ نویسه‌ای برنگرداند، نویسه‌های آشکارساز همان فریم در صورت وجود ثبت می‌شوند. پنل «خوانده نشد» را فقط برای متن خام خالی نمایش می‌دهد.

فهرست و جزئیات این رکوردها از `/api/v1/rejected-plates` و `/api/v1/rejected-plates/{eventId}` خوانده می‌شود. پنل برای ثبت و تکمیل تصاویر، پیام `rejectedPlate` را با همان شناسه دریافت می‌کند. ترتیب رکوردها و صفحه‌بندی این فهرست مستقل از تاریخچهٔ تشخیص‌های معتبر است.

رکورد آرشیو با `recordKind: "RejectedPlate"`، `eventType: "PlateRejected"` و `components.plate.status: "Rejected"` قابل شناسایی است. اتصال مدیریتی `SubscribeHistory` برای آن پیام کامل `rejectedPlate` دریافت می‌کند. بازخوانی پس از اتصال مجدد از REST آرشیو انجام می‌شود. سناریوها، پیام `detection` کلاینت و کارهای Invocation از مشاهدات پذیرفته‌شده ساخته می‌شوند.

سرویس تکرار را در محدودهٔ دوربین، ROI، وظیفه و نشست پردازش بررسی می‌کند. در بازهٔ cooldown ابتدا همان `trackId` تطبیق داده می‌شود. در نبود تطابق track، تطابق یکتای متن نرمال‌شده و هم‌پوشانی کادر با IoU حداقل ۰٫۴۰ نیز ممکن است. برای متن خالی، حداقل IoU برابر ۰٫۵۵ و فاصلهٔ زمانی از آخرین مشاهده حداکثر یک ثانیه است. دو track دارای شناسهٔ متفاوت با هم ادغام نمی‌شوند. با cooldown صفر، هر خوانش واجد شرایط رکورد خود را می‌سازد. در خوانش تکراری، متن و تصاویر اولین مشاهده باقی می‌مانند و `source.sightingCount`، `lastSeenAtUtc` و `lastSeenFrameSequence` در رکورد به‌روز می‌شوند. شمارندهٔ جدید با بازخوانی REST در دسترس است.

صفحهٔ «تشخیص نادرست» حذف یک رکورد، یک بازهٔ تاریخ یا کل آرشیو را همراه با تصاویر مربوطه در اختیار اپراتور می‌گذارد. برای حذف گروهی، پنل پس از تأیید اپراتور درخواست `POST /api/v1/rejected-plates/deletions` را با `scope: "all"` یا `scope: "range"` می‌فرستد. بازه بر پایهٔ زمان اولین ثبت است و هر دو مرز `fromUtc` و `toUtc` را دربر می‌گیرد. درخواست فقط رکوردهای موجود هنگام شروع عملیات را پوشش می‌دهد. شناسهٔ عملیات برای پیگیری پیشرفت و لغو آن از مسیر `/api/v1/event-deletions/{id}` استفاده می‌شود.

گزینهٔ «ثبت تشخیص‌های نادرست پلاک» در تنظیمات سرویس برای همهٔ دوربین‌ها اعمال می‌شود. مقدار پیش‌فرض `runtime.recordRejectedPlates` برابر `true` است. با ذخیرهٔ مقدار `false`، ثبت خوانش‌های ردشدهٔ جدید متوقف می‌شود. رکوردهایی که پیش از خاموش‌کردن ثبت شده‌اند، مرحلهٔ ذخیرهٔ تصاویر خود را کامل می‌کنند و در تاریخچه قابل مشاهده‌اند.

ثبت رکورد و عکس‌های تشخیص نادرست به خوانش تازه با متن ناقص، نویسهٔ خوانده‌نشده یا اطمینان پایین OCR محدود است. امتیاز کادر باید هم به آستانهٔ همان پردازش دوربین و هم به حداقل اطمینان کادر در تنظیمات ثبت تشخیص‌های نادرست برسد. پیش‌فرض آستانهٔ ثبت (`runtime.rejectedPlateMinimumBoxConfidence`) برابر ۰٫۸۰ است. خطای اجرای مدل و متن کامل و بااطمینانی که فقط قالب آن نامعتبر است، از ثبت کنار گذاشته می‌شوند.

مقدار `components.plate.rejectionReason` برای دو علت قابل ثبت `IncompleteText` و `LowRecognitionConfidence` است. با فعال بودن OCR تکمیلی، خوانش‌های موقت در انتظار فریم تازه وارد آرشیو نمی‌شوند. وقتی تصمیم نهایی رد باشد، تصویر و شمارهٔ فریم همراه آن تصمیم در آرشیو ثبت می‌شود.

برای eventهای کوچک، ارسال `DetectionCrop` به‌صورت multipart اختیاری است؛ Base64 برای فریم کامل توصیه نمی‌شود.

## 12. API artifact و association

APIهای فعال event عبارت‌اند از:

```text
GET /api/v1/events
GET /api/v1/events/{eventId}
GET /api/v1/events/{eventId}/artifacts
GET /api/v1/events/{eventId}/artifacts/{artifactId}
SignalR: /hubs/detections
```

پارامترهای `clientMode`، `faceRequired`، `plateRequired`، `palmRequired`،
`includeFace`، `includePlate`، `includePalm`، `includeUnknownFace`،
`includeUnknownPalm`، `windowMs`، `clientCooldownSeconds`، `clientCameraIds` و
`clientRoiIds` برای مصرف‌کننده‌ای که عمداً فیلتر connection-specific می‌خواهد در
`GET /api/v1/events` پشتیبانی می‌شوند. UI عمومی این پارامترها را ارسال نمی‌کند و
همهٔ رخدادهای تاریخچه را می‌خواند. association تاریخی خودرو/شخص و API مستقل آن
هنوز roadmap است.


## 13. معیار پذیرش قرارداد

- رخداد پلاک بدون نیاز به Face شامل فریم، ROI، پلاک، characterها و جزئیات مدل باشد.
- رخداد چهره مشخص کند detection موفق بوده، recognition اجرا شده یا نه، فرد ناشناس است یا به چه شخصی متصل شده است.
- رخداد پلاک/چهره reference هر دو component و نتیجهٔ association با رکورد قبلی را داشته باشد.
- فریم artifact با `sourceFrameSequence` به همان فریم تشخیص متصل باشد.
- قطع UI باعث حذف metadata یا artifact رخداد نشود، مشروط به retention.
- eventهای live و replay دقیقاً schema یکسان داشته باشند.
