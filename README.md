# مساعد الأستاذ (Teacher Helper) — فرع `legacy-windows`

بديل مجاني ومبسّط لـ NetSupport School: قفل الشاشات، عرض شاشة الأستاذ، صور مصغرة لشاشات التلاميذ، مشاهدة شاشة تلميذ
مع مؤشر كبير والتحكم عن بعد، طلب المساعدة وعلامة «خامل»، شبكات الواي فاي المسموحة، تشغيل المواقع والبرامج،
إرسال الملفات، الاختبارات (فرض / امتحان / نشاط، نقاط لكل سؤال، عدة إجابات صحيحة) مع النتائج المباشرة وتقرير PNG محفوظ تلقائياً، إيقاف التشغيل، وتنظيف سطح المكتب بين الأفواج.
هذا الفرع يعمل على **ويندوز 7 إلى 11** (64 بت) بدون إنترنت، وعلى حاسوب أستاذ ضعيف.

| | فرع `main` | فرع `legacy-windows` |
|---|---|---|
| ويندوز | 10 / 11 | **7 SP1 → 11** |
| المنصة | .NET 8 (exe ‏68 MB) | **.NET Framework 4.5** (exe ‏~100 KB، مدمج في 8/8.1/10/11) |
| عرض الشاشة | Sunshine + Moonlight: ترميز لكل تلميذ، إقران | **FFmpeg: ترميز واحد للقسم كله**، Multicast + رجوع تلقائي للإرسال الفردي، بلا إقران |
| حجم المثبّتات | 95 + 134 MB | **29 + 29 MB** |

- دليل التثبيت والاستعمال: [docs/دليل-التثبيت.md](docs/دليل-التثبيت.md)
- قياسات ترميز الفيديو (لماذا هذه الإعدادات): [docs/video-benchmark.md](docs/video-benchmark.md)

## البناء

المتطلبات: .NET SDK 8 (يبني net45)، و Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\installer\tools\download.ps1   # مرة واحدة: ffmpeg.exe / ffplay.exe (gyan.dev essentials) + .NET 4.8 offline
# اختياري: FFmpeg مصغّر (9 و12 ميغا بدل 100): في MSYS2 MINGW64 — راجع رأس الملف
#   bash installer/tools/build-ffmpeg.sh <مجلد مصدر FFmpeg>
.\build.ps1                      # publish\ + dist\ (المثبّتان + مثبّت .NET لويندوز 7)
```

## البنية

```
src/TeacherHelper.Shared    مصدر مشترك يُترجم داخل كل برنامج: البروتوكول، التوقيع (HMAC)، JSON، Win32
src/TeacherHelper.Teacher   الأستاذ (WPF): ClassServer, ScreenCaster (FFmpeg + Multicast + Relay), FileServer, Quiz, TeacherController,
                            StudentViewer + StudentViewWindow (مشاهدة تلميذ: FFmpeg → BGRA), WifiDialog
src/TeacherHelper.Student   التلميذ (WPF، أيقونة فقط): TeacherLink, StreamReceiver, ViewerController (ffplay), LockScreen, DesktopCleaner,
                            FileReceiver, ThumbnailSender, QuizWindow, StudentActions, ScreenSender (FFmpeg), PointerOverlay,
                            InputInjector, WifiGuard (wlanapi), ActivityMonitor
installer/                  Inno Setup
```

**الاتصال:** إشارة UDP موقّعة (47700) لاكتشاف الأستاذ، قناة تحكم TCP موقّعة (47701)، بث الشاشة
MPEG‑TS/H.264 على Multicast ‏`239.255.47.1:47710` (TTL=1) ونسخة TCP فردية (47702، برمز سري لكل جلسة عرض)،
وتحميل الملفات عبر TCP ‏(47703، برمز سري لكل إرسال، قابل للاستئناف). مشاهدة شاشة تلميذ: يتصل التلميذ بالأستاذ على TCP
‏47704 (رمز سري لكل مشاهدة) ويرسل H.264؛ المؤشر والتحكم وطلب المساعدة والواي فاي تمر في قناة التحكم مع الصور المصغرة والاختبارات.
