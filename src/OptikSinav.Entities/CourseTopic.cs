using System.ComponentModel.DataAnnotations;

namespace OptikSinav.Entities;

/// <summary>Ders konusu (CourseTopics). Öğretim elemanı kendi konularını yükler; sınav sorularını bu konulara gruplar.</summary>
public class CourseTopic
{
    public int Id { get; set; }

    public int CourseId { get; set; }
    public Course Course { get; set; } = null!;

    /// <summary>Konunun sahibi olan öğretim elemanı. Boşsa (eski kayıt) dersin bütün öğretim elemanları görür.</summary>
    [MaxLength(450)]
    public string? OwnerId { get; set; }

    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Kullanıcının yüklediği sıra (haftalık konu sırası gibi).</summary>
    public int SortOrder { get; set; }

    public ICollection<ExamQuestionTopic> Questions { get; set; } = [];
}

/// <summary>
/// Sınavdaki sorunun konusu (ExamQuestionTopics). Bir soru en fazla bir konuya bağlıdır.
/// ExamQuestions, anahtar her onaylandığında yeniden üretildiği için eşleşme soru numarasıyla ayrı saklanır.
/// </summary>
public class ExamQuestionTopic
{
    public int Id { get; set; }

    public int ExamId { get; set; }
    public Exam Exam { get; set; } = null!;

    public int QuestionNumber { get; set; }

    public int TopicId { get; set; }
    public CourseTopic Topic { get; set; } = null!;
}
