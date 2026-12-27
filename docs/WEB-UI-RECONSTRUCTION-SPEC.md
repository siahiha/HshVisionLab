# مشخصات مرجع بازسازی UI وب

این سند قرارداد بصری و رفتاری `DetectionManagerUi` است. هدف آن این است که یک
پیاده‌سازی مستقل، با مطالعهٔ همین سند و بدون حدس‌زدن از روی UI قدیمی WinForms،
به رفتار و ظاهر فعلی وب نزدیک شود. در اختلاف بین این سند و هر سند قدیمی‌تر،
کد منبع فعلی ملاک است.

## ۱. منبع حقیقت و محدوده

منبع حقیقت UI این فایل‌ها هستند:

| فایل | چیزی که باید از آن خوانده شود |
| --- | --- |
| `DetectionManagerUi/src/App.tsx` | درخت کامپوننت‌ها، routeها، متن‌ها، state و رفتار کلیک/ذخیره |
| `DetectionManagerUi/src/api.ts` | مسیرهای HTTP و شکل درخواست‌های UI |
| `DetectionManagerUi/src/hooks.ts` | polling، cache، mutation و SignalR |
| `DetectionManagerUi/src/types.ts` | مدل دادهٔ TypeScript |
| `DetectionManagerUi/src/modelNames.ts` و فایل‌های `*-model-names.json` در Abstractions | نگاشت نام فنی به عنوان فارسی/انگلیسی مدل |
| `DetectionManagerUi/src/useDelayedModelTooltip.tsx` و `modelTooltip.css` | زمان انتظار، لغو و نمایش راهنمای نام اصلی مدل |
| `DetectionManagerUi/src/styles.css` | layout، اندازه‌ها، breakpointها و ظاهر |
| `DetectionManagerUi/src/theme.ts` و `theme.css` | انتخاب تم و رنگ‌های تم روز |
| `DetectionManagerUi/src/RejectedPlates.tsx` و `RejectedPlateImage.tsx` | آرشیو پلاک‌های ردشده، حذف و نمایش تصاویر |
| `DetectionManagerUi/src/ParkingPage.tsx`، `ParkingMap.tsx` و `parking.ts` | پیش‌نویس پایش، نقاط اصلی/فرعی، انتخاب و ویرایش و درخواست‌های پارکینگ |
| `DetectionManagerUi/src/ParkingDiscoveryDialog.tsx`، `parkingLiveFrames.ts` و `useParkingDiscoveryImage.ts` | ورودی تعریف خودکار، خواندن جریان JPEG/JSON و نمایش تصویر بدون صف |
| `HshDetectionService/ParkingApi.cs`، `ParkingDiscoveryStream.cs` و `ParkingSpotStatusApi.cs` | قراردادهای واقعی HTTP پایش و تعریف خودکار |
| `HshDetectionService/ServiceApi.cs` | endpointهای واقعی سرویس و catalog مدل‌ها |

این سند مربوط به وب مستقل است. `DetectionManagerUi` فقط به
`HshDetectionService` متصل می‌شود و هیچ ارتباطی با process یا runtime
`HshVisionLab` ندارد. `README.md`، `docs/ARCHITECTURE.md` و
`docs/REBUILD_GUIDE.md` علاوه بر وب، رفتار مستقل برنامهٔ WinForms را نیز شرح می‌دهند؛
عبارت‌هایی مثل `CameraManagerForm`، `DockStyle`، دکمهٔ حذف بالای tile و نوار
زبان، به‌طور خودکار به وب تعمیم داده نمی‌شوند.

### ۱.۱ قانون سراسری متن‌های رابط کاربری

این قانون برای تمام نسخه‌ها، صفحه‌ها و پنجره‌های برنامه، از جمله وب، ویندوز و موبایل، در همهٔ زبان‌های پشتیبانی‌شده از جمله فارسی و انگلیسی الزامی است و بر نمونه‌های قدیمی متن رابط در مستندات مقدم است:

- هیچ متن قابل‌مشاهده‌ای نباید منطق پردازش داخلی، جزئیات کد، شناسه‌های برنامه‌نویسی، معماری سیستم، زبان برنامه‌نویسی، فناوری و نسخهٔ اجرای برنامه یا نام اصلی مدل‌ها و الگوریتم‌ها و نام فایل مدل را نمایش دهد. این محدودیت شامل منوها، عنوان‌ها، پاورقی، راهنماها، وضعیت‌ها، خطاها و فهرست انتخاب مدل نیز هست.
- نام مدل‌ها در رابط باید نام نمایشی کاربرپسند و ترجمه‌شده باشد. نام اصلی، مسیر فایل و شناسهٔ انتخاب در پیاده‌سازی داخلی حفظ می‌شوند؛ قرارداد API و مقدار ذخیره‌شده برای تغییر متن نمایشی نباید تغییر کند.
- استثنای صریحِ مورد درخواست کاربر، tooltip کمبوی مدل انتخاب‌شده پس از ۱۰ ثانیه مکث تازهٔ موس است: فقط نام اصلیِ فایل، بدون مسیر و پارامترهای نشانی، نمایش داده می‌شود. هیچ عنوان فوری یا راهنمای نام اصلی روی گزینه‌ها وجود ندارد. خروج موس، کلیک، تغییر مدل یا خروج از صفحه/پنجره، راهنما و انتظار آن را لغو می‌کند. این استثنا نمایش سایر جزئیات فنی را مجاز نمی‌کند. [مرجع کامل نام‌ها و راهنما](MODEL-NAMES.fa.md).
- متن‌ها فقط اطلاعات موردنیاز کاربر برای انجام کار را بیان کنند. جزئیات فنی در مستندات توسعه و گزارش‌های تشخیصی داخلی نگه‌داری شوند؛ خطاهای رابط به زبان ساده و با راهنمای اقدام مناسب نمایش داده شوند.

## ۲. قرارداد کلی ظاهر

رابط وب تم روز و شب دارد. در اولین بازدید تم شب فعال است. انتخاب بعدی در `localStorage` با کلید `hsh-vision-theme` ذخیره و پیش از نمایش رابط در `data-theme` اعمال می‌شود.
جهت نام‌های نمایشی مدل تابع زبان رابط است: فارسی راست‌به‌چپ و انگلیسی
چپ‌به‌راست. نام اصلی در tooltip تأخیردار چپ‌به‌راست است. نشانی‌ها، confidence
و زمان‌ها در کنترل‌هایی که `dir="ltr"` دارند چپ‌به‌راست باقی می‌مانند.

ساختار ثابت shell:

```text
app-shell
└─ app-body
   ├─ sidebar                       عرض 248px در دسکتاپ
   └─ main-area
      ├─ topbar                     ارتفاع 56px
      └─ page-content               حداکثر عرض 1660px، padding 27/30/58px
```

`window-titlebar` در نسخهٔ فعلی وجود ندارد؛ shell مستقیماً با `app-body` شروع
می‌شود. صفحه از جریان عادی مرورگر استفاده می‌کند و اجزایی مثل جدول‌ها، لیست‌ها
و گریدها در صورت نیاز می‌توانند اسکرول داخلی داشته باشند.

### ۲.۱ توکن‌های بصری نهایی

در `styles.css` یک theme اولیه وجود دارد، اما بلوک `Windows desktop shell` در
ادامهٔ همان فایل theme شب را تعیین می‌کند. برای بازسازی تم شب، مقادیر نهایی
زیر را استفاده کنید:

```text
body background: #111214 با radial-gradient آبی در بالا-راست
surface: #1d1e20
surface-2: #242527
surface-3: #2b2d30
surface-hover: #323438
primary: #4cc2ff / primary-strong: #0078d4
green: #6ccb8d / amber: #f8c36b / red: #ff7b84
font: Segoe UI Variable Text, Segoe UI, Vazirmatn, Tahoma
panel: linear-gradient(145deg, rgba(35,36,38,.98), rgba(29,30,32,.98))
panel border radius: 7px
button radius: 4px
```

در تم روز، `theme.css` پس‌زمینهٔ صفحه را به `#f3f6fa`، سطح پنل‌ها را به سفید و رنگ اصلی را به `#0879c9` تغییر می‌دهد. فضای نمایش تصویر و نشانه‌های روی ویدئو در هر دو تم کنتراست خود را حفظ می‌کنند.

### ۲.۲ sidebar

sidebar شامل این ترتیب است:

1. نشان برنامه با آیکون Zap، نام «سرویس تشخیص» و عبارت «شرکت علم و صنعت نوید»؛
2. برچسب `محیط مدیریت سرویس`؛
3. navigation با routeها و متن دقیق زیر؛
4. footer اتصال با نقطهٔ سبز/زرد و متن وضعیت سرویس.

| مسیر | متن ناوبری | active rule |
| --- | --- | --- |
| `/` | `نمای کلی` | فقط مسیر دقیق `/` |
| `/cameras` | `مدیریت دوربین‌ها` | مسیر و زیرمسیرهای آن |
| `/parking` | `پایش جایگاه` | صفحهٔ رصد پارکینگ |
| `/faces` | `مدیریت افراد` | مسیر و زیرمسیرهای آن |
| `/events` | `تاریخچه تشخیص` | `/events` و `/events/:eventId` |
| `/rejected-plates` | `تشخیص نادرست` | فهرست و `/rejected-plates/:eventId` |
| `/triggers` | `تریگرها و کلاینت‌ها` | مسیر و زیرمسیرهای آن |
| `/invocations` | `فراخوانی‌ها` | مسیر و زیرمسیرهای آن |
| `/settings` | `تنظیمات سرویس` | مسیر و زیرمسیرهای آن |

وقتی `service.status.ready` درست باشد، کنار route نمای کلی یک pulse سبز دیده
می‌شود. footer در حالت آماده `سرویس آماده و متصل` و در غیر این صورت
`سرویس نیازمند بررسی` را نشان می‌دهد.

### ۲.۳ topbar

نوار بالا عنوان «سرویس تشخیص»، آیکون Server و نام صفحهٔ فعلی را دارد. دکمهٔ خورشید/ماه تم را عوض می‌کند و دکمهٔ فارسی/انگلیسی زبان و جهت چیدمان را تغییر می‌دهد. در موبایل دکمهٔ Menu اضافه می‌شود. سمت دیگر یک
`service-chip` با نقطهٔ وضعیت و `Node <هشت کاراکتر اول serviceNodeId>` و avatar
حرف `H` قرار دارد.

در عرض حداکثر 820px sidebar به drawer ثابت از سمت راست تبدیل می‌شود، scrim نشان
داده می‌شود و دکمهٔ بستن داخل brand قرار می‌گیرد. در عرض حداکثر 500px service
chip مخفی می‌شود.

## ۳. route اصلی و داشبورد

### ۳.۱ ساختار دقیق `/`

داشبورد به همین ترتیب render می‌شود:

1. `dashboard-commandbar` در ابتدای صفحه؛
2. `hero-card`؛
3. `stats-grid` با چهار کارت؛
4. `dashboard-live-layout` با دو ستون؛
5. `dashboard-runtime-grid` در زیر دو ستون بالا.

commandbar عنوان `مرکز کنترل دوربین‌ها` و زیرعنوان `نمای شبکه و کنترل سریع
سرویس` دارد و اکشن‌های آن دقیقاً این‌ها هستند:

| متن | رفتار |
| --- | --- |
| `نمای شبکه` | دکمهٔ ظاهری/soft؛ action جداگانه ندارد |
| `شروع همه` | همهٔ دوربین‌های متوقف را start می‌کند |
| `توقف همه` | همهٔ دوربین‌های درحال اجرا را stop می‌کند |
| `تازه‌سازی` | فقط فهرست دوربین‌ها را refetch می‌کند |
| `تنظیمات` | به `/settings` می‌رود |

در hero، badge `سرویس آنلاین` یا `در انتظار سرویس`، عنوان
`مرکز مدیریت تشخیص`، متن توضیحی، تعداد دوربین، `Sequence #...` و تعداد افراد
مدیریت افراد نمایش داده می‌شود. چهار stat card عبارت‌اند از:
`دوربین‌های فعال`، `رخدادهای پایدار`، `افراد مدیریت‌شده` و `میانگین inference`.

### ۳.۲ دیوار دوربین و پنل تشخیص

`dashboard-live-layout` در دسکتاپ `grid-template-columns:
minmax(0, 1fr) minmax(0, 335px)` دارد؛ ستون دوربین در سمت چپ و پنل تشخیص در
سمت راست است. `DetectionHistoryPanel` نیز `max-width: 335px` دارد تا فضای
اصلی برای دیوار دوربین باقی بماند. در عرض 820px یا کمتر، دو بخش زیر هم قرار
می‌گیرند و پنل تشخیص عرض کامل می‌گیرد. بنابراین پنل تشخیص نباید با یک کارت
متنی ساده یا پنل تاریخچهٔ جداگانه جایگزین شود.

سمت چپ `dashboard-workspace` است:

- عنوان عادی: `نمای زندهٔ همهٔ دوربین‌ها`؛
- دکمهٔ `مدیریت دوربین‌ها` به `/cameras`؛
- `camera-wall` با حداکثر ۶ tile در هر صفحه؛ صفحه‌بندی با دکمه‌های `قبلی` و
  `بعدی` و شمارندهٔ بازهٔ نمایش داده می‌شود. دوربین‌های صفحات دیگر mount
  نمی‌شوند تا sessionهای تصویری آن‌ها فعال نماند؛
- برای 1 تا 4 tile تعداد ستون متناسب با تعداد tile است و برای 5 یا 6 tile در
  دسکتاپ سه ستون استفاده می‌شود؛
- برای 0 دوربین، Empty با عنوان `دوربینی تعریف نشده` نمایش داده می‌شود.

«پنل تشخیص» سه حالت «تریگر ها»، «پردازش» و «تشخیص نادرست» دارد. هر حالت ۲۵ رکورد اخیر همان نوع را، به ترتیب نزولی شماره، نشان می‌دهد. کلید `hsh-dashboard-detection-mode` حالت انتخابی را در مرورگر حفظ می‌کند. «همه» فهرست کامل همان نوع را باز می‌کند. انتخاب کارت تریگر یا پردازش به جزئیات آن در `/events/:eventId` و انتخاب پلاک ردشده به `/rejected-plates/:eventId` می‌رود.

کارت پردازش برش و نتیجهٔ هر مؤلفه را نشان می‌دهد. در کارت تریگر، تصویر مؤلفهٔ اصلی بزرگ‌تر از تصاویر همراه است. کارت پلاک ردشده متن خام OCR و اطمینان آن را نشان می‌دهد. علت رد در جزئیات کارت هنگام قرارگرفتن نشانگر یا فوکوس دیده می‌شود. تا زمان آماده‌شدن تصویر، آیکون متناسب با نوع مؤلفه دیده می‌شود.

### ۳.۳ وضعیت runtime داشبورد

در زیر `dashboard-live-layout` یک پنل واقعی با عنوان `وضعیت runtime` وجود دارد؛
این پنل نباید از بازسازی حذف شود. زیرعنوان آن
`منبع، فریم، inference و فریم‌های حذف‌شده` است و برای حداکثر پنج دوربین ردیف
نمایش می‌دهد. هر ردیف نام دوربین، نقطهٔ وضعیت و یکی از این دو مقدار را دارد:

- دوربین فعال: `<FPS> FPS · <inferenceMs> ms`؛
- دوربین متوقف: `متوقف`.

## ۴. tile دوربین و نمای متمرکز

### ۴.۱ CameraTile

هر tile شامل تصویر، نوار ابزار بالایی و shade پایینی است. tile در حالت فعال
border-top سبز و در حالت متوقف border-top زرد دارد. تصویر حدود 184px ارتفاع
دارد و object-fit آن cover است.

نوار بالای هر tile فقط این کنترل‌ها را دارد:

1. Start/Stop با tooltip `شروع دوربین` یا `توقف دوربین`؛
2. ویرایش با tooltip `ویرایش دوربین` و navigation به
   `/cameras?camera=<id>`؛
3. ذره‌بین/نمای کامل با tooltip `نمای تمام‌صفحه و ROI`.

در tile وب فعلی دکمهٔ Delete وجود ندارد. حذف دوربین فقط باید در جایی مستند شود
که واقعاً در کد وب برای آن control وجود دارد؛ `api.deleteCamera` در API تعریف
شده، اما در کد فعلی صفحهٔ وب دکمهٔ قابل مشاهدهٔ حذف دوربین render نمی‌شود.

تصویر tile از `CompositeWebRtcStream` می‌آید و فقط برای دوربین فعال و در حال
اجرا، صفحهٔ visible و tile داخل viewport روشن می‌شود. ابعاد CSS محل نمایش
بدون ضرب در `devicePixelRatio` به سرویس می‌رود؛ resize همان session را به‌روز
می‌کند. نوع دریافت RTSP انتخابی نیست؛ موتور مستقیماً با FFmpeg، یک thread
decoder و نگه‌داری جدیدترین فریم می‌خواند. قرارداد مشترک همهٔ نماهای زنده در
بخش ۱۲.۲ آمده است.

### ۴.۲ کلیک ذره‌بین: حالت view مستقل

در Dashboard، هم کلیک روی تصویر و هم دکمهٔ ذره‌بین state
`focusedCameraId` را تنظیم می‌کند و `CameraFocusWorkspace` را در همان پنل
میانی جایگزین wall می‌کند. این modal جداگانه نیست و پنل تشخیص سمت راست همچنان
در کنار آن باقی می‌ماند.

حالت اولیه همیشه `view` است؛ ورود به نمای متمرکز نباید خودکار حالت edit باشد.
سرصفحهٔ آن این موارد را دارد:

- `بازگشت به همهٔ دوربین‌ها`؛
- نام دوربین و وضعیت `در حال دریافت`/`متوقف`؛
- `شروع` یا `توقف`؛
- `ذخیره تنظیمات` که فقط در `roiMode === view` فعال است.

پایین تصویر، ROIهای موجود به‌صورت tab با نام و تعداد نقطه دیده می‌شوند. در
حالت `view` این سه ابزار نمایش داده می‌شوند:

- `ویرایش ROI`؛
- `ROI جدید`؛
- `حذف ROI`.

`ویرایش ROI` یک clone از ROI انتخاب‌شده می‌سازد و به edit می‌رود. `ROI جدید`
یک ROI با نام `ROI N`، فعال و بدون نقطه می‌سازد و به new می‌رود. حذف با تأیید
`window.confirm` انجام می‌شود و حذف فوری از draft است.

در حالت edit یا new فقط این ابزارها نمایش داده می‌شوند:

- `ذخیره ROI`؛
- `لغو`؛
- متن راهنما برای افزودن نقطه.

ذخیره ROI حداقل سه نقطه می‌خواهد، draft دوربین را اعتبارسنجی می‌کند و سپس
`PUT /api/v1/cameras/{id}` می‌فرستد. کلیک روی تصویر به انتهای polygon نقطهٔ
نرمال‌شدهٔ `0..1` اضافه می‌کند. دکمهٔ Undo آخرین نقطه را حذف می‌کند.

### ۴.۳ CameraFullscreen غیرفعال

`CameraFullscreen` در `App.tsx` برای مسیر/کامپوننتی قدیمی باقی مانده اما در
درخت فعلی Dashboard استفاده نمی‌شود؛ `onFullscreen` فعلی به
`setFocusedCameraId` وصل است. بازسازی UI فعال باید `CameraFocusWorkspace` را
مبنای نمای ذره‌بین قرار دهد، نه کامپوننت بلااستفادهٔ modal.

## ۵. صفحهٔ دوربین‌ها `/cameras`

صفحهٔ `Cameras` در نوار بالایی breadcrumb خود را دارد و ردیف بالایی صفحه فقط
اکشن `افزودن دوربین` را نگه می‌دارد؛ عنوان و توضیح تکراری `PageHead` نمایش داده
نمی‌شود.

در حالت عادی، layout دو ستون با عرض ستون فهرست 285px (در override نهایی CSS
270px) و محتوای باقی‌مانده است:

- ستون فهرست: عنوان `دوربین‌ها`، تعداد منبع تصویر، جست‌وجوی `جست‌وجوی دوربین`
  و ردیف‌های دوربین با نام، FPS/inference یا `متوقف` و status dot؛
- ستون editor: اگر دوربین انتخاب نشده باشد placeholder
  `یک دوربین را انتخاب کنید`؛ در غیر این صورت `CameraEditor`.

فرم افزودن، `نام`، `Source URL` با placeholder `rtsp://... یا 0` و دکمه‌های
`انصراف` و `ساخت دوربین` دارد. تا وقتی نام یا source خالی است ساخت غیرفعال
است.

### ۵.۱ CameraEditor

سرصفحهٔ editor نام، source، وضعیت و دکمهٔ Start/Stop و `ذخیره تغییرات` دارد.
اگر license معتبر نباشد error box با پیام runtime نمایش داده می‌شود. تب‌ها
دقیقاً این سه موردند:

1. `پیش‌نمایش و Drawing`؛
2. `مشخصات دوربین`
3. `پردازش‌ها`

در تب preview، دو ستون وجود دارد: live panel و `وضعیت لحظه‌ای`. برای
`status.canWhep=true` عنوان تصویر `پخش زندهٔ کم‌تأخیر` و زیرعنوان
`WebRTC · استریم پردازش‌شده با ROI، کادرها و نتایج تشخیص` است. این قابلیت برای
source معتبر RTSP و فعال اعلام می‌شود؛ در حال اجرا بودن دوربین، `RoiCanvas`
از `CompositeWebRtcStream` استفاده می‌کند. برای sourceهای دیگر عنوان
`آخرین فریم کامپوزیت‌شده` و زیرعنوان
`ROI و Drawing روی آخرین تصویر سرویس رسم می‌شوند.` است. همین تب دکمهٔ
`ROI جدید` و `حذف ROI` را دارد.

`RuntimePanel` مقادیر `نرخ دریافت`، `زمان inference`، `رزولوشن`، `ROI / task`،
`pipeline فعال` و `Dropped frames` را نشان می‌دهد.

تفاوت مهم با نمای متمرکز این است که `CameraEditor` در تب preview،
`RoiCanvas` را با مقدار پیش‌فرض `editable=true` render می‌کند؛ یعنی کلیک روی
تصویر در این تب مستقیماً نقطه به ROI draft اضافه می‌کند. کنترل‌های صریح view/edit
و ذخیره/لغو مربوط به `CameraFocusWorkspace` داشبورد هستند.

### ۵.۲ پایش جایگاه `/parking`

در نمای رصد فارسی، فهرست دوربین‌ها سمت راست است. دوربین می‌تواند خودرو یا انسان را رصد کند. با تیک نمایش روشن و وجود جایگاه، کادر آخرین بررسی معتبر زمانی رسم می‌شود که حداقل یک نقطهٔ اصلی یا فرعی درون یا روی مرز آن باشد؛ در دوربین بدون جایگاه و حالت تعریف/ویرایش، همهٔ کادرها نمایش داده می‌شوند. فیلتر رسم، قاعدهٔ انتساب وضعیت نیست. نقطه‌های پُر و خالی هم‌اندازه و قرمز/سبزند.

کلیک تکی نقطه یا نام در رصد فقط آن جایگاه و نقاط فرعی‌اش را انتخاب می‌کند؛ دابل‌کلیک وارد ویرایش می‌شود. در ویرایش، تصویر ثابت و فرم نام کنار نقطه باز است؛ جابه‌جایی نقطهٔ اصلی، مختصات مطلق نقاط فرعی را جابه‌جا نمی‌کند. صفر تا هشت نقطهٔ فرعی قابل ذخیره‌اند؛ یک نقطهٔ فرعی به‌تنهایی تصمیم اکثریت را فعال نمی‌کند. نوار پایین ذخیره/انصراف دارد و `ParkingSessionProvider` انتخاب و پیش‌نویس را در جابه‌جایی صفحه‌ها نگه می‌دارد. در چیدمان فعلی، ایجاد/ویرایش/حذف دوربین کنار عنوان فهرست و افزودن/حذف نقطهٔ فرعی کنار فرم نام هستند؛ این وضعیت فعلی با الزام سراسری نوار عملیات پایین یکسان نیست. [محدودیت ثبت‌شده](STATUS.md).

«تعریف خودکار» دیالوگ برچسب، شمارهٔ شروع و مدت ۵ تا ۳۰ ثانیه را باز می‌کند؛ پیش‌فرض‌ها `A`، ۱ و ۱۰ هستند. فقط «تأیید و آغاز» درخواست را می‌فرستد؛ انصراف/Escape هیچ بررسی‌ای آغاز نمی‌کند. وب `POST /api/v1/parking/discover/live` را با `fetch` و احراز هویت می‌خواند: JPEGهای مستقل به تصویر زنده می‌روند و JSON پیشرفت، شمارش نمونه و پیشنهادها را به‌روز می‌کند. `connecting` پیشرفت صفر دارد؛ مدت با اولین تصویر شروع می‌شود. در زمان اجرا همهٔ کادرهای بررسی حتی با تیک نمایش خاموش دیده می‌شوند و نقطه‌های اصلی/فرعی پیشنهادی هم‌زمان نمایش دارند. پایان موفق آخرین تصویر را برای بازبینی ثابت و نتیجه را به پیش‌نویس اعمال می‌کند؛ توقف، خطا یا قطع بدون `result` پیش‌نویس قبلی را حفظ می‌کند. تنها ذخیرهٔ دوربین نتیجه را ماندگار می‌کند. مرورگر یک تصویر در حال بازشدن و یک تصویر جدیدتر نگه می‌دارد و خروج از صفحه درخواست را لغو می‌کند. [راهنمای کامل پایش](PARKING.fa.md) و [قالب جریان](service/04-API.md).

فهرست جایگاه‌ها پیش از رسیدن تصویر هم وضعیت بازیابی‌شده را نشان می‌دهد. سرویس وضعیت هر جایگاه را در `spots` می‌فرستد. وجود `savedAtUtc` برای یک جایگاه، برچسب «آخرین وضعیت ثبت‌شده» را کنار وضعیت آن فعال می‌کند. با اولین تأیید تازهٔ همان جایگاه برچسب برداشته می‌شود. [قرارداد نمونهٔ رصد](service/04-API.md)

«تاریخچهٔ جایگاه‌ها» گزارش دوربین انتخاب‌شده را از جدیدترین تغییر باز می‌کند. هنگام مرور گزارش، درخواست‌های تصویر زنده و نمونهٔ رصدِ صفحه متوقف می‌شوند و سرویس ثبت را ادامه می‌دهد. «رصد زنده» همان دوربین را دوباره نمایش می‌دهد.

## ۶. مشخصات دوربین و تنظیمات پردازش

در مدیریت دوربین و پایش جایگاه، تب «مشخصات دوربین» شامل هویت، وضعیت و اتصال دوربین است. تنظیمات تشخیص و نمایش نتایج در تب «پردازش‌ها» قرار دارند. در مدیریت دوربین، تنظیمات Motion، پروفایل‌های کارایی و مقصدهای OCR تکمیلی نیز در همین تب‌اند.

### مشخصات دوربین

مشخصات مشترک شامل نام، کد اختیاری، فعال بودن، فاصلهٔ اتصال مجدد و انتخاب منبع است. ورودی شبکه از نشانی RTSP، انتخاب TCP/UDP و ONVIF پشتیبانی می‌کند. برای USB، فهرست دستگاه‌های متصل به میزبان نمایش داده می‌شود. در پارکینگ دو انتخاب دیگر برای دوربین موجود و عکس تکی نیز در دسترس‌اند.

### Motion Gate و نرخ‌ها

عنوان پنل `Motion Gate و نرخ‌ها`، toggle اصلی `motionGateEnabled` و فیلدهای
`Motion FPS`، `Motion threshold`، `Changed percent`، `ROI scale %`،
`Motion hold (ms)`، `Active detection FPS` و `Idle detection FPS` دارد.
hint فیلد آخری `0 یعنی توقف inference` است.

### Performance profiles

سه button در یک grid سه‌ستونه وجود دارد:

- `Weak / virtual 6-core` — `INT8 · ۵ FPS · یک thread`؛
- `Balanced / normal system` — `پیشنهادی · ۸ FPS · دو thread` و کلاس
  `recommended`؛
- `High / realtime` — `۱۵ FPS · چهار thread`.

انتخاب profile نرخ‌ها، threads، active/idle FPS، اندازهٔ ورودی Face و
TopK را به draft اعمال می‌کند و thresholdها را تغییر نمی‌دهد. پایین آن
`مدل‌های قابل انتخاب سرویس` و حداکثر 8 مدل اول catalog نمایش داده می‌شود.

## ۷. Processing / ROI

این تب با عنوان `Processing tree` و توضیح اجرای موازی ROIها، دکمه‌های
`Plate`، `Face` و `Palm` برای افزودن task دارد. سمت چپ درخت ROI با نام، تعداد task،
حالت `سریالی/همزمان` و فعال/غیرفعال‌بودن ROI است؛ سمت دیگر نام ROI، فیلد
`اجرای پردازش‌های این ROI` با گزینه‌های `سریالی (زنجیره‌ای)` و `همزمان (موازی)`،
checkbox `ROI فعال` و task editor را نشان می‌دهد. در حالت سریالی taskها به‌ترتیب
فهرست و با زنجیرهٔ خروجی/تصویر اجرا می‌شوند؛ در حالت همزمان هر task کپی مستقل
از تصویر ROI را دریافت می‌کند.

هر task یک کارت detailed با نام، type، Toggle فعال و حذف دارد. کارت‌ها به‌صورت
پیش‌فرض بسته‌اند و با کلیک روی header باز می‌شوند؛ ویرایش نام و options فقط در
حالت باز نمایش داده می‌شود.

### ۷.۱ تب‌های پردازش و بخش‌های هر task

سه تب مشترک پردازش‌ها در زیر آمده‌اند. پردازش پلاک تب «رنگ خودرو» را نیز دارد.

1. `تشخیص`؛
2. `شناسایی/خواندن`؛
3. `ردیابی و سابقه`.

عنوان تب بر اساس نوع task تغییر می‌کند: برای Plate به‌ترتیب `تشخیص پلاک`،
`خواندن پلاک` و `ردیابی و ثبت سابقه`؛ برای Face، `تشخیص چهره`، `شناسایی
چهره` و `ردیابی و سابقه`؛ و برای Palm، `تشخیص کف دست`، `شناسایی کف دست` و
`ردیابی و ثبت سابقه`.

بخش Plate detection شامل ComboBox `Model`، `Input size`، `Preprocessing`، `Confidence`,
`NMS IoU`، `Max processing FPS`، `Threads`،
`History event cooldown (sec)` و `Track max misses` است.

بخش Plate character recognition جدا از detector است و Toggle
`CharacterRecognitionEnabled`، ComboBox `Recognition model`،
`Recognition confidence` و `Recognition max FPS` را دارد. `Preprocessing` این
بخش برای detector به‌کار نمی‌رود؛ detector preprocessing ثابت خودش را دارد و
در حالت OCR مستقل، کار از برش خام پلاک شروع می‌شود. در تب «خواندن پلاک» برای پردازش مستقیم، «OCR تکمیلی» با مقدار پیش‌فرض روشن، خواندن‌های ناقص یا کم‌اطمینان از همان پلاک را در چند مشاهده بررسی می‌کند. برای پردازش صف، تنظیم مربوط به مقصد در تب عمومی دوربین قرار دارد. وقتی گزینهٔ اصلی OCR خاموش
باشد، در صورت وجود character classهای خروجی detector از مسیر legacy استفاده
می‌شود.

بخش Face detection شامل ComboBox `Detection model`، `Input size`,
`Preprocessing`، `Detection confidence`، `NMS IoU` و `Max candidate faces` است.

بخش Face identification شامل ComboBox `Recognition model`،
`Known-person threshold` و `Unknown-person match threshold` است و Toggle آن
`recognitionEnabled` را کنترل می‌کند.

بخش Tracking and recording شامل `Max processing FPS`، `Threads`،
`History record confidence`، `History event cooldown (sec)`،
`Tracking IoU` و `Track max misses` است.

بخش Palm detection شامل ComboBox مدل، Input size، `Detection confidence`،
`NMS IoU` و `Max hands` است. بخش Palm recognition شامل ComboBox مدل شناسایی،
`Recognition input size`، `Known-person threshold` و `Unknown match threshold`
است و بخش tracking/recording همان کنترل‌های نرخ، thread، cooldown و
tracker را دارد. `DetectorKind` در UI فیلد جداگانه ندارد؛ runtime آن را از
مدل انتخاب‌شده تعیین می‌کند (`BlazePalm` یا `RTMDet`).

### ۷.۲ مدل‌ها

هیچ‌یک از modelها input متنی اصلی نیستند. `ModelSelect` یک HTML `select` است.
داده از `GET /api/v1/service/models` می‌آید و برای هشت قابلیت `plate`،
`plateRecognition`، `faceDetection`، `faceRecognition`، `palmDetection`،
`palmRecognition`، `vehicleDetection` و `vehicleColor` فیلتر می‌شود. متن option
از `modelDisplayName` و نگاشت فارسی/انگلیسی مشترک با ویندوز می‌آید؛ مقدار option
همان `model.name` یا `model.relativePath` است. نام مستعار وارد تنظیمات نمی‌شود.
`ModelSelect` هیچ‌وقت به catalog کامل fallback نمی‌کند؛ اگر مدل فعلی در فهرست
همان قابلیت نباشد مقدار آن به‌عنوان گزینهٔ موقت حفظ می‌شود، اما عنوان نمایشی
آن همچنان نام مستعار شناخته‌شده یا عنوان عمومی همان قابلیت است.

نام‌ها و نمونه‌های دقیق در [MODEL-NAMES.fa.md](MODEL-NAMES.fa.md) هستند.
`translate="no"` روی کمبو مانع تغییر دوبارهٔ عنوان توسط ترجمهٔ عمومی صفحه
می‌شود. `useDelayedModelTooltip` فقط پس از ۱۰ ثانیه ماندن موس، نام فایل گزینهٔ
انتخاب‌شده را نشان می‌دهد؛ تا آن زمان tooltip و `aria-describedby` آن وجود
ندارند. خروج موس، کلیک، صفحه‌کلید، تغییر انتخاب، اسکرول، تغییر وضعیت پنجره و
unmount زمان‌سنج و نمایش را لغو می‌کنند. در پایش جایگاه، `ParkingPage` همین
نگاشت و راهنما را با حفظ `model` و `inputSize` به‌کار می‌برد؛ حالت بدون مدل
راهنمای نام اصلی ندارد. مشخصات ورودی و پیش‌پردازش رنگ در کنار کمبو نمایش داده
نمی‌شوند.

سرویس فقط مدل‌های package شده با پسوند `.hshmodel` را از این مسیرهای
top-level جست‌وجو می‌کند:

```text
<service-base>/Models/Plate
<service-base>/Models/Face
<service-base>/Models/Palm
<service-base>/Models/VehicleDetection
<service-base>/Models/VehicleColor
<service-base>/Modules/Plate/Models
<service-base>/Modules/Face/Models
<service-base>/Modules/Palm/Models
Models پوشهٔ پروژهٔ HshDetectionEngin.Plate در زنجیرهٔ parentها (Debug)
Models پوشهٔ پروژهٔ HshDetectionEngin.Face در زنجیرهٔ parentها (Debug)
Models پوشهٔ پروژهٔ HshDetectionEngin.Palm در زنجیرهٔ parentها (Debug)
HshDetectionEngin/Models/VehicleDetection در زنجیرهٔ parentها
HshDetectionEngin/Models/VehicleColor در زنجیرهٔ parentها
```

مسیر flat `<service-base>/Models` ممکن است برای lookup داخلی runtime وجود داشته
باشد، اما catalog سرویس آن را با capabilityهای دیگر مخلوط نمی‌کند؛ catalog هر
قابلیت را از پوشهٔ اختصاصی همان capability و fallback پروژهٔ مربوط می‌سازد.

catalog برای شناسایی داخلی، نام منطقی با پسوند `.onnx` را در `name` و مسیر نسبی package
با پسوند `.hshmodel` را در `relativePath` برمی‌گرداند. capability از module و نام فایل به‌صورت `Plate`،
`PlateRecognition`، `FaceDetection`، `FaceRecognition`، `PalmDetection`،
`PalmRecognition`، `VehicleDetection` یا `VehicleColor` تعیین
می‌شود و برای detectorهای Palm، `detectorKind` نیز در catalog اعلام می‌شود.
فهرست مدل‌های پلاک، چهره و کف دست از بسته‌های نصب‌شده می‌آید. برای خودرو/شخص،
`VehicleModelCatalog` سه خانوادهٔ پایه را فهرست می‌کند و بسته‌های اندازهٔ ورودی
را جداگانه resolve می‌کند؛ مدل‌های رنگ به manifest معتبر `.color.json` نیاز
دارند. وجود نام در فایل نگاشت نمایشی به‌تنهایی مدل یا گزینهٔ تازه‌ای نصب نمی‌کند.

## ۸. صفحهٔ مدیریت افراد `/faces`

ردیف اکشن بالای صفحه search با placeholder
`جست‌وجوی نام یا شماره` و دکمهٔ `Similar samples` دارد. layout دو ستون است:

- `People / Samples`: تعداد افراد و نمونه‌ها، checkbox `Group by person`،
  فهرست person، input `نام شخص جدید` و دکمهٔ `افزودن`. کنار نام هر فرد checkbox
  انتخاب قرار دارد و دکمهٔ `حذف گروهی` پس از تأیید، افراد انتخاب‌شده را همراه با
  متعلقاتشان حذف می‌کند؛ checkbox در سمت راست نام نمایش داده می‌شود؛
- detail: با انتخاب شخص، نام/شماره/نوع/تاریخ، Rename، حذف شخص و سه تب مستقل
  `چهره`، `پالم` و `پلاک`. تب چهره و پالم آپلود چند فایل (`افزودن تصویر / folder`)،
  نمایش تصویر crop، انتقال و حذف sample را دارند؛ تب پلاک افزودن/حذف پلاک و
  تعیین پلاک اصلی را دارد. افراد Palm-only و `Unknown Palm #…` نیز در فهرست
  نمایش داده می‌شوند.

Unknown با avatar علامت `?` دارد و شخص عادی حرف اول نام را به‌عنوان avatar
می‌گیرد. Similarity در modal با threshold عددی، checkbox `Only different
people`، نتایج جفت تصویر، similarity، `ادغام در اولی` و `بستن` است.

## ۹. تاریخچه و جزئیات event

`/events` تب‌های همه، تریگر، پردازش و سوابق قدیمی را دارد. فیلتر نوع تشخیص و انتخاب سناریو، تریگر یا پردازش در نوع مربوط در دسترس است. برای حذف تاریخچه، کاربر یکی از بازه‌های
`همهٔ تاریخچه`، `امروز`، `۷ روز اخیر`، `۳۰ روز اخیر` یا `بازهٔ سفارشی` را انتخاب می‌کند.
حذف با تأیید کاربر انجام می‌شود. گرید با تغییر این انتخاب همان لحظه به‌عنوان
پیش‌نمایش حذف فیلتر می‌شود و تعداد رخدادهای محدوده را نشان می‌دهد.

در حالت عادی، فیلترها و اکشن‌های صفحه بدون عنوان و توضیح تکراری در یک ردیف فشرده
قرار می‌گیرند. preview رخداد در بالای صفحه قرار دارد و sticky است تا هنگام
اسکرول از دید خارج نشود؛ فقط گرید تاریخچه اسکرول عمودی دارد. پیش از انتخاب رخداد،
preview پیام `یک رخداد را انتخاب کنید` را نشان می‌دهد.

جدول `Event Store` در پایین صفحه و تمام‌عرض قرار دارد تا ستون‌های بیشتری از
`رخداد`، `دوربین / ROI`، `Trigger` و `زمان` هم‌زمان دیده شوند؛ در صورت کمبود
عرض، خود جدول اسکرول افقی و عمودی دارد و header جدول هنگام اسکرول ثابت می‌ماند.
ردیف‌های داده با ارتفاع فشرده نمایش داده می‌شوند تا رکوردهای بیشتری در یک نگاه
دیده شوند. انتخاب ردیف، `EventPreview` را در بالای جدول
نشان می‌دهد. preview شامل title و یک ردیف فشردهٔ اطلاعات رکورد شامل event type،
دوربین، ROI، sequence، زمان، وضعیت trigger و component summary با confidence است.
تمام artifactها شامل frame/crop در یک ردیف افقی قرار می‌گیرند و در صورت زیاد
بودن تعدادشان همان ردیف اسکرول افقی دارد. payload کامل تریگر و components به‌صورت
پیش‌فرض بسته است و با دکمهٔ `نمایش payload` باز و با `بستن payload` بسته می‌شود.
فریم کامل و cropهای آرشیوی از snapshot خام قبل از رسم ROI و detection می‌آیند؛
Drawingهای زندهٔ SVG نباید داخل فایل artifact ذخیره‌شده burn-in شوند.
`/events/:eventId` همین preview را بدون عنوان و توضیح تکراری بالای صفحه نشان می‌دهد.
گرید تاریخچه آخرین ۵۰۰ رخداد را دریافت می‌کند و در سمت کلاینت با اندازهٔ صفحهٔ
۵۰ (پیش‌فرض)، ۱۰۰ یا ۲۰۰ صفحه‌بندی می‌شود.

### آرشیو پلاک‌های ردشده

در `/rejected-plates` جدول با متن خام OCR، علت رد، اطمینان OCR، دوربین، زمان و تعداد مشاهده‌ها نمایش داده می‌شود. هر صفحه ۵۰ ردیف دارد. انتخاب پیوند متن یا «خوانده نشد»، جزئیات را بالای جدول باز می‌کند. پیش‌نمایش، اطمینان کادر پلاک، آخرین مشاهده، برش پلاک و فریم کامل را نیز نشان می‌دهد. تصاویر هنگام نزدیک‌شدن به محدودهٔ دید بارگیری می‌شوند.

از نوار پایین می‌توان رکورد انتخابی، کل آرشیو یا بازه‌ای شامل روز آغاز و پایان به وقت محلی را حذف کرد. حذف رکوردها و تصاویرشان تأیید غیرمسدودکننده دارد. حذف گروهی از پنجرهٔ پیشرفت با امکان توقف استفاده می‌کند.

## ۱۰. تریگرها `/triggers`

در ابتدای همین صفحه، تنظیم subscription داخلی برنامه قرار دارد. این بخش چند
profile دارد و برای هر profile محور تشخیص، دوربین‌ها، ROIها، requiredهای
Face/Plate/Palm، `includeFace`، `includePlate`، `includePalm`، unknown policy،
artifact و cooldown را مشخص می‌کند. دوربینی که در هیچ profileای scope نشده باشد
همهٔ تشخیص‌های معتبر پردازش‌شده‌اش را ثبت می‌کند.

این سناریو فقط هنگام ساخت رخداد canonical روی ثبت تاریخچه اثر دارد و پنل تشخیص،
تاریخچهٔ وب یا نرم‌افزارهای دیگر را بر اساس آن فیلتر نمی‌کند. بنابراین همهٔ
دوربین‌ها و همهٔ رخدادهای ثبت‌شده در این نماها دیده می‌شوند. اگر تریگر یک کلاینت
match شود، رخداد کامل شامل componentهای موجود Plate، Face و Palm برای آن کلاینت
ارسال می‌شود. subscription SignalR یک policy تحویل مستقل برای همان connection
است؛ trigger مسیر ارسال به کلاینت را کنترل می‌کند و `includePalm` در payload
کامل آن مانند Face و Plate حفظ می‌شود.

دکمهٔ `تریگر جدید` در ردیف اکشن بالای صفحه قرار دارد. ستون چپ فهرست
تعریف‌های سرویس و cooldown را نشان می‌دهد؛ ستون راست فرم انتخاب‌شده را دارد.

فرم شامل نام، Toggle فعال، سناریوهای `PlateRecognition`، `FaceRecognition` و
`PlateFaceMatch`، cooldown، `Label equals`، `Plate text equals`، حداقل
confidence، Face identity، scope دوربین‌ها و کانال اعلان است. خالی‌بودن scope
یعنی همهٔ دوربین‌ها. کانال‌ها از نوع `LiveEvent`، `Webhook` یا
`WindowsEvent` هستند و target/URL، Toggle و حذف دارند. دکمه‌های پایانی
`حذف تریگر` و `ذخیره تریگر` هستند.

## ۱۱. تنظیمات سرویس `/settings`

در تب «زمان اجرا و نگهداری»، «ثبت تشخیص‌های نادرست پلاک» به‌صورت پیش‌فرض روشن است. حداقل اطمینان کادر برای ثبت این موارد به‌صورت درصد نمایش داده می‌شود. بازهٔ آن ۰ تا ۱۰۰٪، گام آن ۱٪ و مقدار پیش‌فرض ۸۰٪ است. وقتی ثبت خاموش باشد، کنترل درصد غیرفعال می‌شود. تغییر با ذخیرهٔ تنظیمات روی مشاهدات بعدی اعمال می‌شود.

در همین تب، `Max association window (ms)` پنجرهٔ زمانی اتصال پلاک/چهره و `Association فقط داخل همان ROI` الزام تطابق ROI را تعیین می‌کند. گزینهٔ دوم به‌صورت پیش‌فرض فعال است. در صورت خاموش‌کردن آن، Plate و Face از دو ROI متفاوت همان دوربین نیز می‌توانند در همان فریم یا پنجرهٔ زمانی با هم مرتبط شوند.

نوار اقدامات پایین صفحه در تب‌های تنظیمات، `Reload runtime` و `ذخیره همهٔ تنظیمات` را دارد. تب «نگهداری دیتابیس» اقدامات خودش را دارد.

1. `نگهداری دیتابیس` برای عملیات و تنظیمات نگهداری پایگاه داده.
2. `زمان اجرا و نگهداری` — auto-start، Preview FPS، Max event queue، Event
   retention، Artifact retention و Webhook retry؛
3. `HTTP و امنیت` — Listen URLs چندخطی، Allow loopback without API key و API
   key با header `X-Hsh-Api-Key`؛
4. `قابلیت‌ها` — فهرست قابلیت‌ها با وضعیت available/unavailable؛ جدول عمومی
   نام فایل و قالب فنی مدل‌ها در این تب نمایش داده نمی‌شود. انتخاب مدل از کمبوی
   همان قابلیت با نام مستعار انجام می‌شود.

## ۱۲. دریافت تصویر و نمایش فعال

### ۱۲.۱ دریافت مستقیم موتور

Windows و سرویس RTSP را مستقیماً با FFmpeg، گزینه‌های کم‌تأخیر و یک thread
صریح decoder دریافت می‌کنند. source فقط جدیدترین فریم منتظر پردازش را نگه
می‌دارد. Webcam و فایل نیز پشتیبانی می‌شوند؛ تنظیمات transport TCP/UDP و فاصلهٔ
reconnect برای اتصال باقی‌اند.

### ۱۲.۲ مسیر فعال کامپوزیت‌شده

`CompositeWebRtcStream` مسیر فعال tileهای داشبورد، نمای متمرکز و `RoiCanvas`
با `live=true` است. تصویر شامل Drawing زمان‌دار سرویس است و مستقل از پایان
هر inference منتشر می‌شود:

```text
Camera RTSP → FrameSource/FFmpeg → CameraRuntime preview/overlay
  → CameraVideoPump: یک active + یک newest pending
  → یک encoder VP8 برای دوربین → WebRTC peerهای همان دوربین
```

component یک `RTCPeerConnection` با video transceiver از نوع `recvonly` می‌سازد،
offer را با ابعاد CSS فضای نمایش می‌فرستد و answer را روی peer قرار می‌دهد.
`maxWidth/maxHeight` بدون ضرب در `devicePixelRatio` محاسبه می‌شوند و با
`ResizeObserver` به‌روز می‌شوند. سقف preview برابر `1280×720` است؛ ابعاد encode
به مضرب ۱۶ گرد می‌شوند و نسبت منبع در حد این گردکردن حفظ می‌شود. کل تصویر
بدون crop یا letterbox resize می‌شود، بنابراین ROI نرمال‌شده روی همان تصویر
کامل معتبر می‌ماند. ورودی inference و ابعاد منبع تشخیص تغییر نمی‌کنند.

برای هر دوربین بزرگ‌ترین تقاضای viewerهای متصل استفاده می‌شود؛ encoder و
payload فشرده بین viewerهای همان دوربین مشترک‌اند. هر دوربین worker مستقل
دارد و کندی encode آن دوربین‌های دیگر را متوقف نمی‌کند. صف حداکثر یک فریم
در حال encode و یک فریم منتظر است؛ منتظر قدیمی آزاد و جایگزین می‌شود و
sequence تکراری یا قدیمی دوباره encode نمی‌شود. I420 در ابعاد ثابت buffer
قابل استفادهٔ مجدد دارد. افزایش viewer همان دوربین encoder دیگری نمی‌سازد.

`Service.Runtime.PreviewFps` در بازهٔ `1..15` اعمال می‌شود و سقف ۱۵ FPS حفظ
شده است. preview و encoder فقط با viewer متصل یا تقاضای snapshot لازم‌اند؛
session هنوز در حال signaling آن‌ها را فعال نمی‌کند. در cleanup، connection
و session همان viewer بسته می‌شوند:

```text
POST   /api/v1/streams/{cameraId}/webrtc/offer
PATCH  /api/v1/streams/webrtc/{sessionId}
DELETE /api/v1/streams/webrtc/{sessionId}
GET    /api/v1/streams/diagnostics
```

Offer فیلدهای اختیاری `maxWidth/maxHeight` دارد. پاسخ جدید
`supportsViewportUpdates=true` می‌دهد؛ UI فقط در این حالت PATCH تغییر اندازه
و heartbeat ده‌ثانیه‌ای می‌فرستد تا با سرویس قدیمی سازگار بماند. Session دارای
viewport پس از ۴۵ ثانیه بدون تمدید و signaling ناقص پس از ۳۰ ثانیه منقضی
می‌شود؛ sweep پنج‌ثانیه‌ای پاک‌سازی نهایی را انجام می‌دهد. Session کلاینت قدیمی
بدون ابعاد، پس از اتصال به heartbeat وابسته نیست.

`IntersectionObserver` و visibility صفحه تقاضا را کنترل می‌کنند: viewer خارج
از دید یا صفحهٔ مخفی session را می‌بندد و هنگام بازگشت دوباره متصل می‌شود.
همان session برای resize نگه داشته می‌شود. پس از حذف آخرین viewer، worker
و bufferهای encoder آزاد می‌شوند؛ capture و inference ادامه دارند. Viewer
جدید و تغییر ابعاد با keyframe ادامه می‌یابند. RTP از زمان محلی فریم استفاده
می‌کند تا حذف فریم فاصلهٔ زمانی ویدئو را به tick ثابت محدود نکند.

Diagnostics ابعاد واقعی، viewerهای کل/متصل، encode count، replacement و
duplicate، زمان encode، سن فریم، FPS و تعداد active/pending را گزارش می‌کند؛
این endpoint برای بررسی مسیر نمایش است و عدد benchmark دوربین واقعی نیست.
جزئیات در [Rendering و WebRTC](service/02-RENDERING-WEBRTC.md) است.

در CameraEditor، `status.canWhep` قابلیت source فعال RTSP را اعلام می‌کند و
به‌همراه `running` و `enabled` تعیین می‌کند preview زنده باشد. live بودن این
نما نیز همان خروجی کامپوزیت‌شده است. tile و focus به انتخاب نوع گیرنده وابسته
نیستند.

### ۱۲.۳ Snapshot

endpoint تصویر آخر سرویس:

```text
GET /api/v1/streams/{cameraId}/snapshot?ts=<Date.now()>
```

در `RoiCanvas` با `live=false`، `<img>` با state مستقل `imageSource` و
`refreshTimer` کار می‌کند. `scheduleRefresh` پس از load یا خطا، refresh بعدی
را 250ms بعد می‌سازد و ابعاد واقعی در `onLoad` ثبت می‌شوند. helper جداگانهٔ
`SnapshotImage` هنگام hidden شدن تب timer خود را متوقف می‌کند؛ timer ROI این
helper را استفاده نمی‌کند. در live mode، ابعاد واقعی video برای aspect ratio
ثبت می‌شوند. SVG نقاط و polygon ویرایشی
ROI روی هر دو نوع تصویر با مختصات نرمال‌شدهٔ یکسان قرار می‌گیرد.

درخواست snapshot در سرویس تقاضای preview سه‌ثانیه‌ای ایجاد می‌کند؛ در صورت
نبود viewer زنده، نرخ آن حداکثر ۵ FPS است. اولین درخواست پس از خاموشی preview
تا ۷۵۰ میلی‌ثانیه منتظر فریم می‌ماند و دوربین متوقف را start نمی‌کند. پس از
انقضای تقاضا، cache تصویر و منابع preview آزاد می‌شوند.

### ۱۲.۴ API مستقل پخش خام WHEP

سرویس برای sourceهای RTSP معتبر و فعال، درگاه مستقل MediaMTX/WHEP دارد. این
درگاه هنگام درخواست viewer، یک اتصال on-demand جداگانه به دوربین ایجاد می‌کند؛
موتور تشخیص هم‌زمان مستقیماً از دوربین می‌خواند:

```text
Camera RTSP ──┬─ FrameSource/FFmpeg → inference/state → Overlay API
              └─ Service MediaMTX path → WHEP → Browser raw video
```

```text
POST/PATCH/DELETE /api/v1/streams/{cameraId}/webrtc/whep/{viewerId}
GET              /api/v1/streams/{cameraId}/overlay?ts=<Date.now()>
```

`RawMediaMtxStream` و `LiveOverlaySvg` مسیر خام را در سورس پیاده می‌کنند، اما
در tile، focus و preview فعلی mount نمی‌شوند. در صورت استفاده از این مسیر،
`useLiveOverlay` درخواست‌ها را پس از پایان پاسخ قبلی زمان‌بندی می‌کند؛ state
شامل ابعاد اصلی، ROI، Motion ROI، detection، label، confidence، track id و
primitiveهای پردازشی است. ویدئوی خام برای Drawing دوباره encode نمی‌شود.
جزئیات شبکه و lifecycle در [MediaMTX-WebRTC.md](MediaMTX-WebRTC.md) است.

## ۱۳. API و polling مورد نیاز

Endpointهای اصلی که UI واقعاً استفاده می‌کند:

```text
GET  /api/v1/service/status              هر 5 ثانیه
GET  /api/v1/cameras                     هر 5 ثانیه
GET  /api/v1/cameras/{id}
GET  /api/v1/parking/options
GET  /api/v1/parking/cameras
POST /api/v1/parking/cameras
PUT/DELETE /api/v1/parking/cameras/{id}
GET  /api/v1/parking/cameras/{id}/checkpoints
GET  /api/v1/parking/cameras/{id}/sample
GET  /api/v1/parking/cameras/{id}/live
GET  /api/v1/parking/cameras/{id}/history|presence|presence/groups
GET  /api/v1/parking/history/{eventId}/photo
POST /api/v1/parking/source-test
POST /api/v1/parking/preview
POST /api/v1/parking/discover/live
PUT  /api/v1/cameras/{id}
POST /api/v1/cameras
POST /api/v1/cameras/{id}/start|stop|restart
GET  /api/v1/service/models              stale time = 60 ثانیه
GET  /api/v1/service/capabilities        stale time = 60 ثانیه
GET  /api/v1/events?limit=500...          تاریخچهٔ عادی، هر ۵ ثانیه؛ پنل داشبورد ۲۵ رکورد برای نوع انتخابی می‌خواهد
GET  /api/v1/events/{id}
GET  /api/v1/rejected-plates?limit=51     آرشیو ۵۰ ردیف نشان می‌دهد و از ردیف بعدی برای فعال‌کردن صفحهٔ بعد استفاده می‌کند
GET  /api/v1/rejected-plates/{id}
GET  /api/v1/rejected-plates/{id}/artifacts/{artifactId}
DELETE /api/v1/rejected-plates/{id}
POST /api/v1/rejected-plates/deletions
GET  /api/v1/face/people
POST /api/v1/face/people/bulk-delete       body: { personIds: string[] }
GET  /api/v1/face/people/{id}/samples
GET  /api/v1/palm/people/summary
GET  /api/v1/palm/people/{id}/samples
GET  /api/v1/palm/samples/{id}/image
GET  /api/v1/identity/people/{id}/plates
GET  /api/v1/triggers
GET  /api/v1/settings
```

علاوه بر polling، `useDetectionStream` به `/hubs/detections` با SignalR وصل
می‌شود، sequence آخر را در `sessionStorage` با کلید
`hsh-detection-last-sequence` نگه می‌دارد و پس از reconnect از همان sequence
درخواست replay می‌کند. پیام `historyArtifacts` تصاویر آماده‌شده را به همان شماره و شناسهٔ رخداد در فهرست و جزئیات اضافه می‌کند. پیام `rejectedPlate` فهرست و جزئیات آرشیو ردشده‌ها را به‌روز می‌کند و شمارهٔ ادامهٔ تاریخچهٔ عادی را تغییر نمی‌دهد. پس از اتصال مجدد، رابط فهرست‌ها و جزئیات فعال را دوباره از سرویس می‌خواند تا تصاویر و مشاهده‌های دورهٔ قطعی نیز نمایش داده شوند. polling پنج‌ثانیه‌ای فهرست‌ها نیز فعال است.

در `/parking`، ابتدا `checkpoints` برای همان بازدید و revision خوانده می‌شود و سپس `sample` آغاز می‌شود. فاصلهٔ polling موفق، کمینهٔ فاصلهٔ بررسی و مهلت ابهام با کف یک ثانیه است؛ در نتیجهٔ ناموفق یا خطا ۲٫۵ ثانیه می‌شود. تاریخچه یا ویرایش، درخواست‌های رصد صفحه را متوقف می‌کند؛ پایش سرویس ادامه دارد. جریان MJPEG عادی و جریان تعریف خودکار از WebRTC داشبورد مستقل‌اند. مسیر سازگار `POST /api/v1/parking/discover` و پرس‌وجوی `POST /api/v1/parking/spots/status` در سرویس موجودند ولی صفحهٔ فعلی برای تعریف خودکار از مسیر زنده و برای رصد از `sample` استفاده می‌کند.

## ۱۴. اندازه‌ها و responsive acceptance

برای حفظ شباهت بصری، این مقادیر مهم‌اند:

| عنصر | دسکتاپ | responsive |
| --- | --- | --- |
| sidebar | 248px | drawer 270px در ≤820 |
| topbar | 56px | 52px در ≤820 |
| dashboard detection panel | حداکثر 335px | تمام‌عرض در ≤820 |
| camera tile | 184px | 170px در ≤500 |
| ROI canvas | حداقل 345px | 300px در focus در ≤820 |
| fullscreen legacy/modal | حداکثر 1480×900 و 96vh | یک ستون در ≤900 |

در ≤1100، stats دو ستونه و settings/preview تک‌ستونه می‌شوند. در ≤820،
layoutهای camera/faces/events/triggers تک‌ستونه، formها تک‌ستونه و taskها
دوستونه می‌شوند. در ≤500، stats تک‌ستونه و sample grid دو ستونه است.

## ۱۵. چک‌لیست پذیرش بازسازی

بازسازی فقط زمانی با این سند هم‌خوان است که همهٔ موارد زیر قابل مشاهده و قابل
تست باشند:

- نوار کناری هر هشت مسیر را داشته باشد و انتخاب تم روز یا شب با بازکردن دوبارهٔ صفحه حفظ شود؛
- داشبورد commandbar، hero، چهار stat، wall، پنل crop+متن تشخیص و پنل runtime
  را به همین ترتیب داشته باشد؛
- tile فقط Start/Stop، Edit و Fullscreen داشته باشد و حذف به آن نسبت داده نشود؛
- ذره‌بین workspace میانی را با `CameraFocusWorkspace` عوض کند و خودکار edit
  نشود؛
- در focus ابزارهای view/edit/new/delete و در edit/new ذخیره/لغو وجود داشته
  باشد؛
- tile، focus و ROI زنده از `CompositeWebRtcStream` و offer/answer سرویس
  استفاده کنند؛ snapshot برای `RoiCanvas` غیرزنده باقی بماند؛
- ابعاد CSS بدون DPR، resize همان session، heartbeat و cleanup صفحهٔ مخفی یا
  viewer خارج از دید اعمال شوند؛ هر دوربین یک encoder مشترک، صف محدود به یک
  active و یک newest pending و diagnostics داشته باشد و سقف ۱۵ FPS حفظ شود؛
- دریافت RTSP در Windows و سرویس مستقیم FFmpeg با یک thread decoder و فقط
  جدیدترین فریم باشد؛ درگاه مستقل WHEP برای source فعال RTSP در دسترس بماند؛
- تنظیمات CameraEditor سه tab گفته‌شده و چهار بخش پردازش گفته‌شده را داشته باشد؛
- همهٔ modelها از catalog سرویس و پوشه‌های مدل، نه از یک input متنی ثابت، بیایند؛
- صفحات Faces و Triggers با layout دو ستونه و editor سمت مقابل فهرست پیاده
  شوند؛ Events باید preview را بالای history تمام‌عرض نشان دهد و Settings
  باید grid تنظیمات و tabهای واقعی خود را داشته باشد؛
- در موبایل breakpointهای 1100، 820 و 500 رفتار ذکرشده را رعایت کنند.
