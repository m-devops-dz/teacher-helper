; Texts of both setups in each language (common.iss includes this). %n = new line, %1 = value filled in by the script.
; The language is picked in the teacher setup and saved in class.json for the student setups (see common.iss).

[CustomMessages]
ar.StudentAppName=قاعتي - التلميذ
en.StudentAppName=MyClassRoom - Student
fr.StudentAppName=MyClassRoom - Élève
ru.StudentAppName=MyClassRoom - Ученик

ar.TeacherAppName=قاعتي - الأستاذ
en.TeacherAppName=MyClassRoom - Teacher
fr.TeacherAppName=MyClassRoom - Professeur
ru.TeacherAppName=MyClassRoom - Учитель

ar.ShortcutName=قاعتي
en.ShortcutName=MyClassRoom
fr.ShortcutName=MyClassRoom
ru.ShortcutName=MyClassRoom

ar.QuizzesShortcut=اختبارات قاعتي
en.QuizzesShortcut=MyClassRoom quizzes
fr.QuizzesShortcut=Tests MyClassRoom
ru.QuizzesShortcut=Тесты MyClassRoom

ar.NeedSP1=هذا الحاسوب يعمل بويندوز 7 بدون الحزمة الخدمية الأولى (SP1).%n%nيجب تحديث ويندوز 7 إلى Service Pack 1 (SP1) أولاً حتى يمكن تثبيت .NET Framework وهذا البرنامج.
en.NeedSP1=This PC runs Windows 7 without Service Pack 1 (SP1).%n%nUpdate Windows 7 to Service Pack 1 (SP1) first, so that .NET Framework and this program can be installed.
fr.NeedSP1=Ce PC fonctionne sous Windows 7 sans le Service Pack 1 (SP1).%n%nMettez d'abord Windows 7 à jour avec le Service Pack 1 (SP1) pour pouvoir installer .NET Framework et ce programme.
ru.NeedSP1=На этом компьютере Windows 7 без пакета обновления 1 (SP1).%n%nСначала обновите Windows 7 до Service Pack 1 (SP1), чтобы можно было установить .NET Framework и эту программу.

ar.NeedDotNetFile=هذا الحاسوب يحتاج .NET Framework 4.5 أو أحدث.%n%nضع الملف %1 بجانب هذا المثبّت ثم أعد المحاولة.
en.NeedDotNetFile=This PC needs .NET Framework 4.5 or newer.%n%nPut the file %1 next to this setup and try again.
fr.NeedDotNetFile=Ce PC a besoin de .NET Framework 4.5 ou plus récent.%n%nPlacez le fichier %1 à côté de ce programme d'installation et réessayez.
ru.NeedDotNetFile=Этому компьютеру нужен .NET Framework 4.5 или новее.%n%nПоложите файл %1 рядом с этим установщиком и повторите.

ar.NeedWin7Setup=هذا الحاسوب يحتاج .NET Framework 4.5 أو أحدث (ويندوز 7).%n%nاستعمل مثبّت ويندوز 7 (اسمه ينتهي بـ -Win7) مع الملف %1 بجانبه.
en.NeedWin7Setup=This PC needs .NET Framework 4.5 or newer (Windows 7).%n%nUse the Windows 7 setup (its name ends in -Win7) with the file %1 next to it.
fr.NeedWin7Setup=Ce PC a besoin de .NET Framework 4.5 ou plus récent (Windows 7).%n%nUtilisez le programme d'installation Windows 7 (son nom finit par -Win7) avec le fichier %1 à côté.
ru.NeedWin7Setup=Этому компьютеру нужен .NET Framework 4.5 или новее (Windows 7).%n%nИспользуйте установщик для Windows 7 (имя заканчивается на -Win7) с файлом %1 рядом.

ar.InstallingDotNet=تثبيت .NET Framework (قد يستغرق بضع دقائق)...
en.InstallingDotNet=Installing .NET Framework (this may take a few minutes)...
fr.InstallingDotNet=Installation de .NET Framework (cela peut prendre quelques minutes)...
ru.InstallingDotNet=Установка .NET Framework (может занять несколько минут)...

ar.DotNetFailed=تعذر تثبيت .NET Framework. تأكد من تحديث ويندوز 7 (SP1 والتحديثات الأساسية) ثم أعد تشغيل الحاسوب وحاول مجدداً.
en.DotNetFailed=.NET Framework could not be installed. Make sure Windows 7 is up to date (SP1 and the essential updates), then restart the PC and try again.
fr.DotNetFailed=Impossible d'installer .NET Framework. Vérifiez que Windows 7 est à jour (SP1 et mises à jour essentielles), puis redémarrez le PC et réessayez.
ru.DotNetFailed=Не удалось установить .NET Framework. Убедитесь, что Windows 7 обновлена (SP1 и основные обновления), перезагрузите компьютер и повторите.

ar.ClassSettings=إعدادات القسم
en.ClassSettings=Class settings
fr.ClassSettings=Paramètres de la classe
ru.ClassSettings=Настройки класса

ar.ClassPasswordTitle=كلمة سر القسم
en.ClassPasswordTitle=Class password
fr.ClassPasswordTitle=Mot de passe de la classe
ru.ClassPasswordTitle=Пароль класса

ar.ClassPasswordLabel=كلمة سر القسم:
en.ClassPasswordLabel=Class password:
fr.ClassPasswordLabel=Mot de passe de la classe :
ru.ClassPasswordLabel=Пароль класса:

ar.ClassPasswordRequired=كلمة سر القسم مطلوبة.
en.ClassPasswordRequired=The class password is required.
fr.ClassPasswordRequired=Le mot de passe de la classe est obligatoire.
ru.ClassPasswordRequired=Пароль класса обязателен.

ar.WrongPassword=كلمة السر غير صحيحة.
en.WrongPassword=Wrong password.
fr.WrongPassword=Mot de passe incorrect.
ru.WrongPassword=Неверный пароль.

ar.Ok=موافق
en.Ok=OK
fr.Ok=OK
ru.Ok=ОК

ar.Cancel=إلغاء
en.Cancel=Cancel
fr.Cancel=Annuler
ru.Cancel=Отмена

; ---------------------------------------------------------------- student setup

ar.StudentClassPrompt=أدخل نفس كلمة سر القسم المستعملة عند تثبيت برنامج الأستاذ.%nنصيحة: ضع بجانب هذا المثبّت ملف class.json (يُنشئه مثبّت الأستاذ)، أو ملف password.txt فيه كلمة السر فقط (اكتبه بالمفكرة Notepad)، ولن يُطرح هذا السؤال.
en.StudentClassPrompt=Enter the same class password used when installing the teacher program.%nTip: put next to this setup the class.json file (made by the teacher setup), or a password.txt file holding only the password (written in Notepad), and this question will not be asked.
fr.StudentClassPrompt=Saisissez le même mot de passe de classe que lors de l'installation du programme du professeur.%nAstuce : placez à côté de ce programme d'installation le fichier class.json (créé par l'installation du professeur), ou un fichier password.txt contenant seulement le mot de passe (écrit avec le Bloc-notes), et cette question ne sera pas posée.
ru.StudentClassPrompt=Введите тот же пароль класса, что и при установке программы учителя.%nСовет: положите рядом с этим установщиком файл class.json (его создаёт установщик учителя) или файл password.txt только с паролем (в Блокноте) — и этот вопрос не будет задан.

ar.TeacherIpLabel=عنوان IP لحاسوب الأستاذ (اختياري، اتركه فارغاً):
en.TeacherIpLabel=IP address of the teacher PC (optional, leave empty):
fr.TeacherIpLabel=Adresse IP du PC du professeur (facultatif, laissez vide) :
ru.TeacherIpLabel=IP-адрес компьютера учителя (необязательно, оставьте пустым):

ar.RegisteringAutostart=تسجيل التشغيل التلقائي...
en.RegisteringAutostart=Registering automatic start...
fr.RegisteringAutostart=Enregistrement du démarrage automatique...
ru.RegisteringAutostart=Регистрация автозапуска...

ar.StudentNotInstalled=برنامج التلميذ غير مثبت على هذا الحاسوب.
en.StudentNotInstalled=The student program is not installed on this PC.
fr.StudentNotInstalled=Le programme élève n'est pas installé sur ce PC.
ru.StudentNotInstalled=Программа ученика не установлена на этом компьютере.

ar.TeacherPcRefused=برنامج الأستاذ مثبت على هذا الحاسوب: لا يُثبَّت برنامج التلميذ على حاسوب الأستاذ.
en.TeacherPcRefused=The teacher program is installed on this PC: the student program is not installed on the teacher's PC.
fr.TeacherPcRefused=Le programme du professeur est installé sur ce PC : le programme élève ne s'installe pas sur le PC du professeur.
ru.TeacherPcRefused=На этом компьютере установлена программа учителя: программа ученика на компьютер учителя не устанавливается.

ar.StudentStopFailed=تعذر إغلاق برنامج التلميذ القديم. أعد تشغيل الحاسوب ثم أعد المحاولة.
en.StudentStopFailed=The old student program could not be closed. Restart the PC and try again.
fr.StudentStopFailed=Impossible de fermer l'ancien programme élève. Redémarrez le PC et réessayez.
ru.StudentStopFailed=Не удалось закрыть старую программу ученика. Перезагрузите компьютер и повторите.

ar.UninstallStudentTitle=إلغاء تثبيت برنامج التلميذ
en.UninstallStudentTitle=Uninstall the student program
fr.UninstallStudentTitle=Désinstaller le programme élève
ru.UninstallStudentTitle=Удаление программы ученика

ar.UninstallPasswordPrompt=أدخل كلمة سر القسم لإلغاء تثبيت برنامج التلميذ:
en.UninstallPasswordPrompt=Enter the class password to uninstall the student program:
fr.UninstallPasswordPrompt=Saisissez le mot de passe de la classe pour désinstaller le programme élève :
ru.UninstallPasswordPrompt=Введите пароль класса, чтобы удалить программу ученика:

ar.UninstallHint=بدون كتابة: شغّل مثبّت التلميذ بالأمر /uninstall وبجانبه password.txt أو class.json.
en.UninstallHint=Without typing: run the student setup with /uninstall, with password.txt or class.json next to it.
fr.UninstallHint=Sans saisie : lancez l'installation élève avec /uninstall, avec password.txt ou class.json à côté.
ru.UninstallHint=Без ввода: запустите установщик ученика с ключом /uninstall, положив рядом password.txt или class.json.

; ---------------------------------------------------------------- teacher setup

ar.TeacherClassPrompt=اختر كلمة سر للقسم (حروف لاتينية وأرقام). ستُحفظ في ملف class.json بجانب هذا المثبّت:%nانسخ المجلد كاملاً إلى مفتاح USB، وسيُثبَّت برنامج التلميذ على كل حاسوب دون أي سؤال.%n%nنصيحة: اختر كلمة سر قصيرة (3 أحرف على الأكثر، مثل tp): تُطلب لإلغاء تثبيت برنامج التلميذ على كل حاسوب. يمكنك أيضاً وضع ملف password.txt (فيه كلمة السر فقط، بالمفكرة Notepad) بجانب مثبّت التلميذ بدلاً من class.json.
en.TeacherClassPrompt=Choose a class password (Latin letters and digits). It is saved in a class.json file next to this setup:%ncopy the whole folder to a USB stick, and the student program installs on each PC without any question.%n%nTip: choose a short password (3 characters at most, like tp): it is asked to uninstall the student program on each PC. You can also put a password.txt file (holding only the password, written in Notepad) next to the student setup instead of class.json.
fr.TeacherClassPrompt=Choisissez un mot de passe de classe (lettres latines et chiffres). Il est enregistré dans un fichier class.json à côté de ce programme d'installation :%ncopiez tout le dossier sur une clé USB, et le programme élève s'installera sur chaque PC sans aucune question.%n%nAstuce : choisissez un mot de passe court (3 caractères au plus, comme tp) : il est demandé pour désinstaller le programme élève sur chaque PC. Vous pouvez aussi placer un fichier password.txt (contenant seulement le mot de passe, écrit avec le Bloc-notes) à côté de l'installation élève au lieu de class.json.
ru.TeacherClassPrompt=Выберите пароль класса (латинские буквы и цифры). Он сохраняется в файле class.json рядом с этим установщиком:%nскопируйте всю папку на USB-флешку, и программа ученика установится на каждый компьютер без вопросов.%n%nСовет: выберите короткий пароль (не более 3 символов, например tp): он нужен для удаления программы ученика на каждом компьютере. Вместо class.json можно положить рядом с установщиком ученика файл password.txt (только пароль, в Блокноте).

ar.LongPassword=كلمة السر أطول من %1 أحرف.%n%nستحتاج إلى كتابتها على كل حاسوب لإلغاء تثبيت برنامج التلميذ (إلا بالأمر /uninstall مع class.json أو password.txt).%n%nهل تريد استعمالها رغم ذلك؟
en.LongPassword=The password is longer than %1 characters.%n%nYou will need to type it on each PC to uninstall the student program (except with /uninstall and class.json or password.txt).%n%nUse it anyway?
fr.LongPassword=Le mot de passe dépasse %1 caractères.%n%nIl faudra le saisir sur chaque PC pour désinstaller le programme élève (sauf avec /uninstall et class.json ou password.txt).%n%nL'utiliser quand même ?
ru.LongPassword=Пароль длиннее %1 символов.%n%nЕго придётся вводить на каждом компьютере для удаления программы ученика (кроме /uninstall с class.json или password.txt).%n%nВсё равно использовать?

ar.RemovingStudentHere=إزالة برنامج التلميذ من حاسوب الأستاذ...
en.RemovingStudentHere=Removing the student program from the teacher PC...
fr.RemovingStudentHere=Suppression du programme élève du PC du professeur...
ru.RemovingStudentHere=Удаление программы ученика с компьютера учителя...

ar.TeacherStopFailed=تعذر إغلاق برنامج الأستاذ القديم. أعد تشغيل الحاسوب ثم أعد المحاولة.
en.TeacherStopFailed=The old teacher program could not be closed. Restart the PC and try again.
fr.TeacherStopFailed=Impossible de fermer l'ancien programme du professeur. Redémarrez le PC et réessayez.
ru.TeacherStopFailed=Не удалось закрыть старую программу учителя. Перезагрузите компьютер и повторите.
