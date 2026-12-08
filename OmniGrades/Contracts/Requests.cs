namespace OmniGrades.Contracts;

public record LoginRequest(string Username, string Password);
public record NameRequest(string Name);
public record StudentRequest(string FullName, int GroupId);
public record GradeRequest(int StudentId, int SubjectId, int PeriodId, string Value);
public record GradeUpdateRequest(string Value, string Reason);
