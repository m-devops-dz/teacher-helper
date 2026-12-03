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
                s.Reason = $"البث المتعدد يصل كاملاً تقريباً إلى {fine} من {multicast.Count} حاسوب: نسخة واحدة على الشبكة لكل القسم، " +
                           $"بجودة «{Label(s.Quality)}».";
                return s;
            }
            if (together.Count == 0)
            {
                s.Reason = "البث المتعدد لا يصل كاملاً إلى أغلب الحواسيب: أبقِه معطّلاً. شغّل «اختبار 3» لاختيار الجودة.";
                s.Quality = "medium";
                return s;
            }
        }

        var weak = TypicalWeak(together);
        var usable = weak * 1000 * Headroom;
        var preset = PresetFor(usable);
        var note = multicast.Count > 0 ? "البث المتعدد لا يصل كاملاً إلى أغلب الحواسيب، " : "";
        if (preset is not null)
        {
            s.Quality = preset;
            s.Reason = note + $"وعند الإرسال إلى الكل معاً يصل إلى أغلب الحواسيب {weak:0.0} ميغابت/ث على الأقل: جودة «{Label(preset)}» " +
                       $"(حتى {TeacherSettings.Presets.First(p => p.Key == preset).BitrateKbps / 1000.0:0.#} ميغابت/ث لكل حاسوب).";
        }
        else
        {
            // Too weak even for the lowest video: RDP sends almost nothing while the screen is still and slows down
            // by itself when the picture moves.
            s.Quality = "low";
            s.Method = TeacherSettings.ShareRdp;
            s.Reason = note + $"وعند الإرسال إلى الكل معاً لا يصل إلى أغلب الحواسيب إلا {weak:0.0} ميغابت/ث: أضعف من أقل جودة فيديو. " +
                       "العرض عبر RDP (تجريبي) يرسل فقط ما يتغير على الشاشة ويتكيف مع الشبكة.";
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

    static string Label(string key) => key switch { "low" => "منخفضة", "high" => "عالية", _ => "متوسطة" };

    /// <summary>What the teacher's settings would change, or null when they already match.</summary>
    public string? Differences(TeacherSettings settings)
    {
        var changes = new List<string>();
        if (settings.StreamQuality != Quality) changes.Add($"الجودة: {Label(settings.StreamQuality)} ← {Label(Quality)}");
        if (settings.Multicast != Multicast) changes.Add(Multicast ? "تفعيل البث المتعدد" : "تعطيل البث المتعدد");
        if (settings.ShareMethod != Method) changes.Add(Method == TeacherSettings.ShareRdp ? "العرض عبر RDP (تجريبي)" : "العرض بالفيديو");
        if (settings.Fps is not null) changes.Add("عدد الصور في الثانية: حسب الجودة");
        if (settings.BitrateKbps is not null) changes.Add("حد السرعة: حسب الجودة");
        return changes.Count == 0 ? null : string.Join("، ", changes);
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
