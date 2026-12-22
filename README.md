# نظام جرد هيونداي — Hyundai Iraq Stock Count

ASP.NET Core MVC (.NET 8) — لوحة تحكم عربية (RTL) بتصميم هيونداي + REST API لتطبيق الموبايل.

## العربية

### المكونات
| المشروع | الوصف |
|---|---|
| `src/HyundaiStock.Domain` | الكيانات والـ enums والتسميات العربية |
| `src/HyundaiStock.Infrastructure` | EF Core (SQL Server 2014+ / SQLite)، الخدمات، استيراد وتصدير Excel (ClosedXML)، المايكريشن |
| `src/HyundaiStock.Web` | لوحة التحكم (Razor + Cookie auth) و API الموبايل `/api/v1` (JWT + Swagger) |

### الأدوار
- **0 مسؤول رئيسي**: كل شيء، ويقدر ينشئ سوبر أدمن.
- **1 سوبر أدمن**: كل شيء عدا إنشاء سوبر أدمن.
- **2 أدمن**: بيانات فرعه فقط، يشوف طلبات تصحيح VIN، ما يشوف المشرفين وجلسات الجرد، وما يكدر يضيف/يعدل/يحذف فروع ومخازن.
- طلبات تعديل الكمية انشالت من اللوحة والتطبيق. جداولها وسجلها القديم باقية بقاعدة البيانات بدون واجهة.

### التشغيل محلياً (SQLite)
```bash
cp src/HyundaiStock.Web/appsettings.Development.example.json src/HyundaiStock.Web/appsettings.Development.json
# عدّل Jwt:Key (32 بايت على الأقل) وبيانات Seed للمسؤول الرئيسي
cd src/HyundaiStock.Web && dotnet run
```
- لوحة التحكم: `http://localhost:5169` — Swagger: `/swagger`

### الإنتاج (SQL Server)
لا توجد أسرار في `appsettings.json`. استخدم متغيرات البيئة:
```
Database__Provider=SqlServer
ConnectionStrings__Default=Server=...;Database=HyundaiStock;User Id=...;Password=...;TrustServerCertificate=True
Jwt__Key=<random 32+ bytes>
Seed__MainAdminName=...  Seed__MainAdminPhone=07XXXXXXXXX  Seed__MainAdminPassword=...
Storage__UploadsPath=D:\HyundaiStock\uploads
```
التطبيق يطبّق المايكريشن تلقائياً عند التشغيل، أو شغّل `db/initial-sqlserver.sql` يدوياً. متوافق مع SQL Server 2014 (Compatibility level 120، بدون JSON/OPENJSON).

### ملف جلسة الجرد (Excel)
- ورقة `Parts`: `Quantity | Description | Location | Serial | BranchNo.`
- ورقة `Vins`: `VIN | WarehouseNo. | VehicleType | Dealer | ManufactureYear`. الـ VIN هو رقم الشاصي. الوكيل وسنة الصنع اختياريان، وتُقبل العناوين العربية «رقم الشاصي» و«الوكيل» و«سنة الصنع».
- استخدم أرقام الفرع والمخزن من اللوحة، مو ids. القالب من صفحة جلسات الجرد ← «تحميل القالب».
- جلسة جرد وحدة قيد التنفيذ بنفس الوقت. النوع إما جرد سنوي (واحد لكل سنة) أو جرد شهري (واحد لكل شهر). الشهري يشتغل مثل السنوي بالضبط: قطع الغيار والسيارات، والفروقات تروح للحسابات، لكن له جلسته واسمه («جرد شباط 2026») وأرقامه منفصلة عن السنوي. مدير الحسابات وحده يفتح الجلسة ويغلقها، والمسؤول الرئيسي والسوبر أدمن يشوفون الجلسات وملفاتها بس. إذا كانت جلسة مفتوحة وحاول أي أحد يفتح جلسة جديدة تطلع رسالة واضحة باسم الجلسة المفتوحة، وما تنفتح الجلسة. وقاعدة البيانات نفسها ترفض جلسة مفتوحة ثانية حتى لو انضغط الزر مرتين بنفس اللحظة.

### قواعد الجرد
- القطعة تنجرد مرة وحدة. إذا جردها موظف، غيره يشوف عند المسح «هذه القطعة معدودة من قبل الموظف <الاسم>» وما يكدر يجردها، وما تظهر له الكمية المعدودة ولا موقعها. نفس الموظف اللي جردها يكدر يعيد جردها مباشرة، والتغيير ينكتب بسجل القطعة. مهمة إعادة العد اللي ترسلها الإدارة تبقى الطريق الثاني لإعادة العد.
- كل سطر يخص فرعه ومخزنه. نفس رقم القطعة بأكثر من مخزن (مثلاً بغداد وأربيل) سطور منفصلة، وكل سطر ينجرد بمخزنه.
- أي عدد، أعلى أو أقل من كمية النظام، ينحفظ مباشرة بدون طلب موافقة. الفرق يظهر بصفحة «فروقات المخزون المالية»: الأعلى «زيادة» والأقل «نقص»، والتصدير فيه عمود `Variance` بنفس التسمية. الصفحة والتصدير يبدون بآخر قطعة انجردت، ويا اسم المستخدم اللي جردها ووقت الجرد.
- نوع الجرد لكل مستخدم تطبيق: قطع الغيار، السيارات، جرد الشحنات، أو أي خليط منها (الافتراضي للموجودين: قطع الغيار والسيارات، وجرد الشحنات صلاحية صريحة). المشرف يحدده عند الإضافة أو التعديل. التطبيق يعرض الأيقونة المسموحة فقط، والـ API يرفض (403) جرد القطع أو طلب إضافة قطعة أو مسح VIN أو جرد شحنة غير المسموح.
- **جرد الشحنات** (`/Shipments`): ميزة منفصلة عن الجرد السنوي والشهري، تشتغل بأي وقت ولا تتأثر بقاعدة «جلسة وحدة مفتوحة». مدير الحسابات والمسؤول الرئيسي يستوردون ملف الشحنة (Sea Shipment) كما يصل من هيونداي: ورقة `Packing List` (Invoice No, Case No, Part-Number, Part Name, Ship Qty) للسطور، وورقة `Invoice` (Confirmed Part Number, Unit Price, Shipped Quantity, Shipped Amount) للأسعار إذا موجودة. تُقبل أيضاً صيغة «Invoice Format For Counting Shipment» بورقة وحدة (الأسعار فيها فارغة). رقم الشحنة = رقم الفاتورة (مثل `S6KA0580`). القطعة اللي تتكرر بنفس الفاتورة والصندوق تنجمع بسطر وحد وتنجمع كميتها، وصف TOTAL الأخير يُهمل، والشحنة ما تنستورد مرتين. الموظف اللي نوع جرده يشمل الشحنات يجرد أي سطر (شحنة + صندوق + قطعة) من أي مكان، بدون موقع بالمخزن وبدون GPS، وبدون ما يشوف كمية الشحنة ولا السعر. السطر ينجرد مرة وحدة: غير الموظف يستلم 409 باسم من جرده، ومن جرده يكدر يعيد جرده. تقرير الشحنات (`/Shipments/Report`): تختار الشحنة وتشوف المجرود وغير المجرود والنقص والزيادة، مع فلتر بالصندوق والقطعة والحالة وتصدير Excel بنفس الفلتر. الأسعار وقيمة الفرق تظهر للمحاسب ومدير الحسابات والمسؤول الرئيسي فقط؛ مدير المخزن والسوبر أدمن يشوفون التقرير بدون أسعار، والفلترة بالسيرفر (الصفحة والتصدير).
- حساب ضيف (مشاهدة فقط): خيار على مستخدم التطبيق باللوحة. الضيف يدخل برقمه ويشوف قطع مستودعاته والسيارات الممسوحة بيها، بس كل جرد أو مسح أو طلب يرجع 403 «انت داخل كضيف. لازم تسجل دخول بحسابك…».
- الدخول كضيف: زر بشاشة دخول التطبيق، بدون رقم وكلمة مرور (`POST auth/guest`). كل الضيوف يدخلون بحساب ضيف واحد مدمج، يشوف مخزن وقطع وسيارات تجريبية بس (`GuestDemo`)، وما يوصل لأي بيانات حقيقية للشركة، وما يكدر يجرد. ما يطلع بقائمة مستخدمي اللوحة؛ تعطيله بالقاعدة (`IsActive = 0` للرقم `guest`) يوقف الدخول كضيف.
- حذف الحساب: مستخدم التطبيق يحذف حسابه من صفحة المستخدم بعد كلمة المرور. الحساب يتعطل فوراً، ورقم الهاتف وكلمة المرور ينمسحون (الرقم يرجع متاح)، والإشعارات تتوقف، والحساب يختفي من اللوحة. سجل الجرد يبقى باسم الموظف.
- «مهام إعادة العد» (`/Requests`): قطع أرسلتها الإدارة لموظف حتى يعيد عدّها، مع الحالة والنتيجة. «طلبات إعادة الجرد» (`/RecountAsks`): طلبات الموظفين لإعادة جرد قطعة، والموافقة تنشئ مهمة إعادة عد.
- طلب إضافة قطعة غير موجودة يمر بمرحلتين: مدير قطع الغيار يوافق أو يرجّع الطلب للموظف مع السبب. بعد موافقته يتحول الطلب «بانتظار الحسابات»، والمحاسب أو مدير الحسابات يوافق أو يرجّعه. بعد موافقة الحسابات فقط تنضاف القطعة للجرد (كمية نظام 0 وسعر 0) وتظهر بصفحة «القطع الجديدة» باسم الموافقَين الاثنين. المدير الرئيسي والسوبر أدمن يقدرون يسوون المرحلتين. الفرع والمخزن من مخزن الموظف اللي أرسل الطلب. صفحة «طلبات إضافة قطعة» فيها تصدير Excel حسب الفلتر.
- رقم قطعة مكرر بنفس المخزن: المستخدم اللي عنده صلاحية «اختيار السطر عند تكرار رقم القطعة» يشوف كل الأسطر (سطر 1 من 2...) ويختار. بدونها يُجرد السطر الافتراضي: أول سطر غير معدود. إعادة العد تبقى على السطر المحدد بالطلب.
- كل صفحات القوائم فيها فلتر سنة الجرد. أزرار «تصدير حسب الفلتر» تصدّر نفس السنة والبحث والعرض الظاهر بالصفحة.
- **تصدير قطع الغيار** (`/Parts/Export`): زرّا «تصدير حسب الفلتر» و«تصدير الأجزاء غير المعدودة» بصفحة قطع الغيار مسموحين للمسؤول الرئيسي والسوبر أدمن والأدمن والمحاسب ومدير الحسابات (`AdminScope.CanExportParts`). الملف بيه فقط الفروع اللي يشوفها الحساب بالصفحة. باقي الأدوار تشوف الصفحة بدون التصدير.
- **صفحة المركبات** (`/Cars`): تعرض بقائمة وحدة **شاصي مجرود** (VIN ممسوح من التطبيق) و**شاصي غير مجرود** (VIN وارد بملف الجلسة ولم ينمسح بعد)، كل صف بشارة حالة. الجلسة الافتراضية هي الجلسة المفتوحة أو آخر جلسة (لأن «غير مجرود» يخص ملف جلسة وحدة)، وتكدر تختار جلسة ثانية. الفلاتر: الحالة (الكل / مجرود / غير مجرود) والفرع والمستودع والموظف والبحث. فلتر الموظف (موظف التطبيق اللي مسح الشاصي) يشمل المجرود فقط، فاختياره يخفي غير المجرود لأنه ما إله ماسح. نطاق الفرع/المخزن يتفرض بالخدمة (`VinService`) قبل الفلاتر، فالفلتر يضيّق فقط ولا يفتح فرع ثاني. زر «تصدير حسب الفلتر» (`/Cars/Export`) يصدّر نفس الصفوف بالضبط اللي تعرضها الصفحة (نفس الجلسة والبحث والفلاتر) مع عمود `Status` (`Scanned` / `Not Scanned`)، وهو مسموح للمسؤول الرئيسي والسوبر أدمن والأدمن والمحاسب ومدير الحسابات فقط (`AdminScope.CanExportCars`)؛ مدير المخزن ومدير قطع الغيار ومدير مخزن المركبات يشوفون الصفحة بدون التصدير. قائمة «تصدير» القديمة (الكل/للفرع/للمسؤول/للمستخدم) تبقى للمسؤول الرئيسي والسوبر أدمن والأدمن فقط.

### بيانات وتجربة شاملة
- [سيناريو اللوحة والتطبيق باللهجة العراقية](docs/TEST-SCENARIO.ar.md): أوامر وندوز، الحسابات، النتائج المتوقعة والحالات السلبية.
- [باركودات وستيكرات قابلة للطباعة](docs/test-barcodes.html): تشتغل بدون إنترنت.
- [تفاصيل HTTPS والاعتمادية وحدود التحقق](docs/LIVE-READINESS.md).
- بيانات التجربة اختيارية: `Seed__Demo=true` حصراً في `Development`، وكلمة سر الحسابات الجديدة من `Seed__DemoPassword` (افتراضياً `Test1234`). لا تغيّر حسابات أو بيانات موجودة.

### الاختبارات
```bash
dotnet build HyundaiStock.sln -c Release
dotnet test HyundaiStock.sln -c Release
# Smoke HTTP: على سيرفر محلي منفصل وقاعدة فارغة مخصصة للاختبار فقط.
# يحتاج requests وopenpyxl؛ لا تشغله على بيانات الشغل أو مع Demo seed.
BASE=http://127.0.0.1:5080 HYUNDAI_SMOKE_ADMIN_PHONE=<test-admin-phone> HYUNDAI_SMOKE_ADMIN_PASSWORD=<test-admin-password> python3 tests/smoke.py
```
الـ smoke ينشئ ويعدّل ويحذف بيانات اختبار، ويشغّل 150 فحص للصفحات والـ API والتصدير والصلاحيات. `SMOKE_RESULTS` يحدد مسار تقرير JSON اختياري. اختبارات .NET تستخدم قواعد مؤقتة مستقلة؛ فحص الكاميرا وOCR وأذونات الهاتف يدوي حسب السيناريو.

## English

### Mobile API (`/api/v1`, Bearer JWT)
All responses: `{ success, message, data, errors }`; lists: `data = { items, page, pageSize, totalCount, totalPages }`.

| Method | Path | Purpose |
|---|---|---|
| POST | `auth/login` | phone + password → JWT (rate limited) |
| GET | `me` | profile, branches, warehouses, `countType` (`parts` \| `vehicles` \| `both` \| `shipments` \| `parts_shipments` \| `vehicles_shipments` \| `all`), `canCountParts`, `canScanVins`, `canCountShipments`, `isGuest` (view only: counts, scans and requests return 403) |
| GET | `sessions/current` | in-progress stocktaking session |
| GET | `parts?search=&warehouseId=&page=&pageSize=` | parts in the user's warehouses. `isCounted` and `countedBy` (name) for every row; the counted quantity, location and time only for the user who counted it |
| GET | `parts/{id}` | part details |
| POST | `counts` | submit a count (`partId` or `partNumber`+`warehouseId`, `quantity`, `location`, `latitude`, `longitude`). Saved directly whatever the variance. A row counted by another user returns 409 with `data.countedBy`; the user who counted it may count it again. 403 if the user's count type excludes parts |
| GET | `shipments?search=&page=&pageSize=` | imported shipments (`invoiceNo`, `lines`, `countedLines`). 403 unless the user's count type includes shipments; the built-in app guest gets an empty list |
| GET | `shipments/lines?invoiceNo=&caseNo=&code=&search=&counted=&mine=&page=&pageSize=` | lines to count: `id`, `invoiceNo`, `caseNo`, `partNumber`, `description`, `isCounted`, `countedBy`; the counted quantity and time only for the user who counted it. Never the shipped quantity or the price (blind count). `code` = scanned part number, matched without spaces, dashes or dots |
| POST | `shipments/counts` | count one line: `lineId` or `invoiceNo`+`caseNo`+`partNumber`, `quantity` (0–1,000,000). No location needed; `latitude`/`longitude` are optional but must be real if sent. A line counted by another user returns 409 with `data.countedBy`; the user who counted it may count it again |
| GET | `app/update?platform=android&build=3` | **no login needed.** Is there a newer app build? Returns `available`, `required` (forced update), `versionName`, `buildNumber`, `notes`, `downloadUrl` (https link), all null when up to date. The main admin publishes versions on the dashboard page «تحديثات التطبيق» (`/AppReleases`) with the link of the APK (or the store page); the file is never stored on the server |
| POST | `vins/scan` | scan a VIN (17 chars, GPS required). 403 if the user's count type excludes vehicles. 409 `هذا الشاصي ممسوح من قبل الموظف <name>` (`data.scannedBy`, `data.scannedByMe`) if the VIN was already scanned in the session |
| GET | `vins` | my scanned VINs (a dashboard-made guest gets every VIN scanned in its warehouses; the built-in app guest gets sample VINs) |
| POST | `auth/guest` | guest sign-in, no credentials → view-only JWT for the built-in guest (sample data only, never real inventory). 403 when guest entry is turned off |
| POST | `me/delete` | delete my own account (`password`). Disables it at once, erases phone and password, keeps count history |
| POST/GET | `vin-corrections` | request / list VIN corrections |
| GET | `recounts` | my recount tasks |
| POST | `recounts/{id}/submit` | submit a recount |
| GET | `history?type=part\|vin` | my history in the current session |
| POST | `parts/{id}/recount-ask` | the user who counted a part asks an admin to recount it |

`qty-requests` endpoints were removed (404).

Disabled users are rejected at login and on every token validation (JWT `OnTokenValidated`). Errors are JSON (`401`, `403`, `404`, `500`).

### Configuration
No secrets in `appsettings.json`. Required at runtime: `ConnectionStrings:Default`, `Jwt:Key` (≥ 32 bytes). The main admin is seeded once from `Seed:*` (never hard-coded). `appsettings.Development.json` is git-ignored; copy the `.example` file.

### Migrations
```bash
dotnet ef migrations add <Name> --project src/HyundaiStock.Infrastructure --startup-project src/HyundaiStock.Web --output-dir Data/Migrations
dotnet ef migrations script --project src/HyundaiStock.Infrastructure --startup-project src/HyundaiStock.Web -o db/initial-sqlserver.sql
```
SQLite (dev only) uses `EnsureCreated`.

## Store pages / صفحات المتجر

- `/privacy`: سياسة الخصوصية العامة. نفس نص شاشة الخصوصية بالتطبيق؛ رابطها يروح لـ App Store Connect وGoogle Play.
- `/delete-account`: حذف حساب مستخدم التطبيق من الويب برقم الهاتف وكلمة المرور (شرط Google Play). نفس أثر `me/delete`.
