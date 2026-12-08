using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using OmniGrades.Data;

namespace OmniGrades.Services;

public record ExcelGrade(string FullName, string Subject, int ColumnIndex, string Value);
public record ExcelSubject(int ColumnIndex, string Name);
public record ExcelPreview(
    ExcelSubject[] Subjects,
    string[] Students,
    List<ExcelGrade> Grades,
    string[] Errors,
    int EmptyCells,
    int HeaderRow);

public class ExcelImportService
{
    public async Task<ExcelPreview> ParseAsync(IFormFile file)
    {
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Поддерживаются только файлы .xlsx.");

        if (file.Length == 0 || file.Length > 10 * 1024 * 1024)
            throw new InvalidOperationException("Размер файла должен быть от 1 байта до 10 МБ.");

        await using var stream = file.OpenReadStream();
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheets.FirstOrDefault(x =>
            x.Name.Equals("Report_Exams", StringComparison.OrdinalIgnoreCase))
            ?? workbook.Worksheets.First();

        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastColumn = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (lastRow < 2 || lastColumn < 2 || lastRow > 20_000 || lastColumn > 300)
            throw new InvalidOperationException("Не найден корректный журнал.");

        var headerRow = Enumerable.Range(1, Math.Min(15, lastRow))
            .FirstOrDefault(row => Enumerable.Range(1, Math.Min(lastColumn, 8))
                .Any(column => IsNameHeader(sheet.Cell(row, column).GetString())));

        if (headerRow == 0)
            throw new InvalidOperationException("Не найден столбец ФИО в первых 15 строках.");

        var studentColumn = Enumerable.Range(1, lastColumn)
            .First(column => IsNameHeader(sheet.Cell(headerRow, column).GetString()));

        // The column position, not the title, identifies the subject occurrence.
        // Two columns named «Математика» are separate subjects.
        var subjects = new List<ExcelSubject>();
        for (var column = studentColumn + 1; column <= lastColumn; column++)
        {
            var title = sheet.Cell(headerRow, column).GetString().Trim();
            if (!string.IsNullOrEmpty(title))
                subjects.Add(new ExcelSubject(column, title));
        }

        if (subjects.Count == 0)
            throw new InvalidOperationException("Не обнаружены столбцы дисциплин справа от ФИО.");

        var errors = new List<string>();
        var students = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var grades = new List<ExcelGrade>();
        var emptyCells = 0;

        for (var row = headerRow + 1; row <= lastRow; row++)
        {
            var fullName = sheet.Cell(row, studentColumn).GetString().Trim();
            if (string.IsNullOrWhiteSpace(fullName)) continue;

            if (!students.Add(fullName))
            {
                errors.Add($"Строка {row}: студент «{fullName}» повторяется.");
                continue;
            }

            foreach (var subject in subjects)
            {
                var cell = sheet.Cell(row, subject.ColumnIndex);
                var value = cell.GetFormattedString().Trim();
                if (value.Length == 0 || value is "—" or "-")
                {
                    emptyCells++;
                    continue;
                }

                if (!IsValidGrade(value))
                {
                    errors.Add($"{cell.Address}: «{value}» — некорректная оценка.");
                    continue;
                }

                grades.Add(new ExcelGrade(
                    fullName, subject.Name, subject.ColumnIndex, NormalizeGrade(value)));
            }
        }

        if (students.Count == 0)
            errors.Add("В файле нет студентов.");

        return new ExcelPreview(subjects.ToArray(), students.ToArray(), grades,
            errors.Take(30).ToArray(), emptyCells, headerRow);
    }

    public static bool IsValidGrade(string? value) => value?.Trim().ToLowerInvariant() is
        "2" or "3" or "4" or "5" or "зач" or "зачтено" or "незач" or "не зачтено" or "н/а";

    public static string NormalizeGrade(string value) => value.Trim().ToLowerInvariant() switch
    {
        "зачтено" => "зач",
        "не зачтено" => "незач",
        var other => other
    };

    private static bool IsNameHeader(string value)
    {
        var header = value.Trim().ToLowerInvariant();
        return header.Contains("фио") || header.Contains("ф.и.о") || header.Contains("студент");
    }

    public async Task<object> ApplyAsync(
        OmniDbContext db,
        ExcelPreview preview,
        string fileName,
        string groupName,
        int periodId,
        string actor)
    {
        if (preview.Errors.Length > 0)
            throw new InvalidOperationException("Исправьте ошибки в файле: " + preview.Errors[0]);
        if (preview.Grades.Count == 0)
            throw new InvalidOperationException("Файл не содержит оценок. Замена отменена.");

        groupName = groupName.Trim();
        if (groupName.Length is < 1 or > 80)
            throw new InvalidOperationException("Укажите название группы (до 80 символов).");

        var period = await db.AcademicPeriods.FindAsync(periodId);
        if (period == null)
            throw new InvalidOperationException("Учебный период не найден.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var group = await db.StudyGroups.FirstOrDefaultAsync(x => x.Name == groupName);
        if (group == null)
        {
            group = new StudyGroup { Name = groupName };
            db.StudyGroups.Add(group);
            await db.SaveChangesAsync();
        }

        var students = (await db.Students.Where(x => x.StudyGroupId == group.Id)
            .ToListAsync()).ToDictionary(x => x.FullName, StringComparer.OrdinalIgnoreCase);
        foreach (var fullName in preview.Students)
        {
            if (students.ContainsKey(fullName)) continue;
            var newStudent = new Student { FullName = fullName, StudyGroupId = group.Id };
            db.Students.Add(newStudent);
            students[fullName] = newStudent;
        }
        await db.SaveChangesAsync();

        var columns = await db.SubjectColumns.Include(x => x.Subject)
            .Where(x => x.StudyGroupId == group.Id && x.AcademicPeriodId == periodId)
            .ToDictionaryAsync(x => x.ColumnIndex);

        // If a file changes the title for an existing column, stop instead of
        // silently overwriting the wrong subject's grade.
        foreach (var item in preview.Subjects)
        {
            if (columns.TryGetValue(item.ColumnIndex, out var existing))
            {
                if (!string.Equals(existing.Subject?.Name, item.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Столбец {item.ColumnIndex} теперь называется «{item.Name}». " +
                        "Прежнее название — «" + existing.Subject?.Name + "». " +
                        "Сопоставление необходимо проверить до импорта.");
                continue;
            }

            var subject = new Subject { Name = item.Name };
            db.Subjects.Add(subject);
            await db.SaveChangesAsync();

            var mapping = new SubjectColumn
            {
                StudyGroupId = group.Id,
                AcademicPeriodId = periodId,
                ColumnIndex = item.ColumnIndex,
                SubjectId = subject.Id,
                Subject = subject
            };
            db.SubjectColumns.Add(mapping);
            columns[item.ColumnIndex] = mapping;
        }
        await db.SaveChangesAsync();

        var includedSubjectIds = preview.Subjects.Select(x => columns[x.ColumnIndex].SubjectId).ToArray();
        var previous = await db.Grades.Include(x => x.Student).Include(x => x.Subject)
            .Where(x => x.Student!.StudyGroupId == group.Id &&
                        x.AcademicPeriodId == periodId &&
                        includedSubjectIds.Contains(x.SubjectId))
            .ToListAsync();

        // Compatibility with old application volumes: old grades may not yet
        // have a SubjectColumn mapping. Replace only legacy rows in the
        // selected group/period that match a subject title in this file.
        var namesInFile = preview.Subjects.Select(x => x.Name).Distinct().ToArray();
        var legacyGrades = await db.Grades.Include(x => x.Student)
            .Include(x => x.Subject)
            .Where(x => x.Student!.StudyGroupId == group.Id &&
                        x.AcademicPeriodId == periodId &&
                        namesInFile.Contains(x.Subject!.Name) &&
                        !db.SubjectColumns.Any(mapping =>
                            mapping.StudyGroupId == group.Id &&
                            mapping.AcademicPeriodId == periodId &&
                            mapping.SubjectId == x.SubjectId))
            .ToListAsync();

        var previousMap = previous.ToDictionary(x => (x.StudentId, x.SubjectId));
        var desired = preview.Grades.ToDictionary(
            x => (students[x.FullName].Id, columns[x.ColumnIndex].SubjectId),
            x => x.Value);

        var batch = new ImportBatch
        {
            FileName = Path.GetFileName(fileName),
            StudyGroupId = group.Id,
            AcademicPeriodId = periodId
        };
        db.ImportBatches.Add(batch);
        await db.SaveChangesAsync();

        foreach (var legacy in legacyGrades)
        {
            AddChange(legacy.Id, legacy.Student!.FullName, legacy.Subject!.Name,
                legacy.Value, null,
                "Замена записи из прежней структуры базы при импорте: " + batch.FileName);
            db.Grades.Remove(legacy);
            batch.RemovedCount++;
        }

        foreach (var old in previous)
        {
            var key = (old.StudentId, old.SubjectId);
            if (desired.TryGetValue(key, out var next))
            {
                if (old.Value == next) continue;
                AddChange(old.Id, old.Student!.FullName, old.Subject!.Name,
                    old.Value, next, "Замена при повторном импорте: " + batch.FileName);
                old.Value = next;
                old.ImportBatchId = batch.Id;
                old.UpdatedAt = DateTime.UtcNow;
                batch.ReplacedCount++;
            }
            else
            {
                AddChange(old.Id, old.Student!.FullName, old.Subject!.Name,
                    old.Value, null, "Результат отсутствует в повторной выгрузке: " + batch.FileName);
                db.Grades.Remove(old);
                batch.RemovedCount++;
            }
        }

        foreach (var (key, value) in desired)
        {
            if (previousMap.ContainsKey(key)) continue;
            var student = students.Values.First(x => x.Id == key.Item1);
            var column = columns.Values.First(x => x.SubjectId == key.Item2);
            var newGrade = new Grade
            {
                StudentId = key.Item1,
                SubjectId = key.Item2,
                AcademicPeriodId = periodId,
                Value = value,
                ImportBatchId = batch.Id
            };
            db.Grades.Add(newGrade);
            batch.InsertedCount++;
            AddChange(null, student.FullName, column.Subject!.Name,
                null, value, "Первичная загрузка из " + batch.FileName);
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new
        {
            batch.Id,
            Group = group.Name,
            Added = batch.InsertedCount,
            Replaced = batch.ReplacedCount,
            Removed = batch.RemovedCount,
            Total = desired.Count
        };

        void AddChange(int? gradeId, string studentName, string subjectName,
            string? before, string? after, string reason)
        {
            db.GradeChanges.Add(new GradeChange
            {
                GradeId = gradeId,
                StudentName = studentName,
                GroupName = group.Name,
                SubjectName = subjectName,
                PeriodName = period.Name,
                OldValue = before,
                NewValue = after,
                Reason = reason,
                ChangedBy = actor
            });
        }
    }
}
