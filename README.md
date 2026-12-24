<div dir="rtl">

![قاعتي: لوحة الأستاذ، وشاشة تلميذ مقفلة، وشاشة تلميذ أثناء اختبار](docs/images/hero.png)

# قاعتي (MyClassRoom)

برنامج مجاني ومفتوح المصدر لأساتذة الإعلام الآلي: يقفل شاشات التلاميذ، ويعرض شاشتك عليهم، ويرسل الاختبارات ويصحّحها، كل ذلك من حاسوبك.
يعمل على الشبكة المحلية **بدون إنترنت**، وعلى الحواسيب القديمة، من **Windows 7 إلى Windows 11**.

**[تحميل آخر إصدار](https://github.com/m-devops-dz/teacher-helper/releases/latest)** · [المميزات](#ماذا-يفعل) · [التثبيت](#التثبيت) · [النسختان](#نسختان) · [الجديد](docs/CHANGELOG.md) · [قناة تلجرام](https://t.me/info_teacher_helper) · [English](#english)

الإصدار الحالي: **v1.3.79** · لغات البرنامج: العربية، الفرنسية، الإنجليزية، الروسية

## ماذا يفعل؟

### ترى كل القسم في نافذة واحدة

![لوحة الأستاذ وفيها شاشات 15 حاسوباً](docs/images/teacher-dashboard.png)

- صورة مصغّرة لكل شاشة، مع اسم التلميذ (أو التلميذين على الحاسوب نفسه).
- يد برتقالية عندما يطلب تلميذ المساعدة، وعلامة على من توقف عن العمل أو تأخر في المهام.
- نقرتان على أي حاسوب لمشاهدة شاشته، ثم التحكم فيه عن بعد إن أردت.

### تقفل الشاشات بنقرة

<table>
<tr>
<td width="50%"><img src="docs/images/class-locked.png" alt="لوحة الأستاذ وكل الحواسيب مقفلة"></td>
<td width="50%"><img src="docs/images/student-lock.png" alt="شاشة التلميذ المقفلة وعليها: تابع مع الأستاذ"></td>
</tr>
<tr>
<td align="center">عند الأستاذ</td>
<td align="center">عند التلميذ</td>
</tr>
</table>

تختار النص وصورة الخلفية، أو رسالة جاهزة مثل «اكتب الدرس» بالزر الأيمن على «قفل». تتوقف لوحة المفاتيح والفأرة حتى تفتح القفل، ويُفتح وحده بعد 5 دقائق إذا انقطع اتصال حاسوبك.

### تعرض شاشتك على الجميع

- **فيديو** لحركة سلسة، أو **RDP** لنص حاد واستهلاك قليل للشبكة.
- يرى التلاميذ مؤشر الفأرة ونقراتك وأزرار لوحة المفاتيح التي تضغطها.
- بعد العرض بالفيديو يستطيع التلميذ **إعادة مشاهدته** على حاسوبه.
- يمكنك أيضاً عرض شاشة تلميذ على بقية القسم.

### تنشئ الاختبارات وتصحَّح وحدها

<table>
<tr>
<td width="50%"><img src="docs/images/quiz-editor.png" alt="محرر الاختبارات"></td>
<td width="50%"><img src="docs/images/student-quiz.png" alt="سؤال بالصور كما يراه التلميذ"></td>
</tr>
<tr>
<td align="center">تكتب الأسئلة</td>
<td align="center">يجيب التلميذ</td>
</tr>
<tr>
<td><img src="docs/images/quiz-results.png" alt="النتائج المباشرة لكل تلميذ"></td>
<td><img src="docs/images/quiz-report.png" alt="تقرير تلميذ بصيغة PDF"></td>
</tr>
<tr>
<td align="center">تتابع النتائج مباشرة</td>
<td align="center">يُحفظ تقرير لكل تلميذ</td>
</tr>
</table>

- اختيار من متعدد، وترتيب، وملء فراغات بالسحب، مع صور ومؤقت.
- إذا أعيد تشغيل حاسوب التلميذ يكمل من حيث توقف.
- النتائج في Excel وPDF، ويمكن كتابة النقاط في ملف المدرسة.
- استيراد أسئلة يكتبها الذكاء الاصطناعي، و9 اختبارات جاهزة في مجلد [quiz](quiz).

### ترتّب الحواسيب كما هي في القاعة

![مخطط القاعة](docs/images/room-plan.png)

اسحب كل حاسوب إلى مكانه، فتعرف مباشرة أين يجلس من يطلب المساعدة.

### تحمي الحواسيب وتجهّزها

<img src="docs/images/settings.png" alt="صفحة الحماية في الإعدادات" width="70%">

- منع تغيير شبكة الواي فاي ووضع الطائرة، وتعطيل مدير المهام.
- إغلاق كل البرامج المفتوحة قبل دخول الفوج التالي.
- إيقاف الحواسيب أو إعادة تشغيلها، وتحديث برنامج التلميذ من مكانك.

### وأيضاً

- **الملفات:** ترسلها إلى التلاميذ، ويرسلون إليك أعمالهم بالزر الأيمن ← «إرسال إلى الأستاذ».
- **الأفواج:** قوائم التلاميذ حسب جدول التوقيت، والحضور، وقائمة مهام تتابع تقدّم كل تلميذ فيها.
- **التشغيل:** تفتح موقعاً أو برنامجاً على كل الحواسيب.
- **إضافات تفعّلها عند الحاجة:** Deep Freeze، و«تجميد قاعتي» (بديل مجاني له)، ولغات لوحة المفاتيح، ودقة الشاشة، وWake‑on‑LAN.

## التثبيت

تحتاج إلى حاسوب للأستاذ وحواسيب التلاميذ على الشبكة نفسها. الأفضل ربط حاسوب الأستاذ بالراوتر بكابل.

1. حمّل ملف zip من [صفحة الإصدارات](https://github.com/m-devops-dz/teacher-helper/releases/latest) وفكّه في مجلد واحد على مفتاح USB:
   - الأستاذ: `MyClassRoom-Teacher-Setup.exe`
   - التلميذ: `MyClassRoom-Student-Setup.exe`
2. شغّل مثبّت **الأستاذ** من المفتاح واختر كلمة سر القسم. يكتب المثبّت ملف `class.json` بجانبه: لا تحذفه.
3. شغّل مثبّت **التلميذ** من المفتاح نفسه على كل حاسوب. يأخذ الإعدادات من `class.json` ولا يطرح أسئلة.

تظهر الحواسيب في لوحة الأستاذ وحدها.

> **حواسيب Windows 7:** ملف الإصدار لأنظمة Windows 8 إلى 11. ولأنظمة Windows 7 مثبّتات خاصة في اسمها `Win7` غير مرفوعة حالياً، ويبنيها `build.ps1` من المصدر.
>
> **لا يظهر أي حاسوب؟** عطّل «عزل العملاء» (AP / Client Isolation) في الراوتر.

التفاصيل وحل المشاكل في [دليل التثبيت والاستعمال](docs/دليل-التثبيت.md).

## نسختان

| | الكاملة | الخفيفة |
|---|---|---|
| **النظام** | Windows 7 SP1 إلى 11 | Windows 7 (حتى بدون SP1) إلى 11 |
| **يحتاج <bdi dir="ltr">.NET</bdi>** | نعم، 4.5 (موجود في Windows 8 وما بعده) | لا |
| **الذاكرة عند التلميذ** | 60 إلى 100 م.ب | نحو 8 م.ب |
| **القفل والعرض والمراقبة والملفات** | نعم | نعم |
| **الاختبارات والحضور والمهام والحماية** | نعم | لا |
| **اللغات** | 4 لغات | العربية فقط |

تعمل النسختان معاً في القاعة نفسها، وكلتاهما لأنظمة 32 و64 بت. استعمل الخفيفة للحواسيب الضعيفة جداً.

<details>
<summary>صورة لوحة الأستاذ الخفيفة</summary>

![لوحة الأستاذ في النسخة الخفيفة](docs/images/teacher-rust.png)

</details>

## للمطوّرين

<details>
<summary>البناء من المصدر</summary>

**النسخة الكاملة** (<bdi dir="ltr">.NET SDK 8</bdi>، و <bdi dir="ltr">Inno Setup 6</bdi> للمثبّتات):

<div dir="ltr">

```powershell
.\installer\tools\download.ps1       # once: ffmpeg, ffplay, offline .NET 4.8
.\build.ps1 -NoInstaller -NoBump     # both programs only -> publish\
.\build.ps1                          # release: new version, installers and zips -> dist\
```

</div>

المثبّتات تحتاج أيضاً إلى أدوات تُبنى مرة واحدة (ffmpeg لأنظمة 32 بت، و`dfctl.exe`، و`FreezSetup.exe`)؛ يذكر `build.ps1` ما ينقص منها وكيف يُبنى.

**النسخة الخفيفة** (<bdi dir="ltr">Rust 1.77.2</bdi> في مجلد <bdi dir="ltr"><code>.toolchain</code></bdi>):

<div dir="ltr">

```powershell
.\build-student-rust.ps1 -Test
.\build-student-rust.ps1 -Arch x86 -Installer
.\build-teacher-rust.ps1 -Arch x86 -Installer
```

</div>

</details>

<details>
<summary>الترجمة</summary>

النص العربي في الكود هو المفتاح: <bdi dir="ltr"><code>L.T("النص")</code></bdi> في C#‎ و <bdi dir="ltr"><code>{sh:T 'النص'}</code></bdi> في XAML، والترجمات في `lang`.

<div dir="ltr">

```powershell
python tools\i18n\l10n.py extract       # add new texts to lang\*.json
python tools\i18n\l10n.py missing fr    # texts without a French translation
```

</div>

لإضافة لغة: ملف جديد في `lang` مثل `es.json`، وسطر في `L.Languages` داخل [L10n.cs](src/TeacherHelper.Shared/L10n.cs)، ونصوص المثبّتات في [messages.iss](installer/messages.iss).

</details>

<details>
<summary>منافذ الشبكة</summary>

| المنفذ | الاستعمال |
|---|---|
| UDP 47700 | اكتشاف حاسوب الأستاذ |
| TCP 47701 | الأوامر والاختبارات والصور المصغّرة |
| TCP 47702، UDP 47710 | عرض شاشة الأستاذ (فيديو) |
| TCP 47703 | الملفات |
| TCP 47704 | مشاهدة شاشة تلميذ والتحكم فيها |
| TCP 47705، UDP 47711 | اختبار الشبكة |
| TCP 47706 | عرض الشاشة بطريقة RDP |

الأوامر موقّعة بكلمة سر القسم (HMAC-SHA256).

</details>

خريطة الكود وقواعده في [CLAUDE.md](CLAUDE.md)، وتفاصيل النسخة الخفيفة في [rust-student-win7sp0.md](docs/rust-student-win7sp0.md)، وقياسات بث الشاشة في [video-benchmark.md](docs/video-benchmark.md).

## الرخصة

قاعتي برنامج حر برخصة [GNU GPL v3](LICENSE) أو أي إصدار أحدث منها: يمكنك استعماله وتعديله وتوزيعه، بشرط أن تبقى النسخ التي توزعها بالرخصة نفسها ومعها كودها المصدري.
البرامج المرفقة، مثل FFmpeg، مذكورة في [THIRD-PARTY.txt](THIRD-PARTY.txt).

الأسماء في الصور وهمية. مصادر صور الأسئلة ورخصها في [مصادر الصور](<quiz/مصادر الصور.txt>).

</div>

## English

MyClassRoom is a free, open-source classroom manager for school computer rooms, an alternative to NetSupport School. The teacher can
lock screens, share a screen, watch and control student PCs, run quizzes that mark themselves, exchange files and take
attendance. It works on the local network without Internet, on Windows 7 to 11 (32 and 64-bit).

The program is available in Arabic, French, English and Russian. To install it, download the zip from the
[latest release](https://github.com/m-devops-dz/teacher-helper/releases/latest) (Windows 8 to 11), run the teacher setup from a USB stick,
then the student setup from the same folder on each PC. News: [Telegram channel](https://t.me/info_teacher_helper).
Licence: [GNU GPL v3](LICENSE) or later.
