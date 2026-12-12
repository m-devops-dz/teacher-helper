using System.Windows;
using TeacherHelper.Shared;
using StudentQuizWindow = TeacherHelper.Student.QuizWindow;

namespace TeacherHelper.Teacher;

/// <summary>
/// "How the student will see it": the students' own quiz screen (its code is compiled into this program too), in a
/// window over the editor, at the question being edited. The teacher can answer to try it; at the end the score
/// is shown as the student would get it. Nothing is sent and nothing is saved.
/// </summary>
static class QuizPreview
{
    public static void Show(Window owner, Quiz quiz, QuizQuestion? at, int fontPercent)
    {
        try
        {
            var payload = quiz.ToPayload("preview");
            payload.ShuffleQuestions = false; // the teacher's order: "next" goes to the next question of the list
            payload.Waiting = false;
            payload.Name = L.T("معاينة");
            payload.FontPercent = fontPercent;
            var w = new StudentQuizWindow(payload, nameDone: true, preview: true) { Owner = owner };
            w.Submitted += timeUp =>
            {
                double points = 0;
                foreach (var q in quiz.Questions)
                    if (w.Answers.TryGetValue(q.Id, out var ticked)) points += quiz.Grade(q, ticked, out _);
                w.ShowScore(points, quiz.MaxPoints);
            };
            if (at is not null) w.ShowAt(at.Id);
            w.Show();
        }
        catch (Exception ex)
        {
            Log.Error("Quiz preview failed", ex);
            Dialogs.Warn(L.T("تعذرت المعاينة: ") + ex.Message);
        }
    }
}
