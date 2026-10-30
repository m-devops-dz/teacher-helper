# مساعد الأستاذ (Teacher Helper)

بديل مجاني ومبسّط لـ NetSupport School: قفل الشاشات، عرض شاشة الأستاذ (عبر Sunshine و Moonlight)، وتنظيف سطح المكتب بين الأفواج.

- دليل التثبيت والاستعمال: [docs/دليل-التثبيت.md](docs/دليل-التثبيت.md)
- المثبّتات بعد البناء: `dist\TeacherHelper-Teacher-Setup.exe` و `dist\TeacherHelper-Student-Setup.exe`

## البناء

المتطلبات: .NET 8 SDK، و Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\installer\tools\download.ps1   # مرة واحدة: تنزيل مثبّتي Moonlight و Sunshine الرسميين
.\build.ps1                      # publish\ (ملف exe واحد لكل برنامج) + dist\ (المثبّتات)
```

## البنية

```
src/TeacherHelper.Shared    البروتوكول، التوقيع (HMAC)، السجل، Win32
src/TeacherHelper.Teacher   تطبيق الأستاذ (WPF): ClassServer, TeacherController, MainWindow
src/TeacherHelper.Student   برنامج التلميذ (WPF، أيقونة فقط): TeacherLink, LockScreen, MoonlightController, DesktopCleaner
installer/                  سكربتات Inno Setup + تسجيل المهمة المجدولة
```

**الاتصال:** الأستاذ يبث إشارة UDP موقّعة كل ثانيتين على المنفذ 47700. كل تلميذ يتصل بالأستاذ عبر TCP على المنفذ 47701
ويبقى متصلاً (نبضة كل 5 ثوان). كل رسالة موقّعة بمفتاح جلسة مشتق من كلمة سر القسم ومن رقمين عشوائيين (واحد من كل طرف)،
مع رقم تسلسلي، فلا يمكن انتحال الأستاذ ولا إعادة إرسال رسائل مسجلة.

**الحالة المرغوبة:** الأستاذ يتذكر أي حاسوب يجب أن يكون مقفلاً أو يعرض الشاشة، ويعيد تطبيق ذلك عند إعادة اتصاله.

**مستقبلاً:** أنواع الرسائل `thumbnail` (صورة مصغرة لشاشة التلميذ) و `help` (طلب مساعدة) و `message` محجوزة في
[Protocol.cs](src/TeacherHelper.Shared/Protocol.cs)، وبطاقة الحاسوب في واجهة الأستاذ فيها مكان الصورة المصغرة.
