using OptikSinav.Entities;
using OptikSinav.BLL.Scoring;
using OptikSinav.BLL.Workflow;

namespace OptikSinav.Tests;

public class ExamWorkflowTests
{
    [Fact]
    public void Happy_path_moves_through_every_step_in_order()
    {
        var s = ExamStatus.Taslak;
        s = ExamWorkflow.Apply(s, ExamAction.TanimiTamamla);
        Assert.Equal(ExamStatus.AnahtarBekleniyor, s);

        s = ExamWorkflow.Apply(s, ExamAction.AnahtarOkut);
        Assert.Equal(ExamStatus.AnahtarBekleniyor, s);

        s = ExamWorkflow.Apply(s, ExamAction.AnahtarOnayla);
        Assert.Equal(ExamStatus.AnahtarOnaylandi, s);

        s = ExamWorkflow.Apply(s, ExamAction.KagitOkut);
        Assert.Equal(ExamStatus.OkumaDevamEdiyor, s);

        s = ExamWorkflow.Apply(s, ExamAction.OkumayiBitir);
        Assert.Equal(ExamStatus.KontrolBekliyor, s);

        s = ExamWorkflow.Apply(s, ExamAction.Kesinlestir);
        Assert.Equal(ExamStatus.Kesinlesti, s);
    }

    [Theory]
    [InlineData(ExamStatus.Taslak)]
    [InlineData(ExamStatus.AnahtarBekleniyor)]
    public void Student_papers_cannot_be_scanned_before_key_is_approved(ExamStatus status)
    {
        var ex = Assert.Throws<WorkflowException>(() => ExamWorkflow.Apply(status, ExamAction.KagitOkut));
        Assert.Contains("cevap anahtarı onaylandıktan sonra", ex.Message);
    }

    [Fact]
    public void Answer_key_cannot_be_scanned_while_still_draft()
    {
        Assert.False(ExamWorkflow.CanPerform(ExamStatus.Taslak, ExamAction.AnahtarOkut));
    }

    [Theory]
    [InlineData(ExamStatus.AnahtarOnaylandi)]
    [InlineData(ExamStatus.OkumaDevamEdiyor)]
    public void Results_cannot_be_finalized_before_reading_is_finished(ExamStatus status)
    {
        Assert.Throws<WorkflowException>(() => ExamWorkflow.Apply(status, ExamAction.Kesinlestir));
    }

    [Fact]
    public void Finalized_exam_is_read_only()
    {
        foreach (var action in Enum.GetValues<ExamAction>())
            Assert.False(ExamWorkflow.CanPerform(ExamStatus.Kesinlesti, action), action.ToString());

        var ex = Assert.Throws<WorkflowException>(() => ExamWorkflow.Apply(ExamStatus.Kesinlesti, ExamAction.KagitOkut));
        Assert.Contains("kesinleşti", ex.Message);
    }

    [Fact]
    public void Definition_cannot_be_edited_after_key_approval()
    {
        Assert.True(ExamWorkflow.CanPerform(ExamStatus.AnahtarBekleniyor, ExamAction.TanimiDuzenle));
        Assert.False(ExamWorkflow.CanPerform(ExamStatus.AnahtarOnaylandi, ExamAction.TanimiDuzenle));
    }

    [Fact]
    public void Control_step_can_return_to_reading()
    {
        Assert.Equal(ExamStatus.OkumaDevamEdiyor, ExamWorkflow.Apply(ExamStatus.KontrolBekliyor, ExamAction.OkumayaDon));
    }
}

public class StudentIdentityCheckTests
{
    [Fact]
    public void Readable_identity_has_no_problems()
    {
        Assert.Empty(StudentIdentityCheck.FindProblems("2026001", "Ayşe Yılmaz"));
    }

    [Theory]
    [InlineData(null, "Ayşe Yılmaz", "numarası okunamadı")]
    [InlineData("20?6001", "Ayşe Yılmaz", "numarası okunamadı")]
    [InlineData("2026001", "", "Ad-soyad okunamadı")]
    [InlineData("2026001", "Ay?e Yılmaz", "Ad-soyad okunamadı")]
    [InlineData("2026A01", "Ayşe Yılmaz", "rakamlardan")]
    public void Unreadable_handwriting_is_reported(string? number, string? name, string expected)
    {
        var problems = StudentIdentityCheck.FindProblems(number, name);
        Assert.Contains(problems, p => p.Contains(expected));
    }
}
