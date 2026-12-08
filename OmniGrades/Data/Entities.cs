namespace OmniGrades.Data;

public class Teacher
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class StudyGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Student> Students { get; set; } = [];
}

public class Student
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public int StudyGroupId { get; set; }
    public StudyGroup? StudyGroup { get; set; }
}

public class Subject
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? StudyHours { get; set; }
    public DateTime? HoursUpdatedAt { get; set; }
}

// A separate subject occurrence is assigned to each column of a particular
// group and academic period. Identical titles are allowed and never merged.
public class SubjectColumn
{
    public int Id { get; set; }
    public int StudyGroupId { get; set; }
    public StudyGroup? StudyGroup { get; set; }
    public int AcademicPeriodId { get; set; }
    public AcademicPeriod? AcademicPeriod { get; set; }
    public int ColumnIndex { get; set; }
    public int SubjectId { get; set; }
    public Subject? Subject { get; set; }
}

public class GradeChange
{
    public int Id { get; set; }
    public int? GradeId { get; set; }
    public string StudentName { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string SubjectName { get; set; } = "";
    public string PeriodName { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string Reason { get; set; } = "";
    public string ChangedBy { get; set; } = "";
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
}

public class HoursChange
{
    public int Id { get; set; }
    public string SubjectName { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string PeriodName { get; set; } = "";
    public int? OldHours { get; set; }
    public int? NewHours { get; set; }
    public string Reason { get; set; } = "";
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
}

public class AcademicPeriod
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class ImportBatch
{
    public int Id { get; set; }
    public string FileName { get; set; } = "";
    public int StudyGroupId { get; set; }
    public StudyGroup? StudyGroup { get; set; }
    public int AcademicPeriodId { get; set; }
    public AcademicPeriod? AcademicPeriod { get; set; }
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
    public int InsertedCount { get; set; }
    public int ReplacedCount { get; set; }
    public int RemovedCount { get; set; }
}

public class Grade
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student? Student { get; set; }
    public int SubjectId { get; set; }
    public Subject? Subject { get; set; }
    public int AcademicPeriodId { get; set; }
    public AcademicPeriod? AcademicPeriod { get; set; }
    public string Value { get; set; } = "";
    public int? ImportBatchId { get; set; }
    public ImportBatch? ImportBatch { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
