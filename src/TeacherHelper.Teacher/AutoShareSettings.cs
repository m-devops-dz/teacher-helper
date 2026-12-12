using TeacherHelper.Shared;
namespace TeacherHelper.Teacher;

/// <summary>
/// Share settings suggested from the network test: quality (bitrate), multicast, and RDP instead of video when the
/// network is too weak even for the lowest video quality.
///
/// The PCs are judged by the "typical weak" PC, the 20th percentile (with 15 PCs: the 3rd weakest), so one PC with
/// a broken Wi-Fi card does not lower the picture for the whole class. A stream may use 60 % of what that PC
/// measured: the rest is headroom for Wi-Fi ups and downs, the pointer, thumbnails and the other traffic.
/// </summary>
sealed class AutoShareSettings
{
    /// <summary>Share of the measured speed a stream may use.</summary>
    const double Headroom = 0.6;

    public string Quality { get; private set; } = "medium";
    public bool Multicast { get; private set; }
    public string Method { get; private set; } = TeacherSettings.ShareVideo;

    /// <summary>Why, in a sentence for the teacher.</summary>
    public string Reason { get; private set; } = "";

    /// <summary>Null when there is nothing to go on (tests 1 and 3 not run).</summary>
    public static AutoShareSettings? From(IReadOnlyCollection<NetTestRow> rows)
    {
        var together = rows.Where(r => r.TogetherMbps is not null).Select(r => r.TogetherMbps!.Value).ToList();
        var multicast = rows.Where(r => r.MulticastMbps is not null).ToList();
        if (together.Count == 0 && multicast.Count == 0) return null;

        var s = new AutoShareSettings();

        // Multicast: one copy for the class, only if (nearly) every PC receives (nearly) all of it.
        if (multicast.Count > 0)
        {
            int fine = multicast.Count(r => r.ReceivedPercent >= 95 && r.MulticastMbps >= 2);
            if (fine >= Math.Ceiling(multicast.Count * 0.9))
            {
                var kbps = TypicalWeak(multicast.Select(r => r.MulticastMbps!.Value).ToList()) * 1000 * Headroom;
                s.Multicast = true;
                s.Quality = PresetFor(kbps) ?? "low";
                s.Reason = L.T("البث المتعدد يصل كاملاً تقريباً إلى {0} من {1} حاسوب: نسخة واحدة على الشبكة لكل القسم، ", fine, multicast.Count) +
                           L.T("بجودة «{0}».", Label(s.Quality));
                return s;
            }
            if (together.Count == 0)
            {
                s.Reason = L.T("البث المتعدد لا يصل كاملاً إلى أغلب الحواسيب: أبقِه معطّلاً. شغّل «اختبار 3» لاختيار الجودة.");
                s.Quality = "medium";
                return s;
            }
        }

        var weak = TypicalWeak(together);
        var usable = weak * 1000 * Headroom;
        var preset = PresetFor(usable);
        var note = multicast.Count > 0 ? L.T("البث المتعدد لا يصل كاملاً إلى أغلب الحواسيب، ") : "";
        if (preset is not null)
        {
            s.Quality = preset;
            s.Reason = note + L.T("وعند الإرسال إلى الكل معاً يصل إلى أغلب الحواسيب {0:0.0} ميغابت/ث على الأقل: جودة «{1}» ", weak, Label(preset)) +
                       L.T("(حتى {0:0.#} ميغابت/ث لكل حاسوب).", TeacherSettings.Presets.First(p => p.Key == preset).BitrateKbps / 1000.0);
        }
        else
        {
            // Too weak even for the lowest video: RDP sends almost nothing while the screen is still and slows down
            // by itself when the picture moves.
            s.Quality = "low";
            s.Method = TeacherSettings.ShareRdp;
            s.Reason = note + L.T("وعند الإرسال إلى الكل معاً لا يصل إلى أغلب الحواسيب إلا {0:0.0} ميغابت/ث: أضعف من أقل جودة فيديو. ", weak) +
                       L.T("العرض عبر RDP (تجريبي) يرسل فقط ما يتغير على الشاشة ويتكيف مع الشبكة.");
        }
        return s;
    }

    /// <summary>20th percentile: the 3rd weakest of 15 PCs.</summary>
    static double TypicalWeak(List<double> mbps)
    {
        mbps.Sort();
        return mbps[(int)Math.Floor((mbps.Count - 1) * 0.2)];
    }

    /// <summary>The best preset whose bitrate fits, or null when even the lowest does not.</summary>
    static string? PresetFor(double kbps) =>
        TeacherSettings.Presets.OrderByDescending(p => p.BitrateKbps).FirstOrDefault(p => p.BitrateKbps <= kbps)?.Key;

    static string Label(string key) => key switch { "low" => L.T("منخفضة"), "high" => L.T("عالية"), _ => L.T("متوسطة") };

    /// <summary>What the teacher's settings would change, or null when they already match.</summary>
    public string? Differences(TeacherSettings settings)
    {
        var changes = new List<string>();
        if (settings.StreamQuality != Quality) changes.Add(L.T("الجودة: {0} ← {1}", Label(settings.StreamQuality), Label(Quality)));
        if (settings.Multicast != Multicast) changes.Add(Multicast ? L.T("تفعيل البث المتعدد") : L.T("تعطيل البث المتعدد"));
        if (settings.ShareMethod != Method) changes.Add(Method == TeacherSettings.ShareRdp ? L.T("العرض عبر RDP (تجريبي)") : L.T("العرض بالفيديو"));
        if (settings.Fps is not null) changes.Add(L.T("عدد الصور في الثانية: حسب الجودة"));
        if (settings.BitrateKbps is not null) changes.Add(L.T("حد السرعة: حسب الجودة"));
        return changes.Count == 0 ? null : string.Join(L.T("، "), changes);
    }

    public void ApplyTo(TeacherSettings settings)
    {
        settings.StreamQuality = Quality;
        settings.Multicast = Multicast;
        settings.ShareMethod = Method;
        settings.Fps = null;
        settings.BitrateKbps = null;
        settings.Save();
    }
}
