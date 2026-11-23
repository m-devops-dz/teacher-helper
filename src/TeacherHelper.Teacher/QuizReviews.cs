using System.Globalization;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// A student's corrected answers as data (<see cref="QuizReviewPayload"/>): drawn as cards by the report (PDF) and the
/// results' question window here, and sent as is to the student, whose program draws the same cards. Nothing is drawn
/// to send it: cheap even on a slow teacher PC.
/// </summary>
static class QuizReviews
{
    public static QuizReviewPayload For(QuizSession s, QuizRow row)
    {
        var sub = s.Setup.Describe();
        var payload = new QuizReviewPayload
        {
            QuizId = s.Id,
            Title = s.Quiz.Title,
            Subtitle = (sub.Length > 0 ? sub + "    " : "") + s.StartedAt.ToString("yyyy/MM/dd  HH:mm", CultureInfo.InvariantCulture),
            Name = row.Name,
            Points = row.Score,
            OutOf = row.OutOf,
        };
        var keys = new Dictionary<string, string>();
        for (int i = 0; i < s.Quiz.Questions.Count; i++)
        {
            var q = s.Quiz.Questions[i];
            row.Answers.TryGetValue(q.Id, out var ticked);
            payload.Questions.Add(Question(i + 1, q, ticked, row.Cells[i], payload.Images, keys));
        }
        return payload;
    }

    /// <param name="images">Receives the pictures used, by key.</param>
    /// <param name="keys">Picture → key, shared by all the questions of a payload: a picture used twice is kept once.</param>
    public static QuizReviewQuestion Question(int number, QuizQuestion q, List<string>? ticked, QuizCell cell,
                                              Dictionary<string, string> images, Dictionary<string, string> keys)
    {
        string? Key(string? base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            if (!keys.TryGetValue(base64!, out var key))
            {
                key = "p" + keys.Count.ToString(CultureInfo.InvariantCulture);
                keys[base64!] = key;
                images[key] = base64!;
            }
            return key;
        }
        bool gaps = q.Kind == QuizKind.Gaps;
        return new QuizReviewQuestion
        {
            Number = number,
            Kind = q.Kind switch { QuizKind.Order => QuizKinds.Order, QuizKind.Gaps => QuizKinds.Gaps, _ => "" },
            Text = q.Text,
            Image = Key(q.Image),
            Points = q.Points,
            Earned = cell.Points,
            Mark = cell.Mark switch { QuizMark.Correct => "correct", QuizMark.Partial => "partial", QuizMark.Wrong => "wrong", _ => "" },
            Multiple = q.Multiple && q.Kind == QuizKind.Choice,
            Answers = q.Filled().Select(a => new QuizReviewAnswer { Id = a.Id, Text = a.Text, Image = Key(a.Image), Correct = a.Correct, Gap = a.Gap }).ToList(),
            Given = ticked?.ToList() ?? new List<string>(),
            GapNumbers = gaps ? q.GapNumbers() : new List<int>(),
            GapsOnImage = gaps && q.GapsOnImage,
            GapsKeepPicture = gaps && q.GapsOnImage && q.GapsKeepPicture,
            Gaps = gaps && q.GapsOnImage ? q.Gaps.Select(g => new QuizGapPayload { Number = g.Number, X = g.X, Y = g.Y, W = g.W, H = g.H }).ToList() : new List<QuizGapPayload>(),
        };
    }
}
