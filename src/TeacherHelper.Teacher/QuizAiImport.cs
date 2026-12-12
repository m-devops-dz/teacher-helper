using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Questions written by ChatGPT, Claude or another assistant from a lesson: the teacher copies the instructions
/// (<see cref="QuizAi.Prompt"/>) into the chat with the lesson (text or Word file), then pastes the answer here. The
/// assistant answers in a small JSON format; pictures cannot come that way, so it describes the picture to add
/// (<see cref="QuizQuestion.ImageHint"/>) and the teacher adds it with "صورة..." or "التقاط". Done at home: the app
/// itself needs no Internet.
/// </summary>
static class QuizAi
{
    /// <summary>The instructions for the assistant. The JSON keys stay in English: assistants follow them more reliably.</summary>
    /// <param name="total">The sum of all points the teacher wants (10, 15, 20), or 0 to let each question's difficulty decide.</param>
    public static string Prompt(int count, bool choice, bool order, bool gaps, string level, int total = 0)
    {
        var kinds = new List<string>();
        if (choice) kinds.Add(L.T("\"choice\" (اختيار من متعدد)"));
        if (order) kinds.Add(L.T("\"order\" (ترتيب)"));
        if (gaps) kinds.Add(L.T("\"gaps\" (ملء الفراغات)"));
        if (kinds.Count == 0) kinds.Add(L.T("\"choice\" (اختيار من متعدد)"));
        var sb = new StringBuilder();
        sb.AppendLine(L.T("أنت مساعد لأستاذ يُعدّ اختباراً لبرنامج القسم «قاعتي». أرفقتُ لك الدرس (نصاً أو ملف Word). أنشئ منه أسئلة."));
        sb.AppendLine();
        sb.AppendLine(L.T("المطلوب:"));
        sb.AppendLine(L.T("- عدد الأسئلة: {0}", count));
        if (level.Trim().Length > 0) sb.AppendLine(L.T("- المستوى: {0}", level.Trim()));
        sb.AppendLine(L.T("- أنواع الأسئلة (نوّع بينها): {0}", string.Join(L.T("، "), kinds)));
        sb.AppendLine(L.T("- الأسئلة من محتوى الدرس فقط، بلغة الدرس، قصيرة وواضحة، وتغطي أهم أفكاره."));
        sb.AppendLine();
        sb.AppendLine(L.T("قواعد كل نوع:"));
        if (choice)
        {
            sb.AppendLine(L.T("- choice: من 3 إلى 4 أجوبة في \"answers\"، أجوبة خاطئة معقولة. \"correct\" أرقام الأجوبة الصحيحة بدءاً من 1."));
            sb.AppendLine(L.T("  جواب صحيح واحد عادةً؛ أكثر من واحد فقط إذا قال نص السؤال «اختر كل الإجابات الصحيحة». لا تكتب «كل ما سبق»."));
            sb.AppendLine(L.T("  كل جواب خاطئ خاطئ فعلاً (لا صحيح جزئياً ولا صحيح في حالة أخرى)، ولا سؤال بصيغة النفي المزدوج."));
        }
        if (order)
        {
            sb.AppendLine(L.T("- order: من 3 إلى 6 عناصر في \"items\" مكتوبة بالترتيب الصحيح (البرنامج يخلطها للتلميذ). عناصر مختلفة بلا ترقيم."));
            sb.AppendLine(L.T("  فقط لتسلسل حقيقي له ترتيب واحد منطقي: خطوات عملية أو إجراء، مراحل زمنية، سبب ثم نتيجة، من الأصغر إلى الأكبر."));
            sb.AppendLine(L.T("  ممنوع: «رتّب حسب ورودها في الدرس»، وترتيب قائمة فوائد أو أنواع أو مكونات أو أمثلة لا يهم ترتيبها."));
        }
        if (gaps)
        {
            sb.AppendLine(L.T("- gaps: جملة أو فقرة قصيرة من الدرس يُستبدل فيها من 1 إلى 4 كلمات بالعلامات [1] و[2] و[3] و[4] بالترتيب."));
            sb.AppendLine(L.T("  يرى التلميذ الجملة وفي مكان كل علامة مربعاً فارغاً مرقّماً، وفوقها بطاقات الكلمات مخلوطة يسحب كل واحدة إلى مربعها."));
            sb.AppendLine(L.T("  \"gaps\" فيها الكلمة الصحيحة لكل فراغ بالترتيب (كلمة إلى ثلاث كلمات). \"extra\" من 0 إلى 3 كلمات خاطئة للتمويه."));
            sb.AppendLine(L.T("  \"text\" هو الجملة نفسها كاملة المعنى (لا تعليمة مثل «املأ الفراغات»: البرنامج يكتبها)."));
            sb.AppendLine(L.T("  الفراغ مكان كلمة مهمة (مصطلح، اسم أداة أو زر، رقم، مفهوم)، لا حرف جر ولا كلمة عامة. لا فراغان متلاصقان، والكلمة الصحيحة لا تتكرر في بقية الجملة."));
            sb.AppendLine(L.T("  كل البطاقات (الصحيحة والتمويه) مختلفة عن بعضها."));
            sb.AppendLine(L.T("  لكل فراغ كلمة صحيحة واحدة فقط: ممنوع فراغان تصح فيهما الكلمتان بالتبادل (مثل «يكون [1] أو [2]»، «[1] و[2]») — في هذه الحالة اترك فراغاً واحداً."));
            sb.AppendLine(L.T("  كلمات التمويه خاطئة قطعاً في كل الفراغات (لا مرادف ولا جواب مقبول)، وبنفس الصيغة النحوية لتبدو مقنعة."));
        }
        if (total > 0)
        {
            sb.AppendLine(L.T("- \"points\": عدد بأرباع النقطة (0.25، 0.5، 0.75، 1، 1.5، 2، 3...) حسب صعوبة السؤال وطوله، ومجموع نقاط كل الأسئلة يساوي {0} بالضبط (الاختبار على {1}).", total, total));
            sb.AppendLine(L.T("  احسب المجموع قبل الإرسال؛ إذا حذفت سؤالاً ضعيفاً فأعد توزيع النقاط حتى يبقى المجموع {0}.", total));
        }
        else sb.AppendLine(L.T("- \"points\": عدد بأرباع النقطة حسب صعوبة السؤال وطوله: عادةً 0.5 أو 1 أو 1.5 أو 2، وأكثر لترتيب طويل أو فراغات كثيرة."));
        sb.AppendLine(L.T("- \"image\" (اختياري): إذا كانت صورة تفيد السؤال (لقطة شاشة لزر أو نافذة، رسم من الدرس) صِفها في جملة قصيرة ليضيفها الأستاذ بنفسه. لا تضع روابط."));
        sb.AppendLine();
        sb.AppendLine(L.T("أجب بكتلة JSON واحدة فقط، دون أي شرح قبلها أو بعدها، بهذا الشكل بالضبط (علامات تنصيص مستقيمة \"، بلا تعليقات):"));
        sb.AppendLine();
        sb.AppendLine("```json");
        sb.AppendLine("{");
        sb.AppendLine(L.T("  \"title\": \"عنوان الاختبار\","));
        sb.AppendLine("  \"questions\": [");
        var examples = new List<string>();
        if (choice)
            examples.Add(L.T("    { \"type\": \"choice\", \"text\": \"نص السؤال؟\", \"answers\": [\"جواب 1\", \"جواب 2\", \"جواب 3\", \"جواب 4\"], \"correct\": [2], \"points\": 1, \"image\": \"\" }"));
        if (order)
            examples.Add(L.T("    { \"type\": \"order\", \"text\": \"رتّب خطوات ...\", \"items\": [\"الخطوة الأولى\", \"الخطوة الثانية\", \"الخطوة الثالثة\"], \"points\": 1 }"));
        if (gaps)
            examples.Add(L.T("    { \"type\": \"gaps\", \"text\": \"لحفظ الملف نضغط [1] ثم نختار [2].\", \"gaps\": [\"Ctrl+S\", \"المجلد\"], \"extra\": [\"Ctrl+P\"], \"points\": 1 }"));
        if (examples.Count == 0)
            examples.Add(L.T("    { \"type\": \"choice\", \"text\": \"نص السؤال؟\", \"answers\": [\"جواب 1\", \"جواب 2\", \"جواب 3\"], \"correct\": [1], \"points\": 1 }"));
        sb.AppendLine(string.Join(",\n", examples));
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine(L.T("قبل الإرسال راجع كل سؤال كأنك تلميذ ذكي، واحذف أو أعد كتابة كل سؤال لا يمرّ بهذه الأسئلة:"));
        sb.AppendLine(L.T("1. هل له جواب صحيح واحد فقط لا يُجادَل فيه؟ (ترتيب واحد ممكن، كلمة واحدة لكل فراغ، جواب واحد في الاختيار إلا إن طُلب أكثر)"));
        sb.AppendLine(L.T("2. لو أجاب التلميذ جواباً آخر مقبولاً منطقياً، هل سيُحسب خطأً؟ إن نعم فالسؤال مرفوض (بعد الاختبار يرى التلميذ تصحيحه والإجابات الصحيحة)."));
        sb.AppendLine(L.T("3. هل يقيس فهماً أو معرفة مفيدة، لا حفظ مكان جملة أو ترتيب الفقرات في الدرس؟"));
        sb.AppendLine(L.T("4. هل الأجوبة صحيحة حسب الدرس؟ وهل عدد الكلمات في \"gaps\" يساوي عدد العلامات [n] في النص؟ وهل JSON سليم؟"));
        sb.AppendLine(L.T("لا تكمّل العدد المطلوب بأسئلة ضعيفة: عدد أقل من الأسئلة الجيدة أفضل."));
        return sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    /// <summary>
    /// Reads the assistant's answer: the JSON may sit inside ```json fences or between some words; a list of questions
    /// alone is fine too. Questions that cannot be used are left out, with the reason in <paramref name="skipped"/>.
    /// </summary>
    public static List<QuizQuestion> Parse(string answer, out string? title, List<string> skipped)
    {
        title = null;
        var result = new List<QuizQuestion>();
        object? root = null;
        var json = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        // The answer as pasted first; then repaired copies, only if needed (« » and “ ” inside Arabic text are
        // normal characters, so they are touched only when the text does not read as it is).
        var cleaned = FromMarkdown(answer);
        var tries = new[] { answer, cleaned, Straight(answer), Straight(cleaned) };
        Exception? error = null;
        foreach (var attempt in tries.Distinct())
        {
            try
            {
                root = json.DeserializeObject(ExtractJson(attempt));
                error = null;
                break;
            }
            catch (Exception ex)
            {
                error ??= ex;
            }
        }
        if (error is not null || root is null)
            throw new FormatException(L.T("الجواب ليس بالصيغة المطلوبة (JSON). انسخ جواب الذكاء الاصطناعي كاملاً، أو اطلب منه: «أعد الجواب بصيغة JSON فقط داخل كتلة كود»."), error);
        IEnumerable<object> list;
        if (root is Dictionary<string, object> obj)
        {
            title = Str(obj, "title");
            list = Arr(obj, "questions");
        }
        else if (root is object[] array) list = array;
        else throw new FormatException(L.T("لم أجد قائمة أسئلة في الجواب."));

        int n = 0;
        foreach (var item in list)
        {
            n++;
            if (item is not Dictionary<string, object> q)
            {
                skipped.Add(L.T("السؤال {0}: صيغة غير مفهومة.", n));
                continue;
            }
            try
            {
                var question = Question(q);
                var problem = new Quiz { Questions = { question } }.Problem();
                if (problem is not null) skipped.Add(L.T("السؤال {0}: ", n) + problem.Replace(L.T("السؤال 1: "), ""));
                else result.Add(question);
            }
            catch (FormatException ex)
            {
                skipped.Add(L.T("السؤال {0}: {1}", n, ex.Message));
            }
        }
        return result;
    }

    static QuizQuestion Question(Dictionary<string, object> q)
    {
        var type = (Str(q, "type") ?? "choice").Trim().ToLowerInvariant();
        var question = new QuizQuestion
        {
            Text = (Str(q, "text") ?? Str(q, "question") ?? "").Trim(),
            Points = Points(q),
        };
        var hint = Str(q, "image")?.Trim();
        if (!string.IsNullOrEmpty(hint)) question.ImageHint = hint;

        switch (type)
        {
            case "order":
                question.Kind = QuizKind.Order;
                foreach (var t in Texts(q, "items")) question.Answers.Add(new QuizChoice { Text = t });
                if (question.Answers.Count > QuizQuestion.MaxItems) throw new FormatException(L.T("أكثر من {0} عناصر.", QuizQuestion.MaxItems));
                break;
            case "gaps":
                question.Kind = QuizKind.Gaps;
                var words = Texts(q, "gaps");
                var marks = QuizKinds.TextGaps(question.Text);
                if (marks.Count != words.Count) throw new FormatException(L.T("في النص {0} فراغات و{1} كلمات.", marks.Count, words.Count));
                for (int i = 0; i < words.Count; i++) question.Answers.Add(new QuizChoice { Text = words[i], Gap = i + 1 });
                foreach (var t in Texts(q, "extra").Take(QuizQuestion.MaxCards - words.Count)) question.Answers.Add(new QuizChoice { Text = t });
                break;
            case "choice":
            case "mcq":
            case "multiple":
                var answers = Texts(q, "answers");
                if (answers.Count > 6) throw new FormatException(L.T("أكثر من 6 أجوبة."));
                var correct = Correct(q, answers);
                for (int i = 0; i < answers.Count; i++) question.Answers.Add(new QuizChoice { Text = answers[i], Correct = correct.Contains(i) });
                question.Multiple = correct.Count > 1;
                break;
            default:
                throw new FormatException(L.T("نوع غير معروف: {0}", type));
        }
        return question;
    }

    /// <summary>Quotes changed by a word processor.</summary>
    static string Straight(string text) => text.Replace('\u201C', '"').Replace('\u201D', '"');

    /// <summary>Markdown escapes that JSON does not allow: "\[" etc. (JSON's own \" \\ \/ \n \u... stay).</summary>
    static readonly System.Text.RegularExpressions.Regex MarkdownEscape = new(@"\\([\[\]_*#`~>+\-.!(){}|<=&])");

    /// <summary>
    /// The JSON as the chat's "copy" button gives it when the assistant did not put it in a code block: copied as
    /// Markdown, with "\" at each line end (a line break), "&#x20;" for each leading space, and "\[" before brackets.
    /// </summary>
    static string FromMarkdown(string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\\[ \t]*(\r?\n)", "$1");
        text = System.Net.WebUtility.HtmlDecode(text);
        text = text.Replace('\u00A0', ' ');
        return MarkdownEscape.Replace(text, "$1");
    }

    /// <summary>The JSON part of the answer: from the first { or [ to the last } or ].</summary>
    static string ExtractJson(string text)
    {
        int fence = text.IndexOf("```", StringComparison.Ordinal);
        if (fence >= 0)
        {
            int start = text.IndexOf('\n', fence);
            int end = start < 0 ? -1 : text.IndexOf("```", start, StringComparison.Ordinal);
            if (start >= 0 && end > start) text = text.Substring(start + 1, end - start - 1);
        }
        int first = text.IndexOfAny(new[] { '{', '[' });
        int last = text.LastIndexOfAny(new[] { '}', ']' });
        if (first < 0 || last <= first) throw new FormatException("no JSON");
        return text.Substring(first, last - first + 1);
    }

    static string? Str(Dictionary<string, object> o, string key) =>
        o.TryGetValue(key, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    static IEnumerable<object> Arr(Dictionary<string, object> o, string key) =>
        o.TryGetValue(key, out var v) && v is object[] a ? a : Enumerable.Empty<object>();

    /// <summary>Strings of a list (an item written as {"text": ...} is accepted too); empty ones dropped.</summary>
    static List<string> Texts(Dictionary<string, object> o, string key) =>
        Arr(o, key).Select(x => x is Dictionary<string, object> d ? Str(d, "text") : Convert.ToString(x, CultureInfo.InvariantCulture))
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();

    static double Points(Dictionary<string, object> q)
    {
        if (!q.TryGetValue("points", out var v) || v is null) return 1;
        if (!double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture)?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return 1;
        // The nearest quarter point.
        return Math.Max(0.25, Math.Min(QuizQuestion.MaxPoints, Math.Round(p * 4, MidpointRounding.AwayFromZero) / 4));
    }

    /// <summary>"correct": 2, [1, 3], "2", or the text of the right answer; numbers from 1.</summary>
    static HashSet<int> Correct(Dictionary<string, object> q, List<string> answers)
    {
        var set = new HashSet<int>();
        if (!q.TryGetValue("correct", out var v) || v is null) return set;
        var values = v is object[] a ? a : new[] { v };
        foreach (var x in values)
        {
            var s = Convert.ToString(x, CultureInfo.InvariantCulture)?.Trim() ?? "";
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && i >= 1 && i <= answers.Count) set.Add(i - 1);
            else if (answers.FindIndex(t => string.Equals(t, s, StringComparison.CurrentCultureIgnoreCase)) is int j and >= 0) set.Add(j);
        }
        return set;
    }
}

/// <summary>Three steps: copy the instructions, ask the assistant at home, paste its answer here.</summary>
sealed class AiImportWindow : Window
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));

    readonly ComboBox _count = new() { Width = 70, VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox _total = new() { Width = 130, VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _choice = new() { Content = L.T("اختيار من متعدد"), IsChecked = true, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _order = new() { Content = L.T("ترتيب"), IsChecked = true, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _gaps = new() { Content = L.T("ملء الفراغات"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _level = new() { Width = 220, Padding = new Thickness(4, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("مثلاً: السنة الثالثة متوسط") };
    readonly TextBox _answer = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Consolas, Courier New"), FontSize = 12,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FlowDirection = FlowDirection.LeftToRight,
    };
    readonly TextBlock _copied = new() { Foreground = Brushes.SeaGreen, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

    AiImportWindow(Window owner)
    {
        Title = L.T("أسئلة من الذكاء الاصطناعي");
        Owner = owner;
        Width = Math.Min(760, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(640, SystemParameters.WorkArea.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        ShowInTaskbar = false;

        foreach (var n in new[] { 5, 10, 15, 20, 30, 40 }) _count.Items.Add(n);
        _count.SelectedItem = 10;
        _total.Items.Add(L.T("حسب الصعوبة"));
        foreach (var n in Totals) _total.Items.Add(L.T("على {0} نقطة", n));
        _total.SelectedIndex = 0;

        var copy = Button(L.T("نسخ التعليمات"), (_, _) => Copy());
        copy.Background = Accent;
        copy.Foreground = Brushes.White;
        var step1 = new StackPanel
        {
            Children =
            {
                Step("1", L.T("اختر ما تريد ثم انسخ التعليمات:")),
                Row(Label(L.T("عدد الأسئلة:")), _count, new Border { Width = 18 }, Label(L.T("المستوى (اختياري):")), _level),
                Row(Label(L.T("الأنواع:")), _choice, _order, _gaps),
                Row(Label(L.T("التنقيط:")), _total),
                Row(copy, Button(L.T("عرض التعليمات"), (_, _) => ShowPrompt()), _copied),
            },
        };
        var step2 = new StackPanel
        {
            Children =
            {
                Step("2", L.T("افتح ChatGPT أو Claude (في البيت، يلزم الإنترنت)، الصق التعليمات وأرفق الدرس (نص أو ملف Word)، ثم انسخ الجواب كاملاً (الأفضل بزر «Copy / نسخ» الموجود أعلى كتلة الكود).")),
            },
        };
        var paste = Button(L.T("لصق"), (_, _) =>
        {
            try { if (ClipboardText.Get() is string text) _answer.Text = text; }
            catch (Exception ex) { Dialogs.Warn(L.T("تعذر اللصق: ") + ex.Message); }
        });
        var file = Button(L.T("من ملف..."), (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = L.T("نص|*.txt;*.json;*.md|كل الملفات|*.*") };
            if (dlg.ShowDialog(this) != true) return;
            try { _answer.Text = File.ReadAllText(dlg.FileName, Encoding.UTF8); }
            catch (Exception ex) { Dialogs.Warn(L.T("تعذر فتح الملف: ") + ex.Message); }
        });
        var step3 = new DockPanel();
        step3.Children.Add(Docked(Step("3", L.T("الصق جواب الذكاء الاصطناعي هنا:")), Dock.Top));
        step3.Children.Add(Docked(Row(paste, file), Dock.Top));
        step3.Children.Add(new Border { BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 0), Child = _answer });

        var next = Button(L.T("التالي: اختيار الأسئلة"), (_, _) => Next());
        next.FontWeight = FontWeights.SemiBold;
        next.IsDefault = false;
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        bottom.Children.Add(Docked(next, Dock.Left));
        bottom.Children.Add(new TextBlock
        {
            Text = L.T("الصور لا تأتي مع الجواب: الأسئلة التي تحتاج صورة تظهر عليها ملاحظة بالبرتقالي، أضفها بـ«صورة...» أو «التقاط». راجع كل سؤال قبل الإرسال."),
            Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        });

        var root = new DockPanel { Margin = new Thickness(16) };
        root.Children.Add(Docked(step1, Dock.Top));
        root.Children.Add(Docked(step2, Dock.Top));
        root.Children.Add(Docked(bottom, Dock.Bottom));
        root.Children.Add(step3);
        Content = root;
    }

    /// <summary>The questions picked from the assistant's answer (null: cancelled).</summary>
    public static List<QuizQuestion>? Ask(Window owner)
    {
        var w = new AiImportWindow(owner);
        return w.ShowDialog() == true ? w._result : null;
    }

    List<QuizQuestion>? _result;

    static readonly int[] Totals = { 10, 15, 20 };

    int Count => _count.SelectedItem is int n ? n : 10;

    /// <summary>The chosen total (0: each question's difficulty decides).</summary>
    int Total => _total.SelectedIndex > 0 ? Totals[_total.SelectedIndex - 1] : 0;

    string PromptText() => QuizAi.Prompt(Count, _choice.IsChecked == true, _order.IsChecked == true, _gaps.IsChecked == true, _level.Text, Total);

    /// <summary>Each question is worth 0.5 to 2 points, so not every total fits every count (5 questions cannot make 20).</summary>
    bool TotalFits()
    {
        int total = Total, count = Count;
        if (total == 0 || (count * 0.5 <= total && total <= count * 2)) return true;
        var low = (int)Math.Ceiling(total / 2.0);
        Dialogs.Warn(L.T("كل سؤال من 0.5 إلى 2 نقطة، فلا يمكن أن يكون مجموع {0} سؤال {1} نقطة.\n\nلاختبار على {2} اختر من {3} إلى {4} سؤال، أو «حسب الصعوبة».", count, total, total, low, total * 2));
        return false;
    }

    void Copy()
    {
        if (!TotalFits()) return;
        try
        {
            ClipboardText.Set(PromptText());
            _copied.Text = L.T("✓ نُسخت. الصقها في المحادثة (Ctrl+V).");
        }
        catch (Exception ex)
        {
            Dialogs.Warn(L.T("تعذر النسخ: ") + ex.Message + L.T("\n\nاضغط «عرض التعليمات» ثم Ctrl+A و Ctrl+C لنسخها بنفسك."));
        }
    }

    /// <summary>The instructions in a text box the teacher can select and copy by hand (when the clipboard is busy).</summary>
    void ShowPrompt()
    {
        if (!TotalFits()) return;
        var box = new TextBox
        {
            Text = PromptText(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(6), BorderThickness = new Thickness(0),
        };
        var w = new Window
        {
            Title = L.T("التعليمات"), Owner = this, Width = Math.Min(700, SystemParameters.WorkArea.Width - 40), Height = Math.Min(560, SystemParameters.WorkArea.Height - 40),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = L.Flow, FontFamily = FontFamily, FontSize = 13,
            ShowInTaskbar = false, Content = box,
        };
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        w.ShowDialog();
    }

    void Next()
    {
        if (_answer.Text.Trim().Length == 0)
        {
            Dialogs.Info(L.T("الصق جواب الذكاء الاصطناعي أولاً."));
            return;
        }
        var skipped = new List<string>();
        List<QuizQuestion> questions;
        try
        {
            questions = QuizAi.Parse(_answer.Text, out _, skipped);
        }
        catch (FormatException ex)
        {
            Dialogs.Warn(ex.Message);
            return;
        }
        if (skipped.Count > 0)
        {
            var text = L.T("{0} سؤال لم يُقبل وسيُترك:\n\n", skipped.Count) + string.Join("\n", skipped.Take(12)) + (skipped.Count > 12 ? "\n..." : "");
            if (questions.Count == 0)
            {
                Dialogs.Warn(text);
                return;
            }
            Dialogs.Info(text);
        }
        var picked = QuestionPicker.Pick(this, L.T("اختر الأسئلة ({0})", questions.Count), questions, L.T("إضافة إلى الاختبار"));
        if (picked is null) return;
        var sum = picked.Sum(q => q.Points);
        if (Total > 0 && Math.Abs(sum - Total) > 0.01)
            Dialogs.Info(L.T("مجموع نقاط الأسئلة المختارة {0} وليس {1}. عدّل نقاط بعض الأسئلة في صفحة السؤال (المجموع يظهر أعلى المحرر).", QuizText.Number(sum), Total));
        _result = picked;
        DialogResult = true;
    }

    static TextBlock Step(string number, string text) => new()
    {
        Text = number + ". " + text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Accent, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 10, 0, 6),
    };

    static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

    static WrapPanel Row(params UIElement[] items)
    {
        var row = new WrapPanel { Margin = new Thickness(16, 3, 0, 3) };
        foreach (var i in items) row.Children.Add(i);
        return row;
    }

    static Button Button(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 2, 8, 2) };
        b.Click += click;
        return b;
    }

    static UIElement Docked(UIElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }
}
