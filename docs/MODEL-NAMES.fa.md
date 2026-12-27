# نام‌های نمایشی مدل‌ها و راهنمای تأخیردار

این سند مرجع نام‌گذاری انتخابگرهای فعلی وب و ویندوز است و تنظیمات دوربین،
ویرایشگر مقصد شناسایی، تنظیمات رنگ و پایش جایگاه را پوشش می‌دهد. نگاشت‌های JSON
منبع نام‌ها هستند؛ جدول‌های این سند باید با همان فایل‌ها هماهنگ بمانند.

## قرارداد نمایش

- متن عادی کمبو، نام مستعار فارسی یا انگلیسی است. نام فایل، نام الگوریتم، مسیر
  و جزئیات پیش‌پردازش در عنوان گزینه، زیرنویس یا راهنمای فوری قرار نمی‌گیرند.
- مدل ترکیبیِ کادر و نویسهٔ پلاک «پلاک‌خوان کامل»، مدل فقط کادر «پلاک‌یاب» و
  مدل مستقل خواندن متن «نویسه‌خوان» نامیده می‌شود.
- نسخه‌های INT8 عبارت «کم‌حجم» دارند؛ وضعیت «آزمایشی» مدل‌های مربوط حفظ می‌شود.
  این عنوان، نتیجهٔ سنجش سرعت یا تضمین دقت روی دوربین نیست.
- شمارهٔ نام‌ها ثابت است و با ترتیب catalog یا زبان رابط عوض نمی‌شود؛ شماره‌ها
  رتبهٔ دقت یا سرعت نیستند. «اشیایاب» برای مدل مشترک خودرو و شخص به‌کار می‌رود.
- مدل سفارشی یا ناموجود، اگر نگاشت شناخته‌شده نداشته باشد، عنوان عمومی همان
  قابلیت را می‌گیرد. در نام فایل سفارشیِ شامل `int8` نیز «کم‌حجم» افزوده می‌شود.
- نام‌های فنی جدول‌های زیر برای توسعه و پیکربندی‌اند. ستون اول نام منطقی با
  پسوند `.onnx` است؛ بستهٔ نصب‌شدهٔ متناظر، هم‌ریشه و با پسوند `.hshmodel` است.

## نگاشت کامل فارسی و انگلیسی

### پلاک و نویسه‌خوان

| نام منطقی در تنظیمات | فارسی | English |
| --- | --- | --- |
| `best.onnx` | پلاک‌خوان کامل ۱ | Full plate reader 1 |
| `best_416_static.onnx` | پلاک‌خوان کامل ۲ | Full plate reader 2 |
| `best_int8_qdq_experimental.onnx` | پلاک‌خوان کامل ۱ کم‌حجم (آزمایشی) | Full plate reader 1 Compact (Experimental) |
| `best_416_int8_qdq_experimental.onnx` | پلاک‌خوان کامل ۲ کم‌حجم (آزمایشی) | Full plate reader 2 Compact (Experimental) |
| `best_416_static_int8_dynamic.onnx` | پلاک‌خوان کامل ۴ کم‌حجم (آزمایشی) | Full plate reader 4 Compact (Experimental) |
| `EOS_IDR.onnx` | پلاک‌خوان کامل ۳ | Full plate reader 3 |
| `plate_yolo.onnx` | پلاک‌یاب ۱ | Plate finder 1 |
| `plate_yolo_fallback.onnx` | پلاک‌یاب ۲ | Plate finder 2 |
| `SH_plate_106_108.onnx` | پلاک‌یاب ۳ | Plate finder 3 |
| `ocr_crnn.onnx` | نویسه‌خوان ۱ | Character reader 1 |
| `ocr_cnn.onnx` | نویسه‌خوان ۲ | Character reader 2 |
| `chars_best_v26.onnx` | نویسه‌خوان ۳ | Character reader 3 |
| `chars_best_v26_int8.onnx` | نویسه‌خوان ۳ کم‌حجم | Character reader 3 Compact |
| `SH_ocr_fa_107_105.onnx` | نویسه‌خوان فارسی | Persian character reader |
| `SH_ocr_en_113_114.onnx` | نویسه‌خوان لاتین | Latin character reader |

`best_416_static_int8_dynamic` در کمبوی معمول تشخیص پلاکِ ویندوز فیلتر می‌شود،
اما نگاشت نام آن برای catalog وب و مقادیر موجود حفظ شده است. وجود نگاشت، مدل
فیلترشده را دوباره به فهرست ویندوز اضافه نمی‌کند.

### چهره

| نام منطقی در تنظیمات | فارسی | English |
| --- | --- | --- |
| `face_yunet_2023mar.onnx` | چهره‌یاب | Face finder |
| `face_yunet_2023mar_int8.onnx` | چهره‌یاب کم‌حجم | Face finder Compact |
| `face_recognition_sface_2021dec.onnx` | شناسایی چهره | Face identification |

### کف دست

| نام منطقی در تنظیمات | فارسی | English |
| --- | --- | --- |
| `palm_blazepalm_full.onnx` | کف‌دست‌یاب ۱ | Palm finder 1 |
| `rtmdet_nano_hand.onnx` | کف‌دست‌یاب ۲ | Palm finder 2 |
| `palm_ccnet.onnx` | شناسایی کف دست ۱ | Palm identification 1 |
| `palm_ppnet.onnx` | شناسایی کف دست ۲ | Palm identification 2 |

`palm_ppnet.hshmodel` بستهٔ اختیاری است و اکنون در پوشهٔ اصلی مدل‌های کف دست
موجود نیست. تعریف نام آن مدل را نصب نمی‌کند و گزینهٔ قابل اجرای تازه نمی‌سازد.

### تشخیص اشیا؛ خودرو و شخص

| نام منطقی در تنظیمات | فارسی | English |
| --- | --- | --- |
| `yolox_nano.onnx` | اشیایاب ۱ | Object finder 1 |
| `yolox_nano_640.onnx` | اشیایاب ۱ | Object finder 1 |
| `yolox_nano_960.onnx` | اشیایاب ۱ | Object finder 1 |
| `yolox_s.onnx` | اشیایاب ۲ | Object finder 2 |
| `yolox_s_960.onnx` | اشیایاب ۲ | Object finder 2 |
| `yolox_m.onnx` | اشیایاب ۳ | Object finder 3 |
| `yolox_m_960.onnx` | اشیایاب ۳ | Object finder 3 |

فهرست پایش جایگاه سه خانوادهٔ پایه را نشان می‌دهد. اندازهٔ ورودی در کنترل
جداگانه انتخاب می‌شود؛ بسته‌های اندازهٔ ۶۴۰ و ۹۶۰ نام نمایشی همان خانواده را
دارند و مدل مستقلی در کمبوی انتخاب خانواده نیستند. مقدار `inputSize=0` همچنان
به معنی استفاده از ورودی اصلی مدل است. [راهنمای پایش جایگاه](PARKING.fa.md).

### رنگ خودرو

| نام منطقی در تنظیمات | فارسی | English |
| --- | --- | --- |
| `vehicle-attributes-recognition-barrier-0039.onnx` | رنگ‌شناس ۱ | Color reader 1 |
| `vehicle-attributes-recognition-barrier-0042.onnx` | رنگ‌شناس ۲ | Color reader 2 |
| `PP-LCNet_x1_0_vehicle_attribute.onnx` | رنگ‌شناس ۳ | Color reader 3 |

## راهنمای نام اصلی با مکث ۱۰ ثانیه‌ای

این نمایش، استثنای صریحِ مورد درخواست کاربر بر ممنوعیت نمایش نام اصلی مدل‌هاست
و فقط به کمبوی مدل انتخاب‌شده محدود است:

1. ورود موس به کمبو، انتظار تازهٔ `10000` میلی‌ثانیه‌ای را شروع می‌کند. ماندن
   موس داخل همان کنترل کافی است؛ جابه‌جایی کوچک داخل آن زمان را از نو شروع نمی‌کند.
2. پیش از پایان انتظار، نام اصلی در tooltip، عنوان فوری یا راهنمای گزینه‌های
   فهرست وجود ندارد. در وب `aria-describedby` راهنما نیز تا نمایش ایجاد نمی‌شود.
3. پس از انتظار، فقط نام فایل انتخاب‌شده با پسوند فعلی آن نمایش داده می‌شود؛
   پوشه‌ها، نشانی مبدأ و بخش‌های query و fragment حذف می‌شوند. نام اصلی ترجمه
   نمی‌شود و در وب چپ‌به‌راست است.
4. خروج موس، کلیک یا بازکردن کمبو، تغییر انتخاب، استفاده از صفحه‌کلید و از دست
   رفتن تمرکز پنجره، انتظار یا نمایش را لغو می‌کند. ورود بعدی، حتی پس از یک
   نمایش موفق، دوباره به انتظار کامل ۱۰ ثانیه‌ای نیاز دارد.
5. در وب، اسکرول، تغییر اندازه/وضعیت صفحه و unmount نیز راهنما و زمان‌سنج را
   پاک می‌کنند؛ لمس، نام اصلی را آشکار نمی‌کند. راهنما در portal نمایش داده
   می‌شود تا ناحیهٔ اسکرول آن را قطع نکند.
6. در ویندوز، مخفی/غیرفعال‌شدن کنترل و بستن فرم هم نمایش را لغو و منابع آن را
   آزاد می‌کنند. پس از آشکارشدن، راهنمای بومی حداکثر ۱۵ ثانیه نمایش داده می‌شود؛
   وب تا رویداد لغو، زمان خودکار جداگانه‌ای برای بستن ندارد.
7. «بدون مدل» در پایش جایگاه نام اصلی و tooltip ندارد. تغییر تب یا ذخیرهٔ
   تنظیمات، نام مستعار را وارد مقدار انتخاب‌شده نمی‌کند.

این استثنا نمایش نام الگوریتم‌ها، مشخصات ورودی، معماری یا دیگر جزئیات داخلی
در متن عادی رابط را مجاز نمی‌کند. مشخصات ورودی و پیش‌پردازش رنگ و متن‌های
توضیحی قدیمی کنار مدل از رابط حذف شده‌اند؛ وضعیت کوتاه موجودنبودن مدل حفظ شده است.

## مقدار تنظیمات و API

نام مستعار، متن گزینه است و مقدار انتخاب‌شده همان نام یا شناسهٔ اصلی باقی می‌ماند:

| کاربرد | فیلد فنی حفظ‌شده |
| --- | --- |
| کادر/مدل ترکیبی پلاک | `PlateProcessingOptions.ModelFile` |
| نویسه‌خوان مستقل | `PlateProcessingOptions.CharacterModelFile` |
| تشخیص/شناسایی چهره | `FaceProcessingOptions.ModelFile` / `RecognitionModelFile` |
| تشخیص/شناسایی کف دست | `PalmProcessingOptions.DetectorModelFile` / `RecognitionModelFile` |
| مقصد شناسایی مستقل | `RecognitionDefinition.ModelFile` |
| رنگ و خودروی متناظر پلاک | `VehicleColorSettings.ModelFile` / `VehicleDetectorModelFile` |
| پایش جایگاه | `ParkingCamera.Model` و `InputSize`؛ در JSON: `model` و `inputSize` |

`GET /api/v1/service/models` همچنان `name`، `relativePath`، `capability` و
metadata اصلی را برمی‌گرداند. نام فارسی/انگلیسی به پاسخ API افزوده نشده است و
کلاینت باید مقدار اصلی مدل را ذخیره کند؛ برای مثال «رنگ‌شناس ۱» به مقدار
`vehicle-attributes-recognition-barrier-0039.onnx` مربوط است. تغییر زبان یا
عنوان، نیاز به migration تنظیمات، تغییر فایل مدل یا تغییر API ندارد.
[قرارداد API](service/04-API.md).

فیلتر کمبو به قابلیت مربوط محدود می‌ماند و هرگز به کل catalog برنمی‌گردد.
مقدار فعلیِ خارج از catalog در `ModelSelect` حفظ می‌شود و عنوان شناخته‌شده یا
عمومی می‌گیرد؛ این کار معتبر یا نصب‌بودن آن مدل را تضمین نمی‌کند. انتخابگر
پایش جایگاه، رفتار قبلیِ گزینهٔ خالی را حفظ می‌کند.

## منبع نگاشت و نقاط اتصال

| منبع | مصرف‌کننده |
| --- | --- |
| [plate-model-names.json](../HshDetectionEngin.Abstractions/Models/plate-model-names.json) | مدل‌های پلاک و OCR |
| [face-model-names.json](../HshDetectionEngin.Abstractions/Models/face-model-names.json) | مدل‌های چهره |
| [palm-vehicle-model-names.json](../HshDetectionEngin.Abstractions/Models/palm-vehicle-model-names.json) | کف دست، اشیا و رنگ؛ همراه `capability` |
| [ModelDisplayNames.cs](../HshDetectionEngin.Abstractions/Models/ModelDisplayNames.cs) | نقطهٔ ورود عمومی نام‌ها در ویندوز؛ توابع اختصاصی پلاک/چهره حفظ شده‌اند |
| [modelNames.ts](../DetectionManagerUi/src/modelNames.ts) | نقطهٔ ورود عمومی نام‌ها در وب |
| [ModelComboBoxNames.cs](../HshVisionLab/ModelComboBoxNames.cs) | قالب‌بندی کمبو بدون جایگزین‌کردن stringهای اصلی |
| [DelayedModelToolTip.cs](../HshVisionLab/DelayedModelToolTip.cs) | زمان‌سنج و لغو راهنمای ویندوز |
| [useDelayedModelTooltip.tsx](../DetectionManagerUi/src/useDelayedModelTooltip.tsx) | زمان‌سنج، لغو و نمایش راهنمای وب |

JSONها در Abstractions به‌صورت resource قرار می‌گیرند و وب همان فایل‌ها را در
زمان ساخت وارد می‌کند. پس از تغییر نگاشت، خروجی وب و ویندوز را دوباره بسازید.
نام‌ها را با جست‌وجو/جایگزینی در تنظیمات یا تغییر نام بسته‌ها اصلاح نکنید.
برای مدل تازه، نصب بسته، capability و قرارداد ورودی/خوانش/رنگ باید مستقل از
نام مستعار درست باشند؛ اضافه‌کردن یک ردیف نگاشت، catalog مدل نصب‌شده نمی‌سازد.

این تغییر فقط در لایهٔ نمایش است: مسیر دریافت مستقیم FFmpeg، decoder
تک‌رشته‌ای، مالکیت جدیدترین فریم و تعداد اجرای مدل یا sessionها را عوض نمی‌کند.

## بررسی تغییرات

از ریشهٔ مخزن، ساخت ویندوز و بررسی کمبوها را انجام دهید. این بررسی به ویندوز
و وابستگی‌های نصب‌شدهٔ پروژه نیاز دارد:

```powershell
dotnet build HshVisionLab/HshVisionLab.csproj --artifacts-path .codex-build/verify --disable-build-servers -m:1 -p:NuGetAudit=false
& ./tests/ModelTooltip.Checks.ps1
```

ساخت و آزمون‌های موجود وب:

```powershell
Set-Location DetectionManagerUi
npm run build
node --test --test-reporter=dot tests/*.test.mjs
```

برای آزمون رفتار واقعی React و DOM، در یک ترمینال داخل `DetectionManagerUi`
صفحهٔ محلی آزمایش را اجرا کنید:

```powershell
node node_modules/vite/bin/vite.js --host 127.0.0.1 --port 5183 --strictPort
```

در ترمینال دیگری، باز هم داخل `DetectionManagerUi`:

```powershell
node tests/run-model-tooltip-browser.mjs
```

این runner با مرورگر Chromium نصب‌شده، پروفایل آزمایشی جداگانه و صفحهٔ محلی
کار می‌کند و به سرویس، دوربین یا نشست مرورگر کاربر وصل نمی‌شود. فقط زمان‌سنج
مکث شبیه‌سازی می‌شود؛ نمایش و رویدادهای کنترل واقعی‌اند. بررسی‌ها شامل مرز
۹۹۹۹/۱۰۰۰۰ میلی‌ثانیه، لغو/ورود دوباره، تغییر مدل، لمس، بستن صفحه، دو زبان،
نسخه‌های ورودی و حفظ مقدار اصلی انتخاب هستند. در آخرین اجرای پیاده‌سازی، ۷۰
آزمون وب و ۱۸۶ بررسی مرورگر موفق بودند؛ بررسی ویندوز نیز نام‌های محلی‌شده،
انتخاب اصلی، حالت خالی و آزادسازی زمان‌سنج را تأیید کرد. این تعدادها گزارش
همان اجرا هستند و تعداد ثابتی در قرارداد محصول محسوب نمی‌شوند.

پس از توقف سرور آزمون، از ریشهٔ مخزن ابتدا پیش‌نمایش پاک‌سازی را ببینید و سپس
اعمال کنید؛ پوشهٔ `bin` برنامه یا داده‌های دوربین را به‌صورت بازگشتی پاک نکنید:

```powershell
& ./HshDetectionEngin.Tools/Clean-Workspace.ps1
& ./HshDetectionEngin.Tools/Clean-Workspace.ps1 -Apply
```
