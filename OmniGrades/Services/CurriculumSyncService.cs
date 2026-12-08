using System.Net.Http.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using OmniGrades.Data;

namespace OmniGrades.Services;

/// <summary>
/// Retrieves the curriculum in the background. The provider can be a JSON API
/// or a shared XLSX file. Matching requires group and academic period; when
/// titles repeat within the same group, ColumnIndex is mandatory.
/// </summary>
public class CurriculumSyncService(
    IServiceScopeFactory scopes,
    IConfiguration settings,
    IHttpClientFactory clients,
    ILogger<CurriculumSyncService> logger) : BackgroundService
{
    public DateTime? LastSuccessUtc { get; private set; }
    public string Status { get; private set; } = "Ожидание первой синхронизации";
    public int LastUpdated { get; private set; }
    public int LastSkipped { get; private set; }
    public string Source => string.IsNullOrWhiteSpace(settings["Curriculum:ApiUrl"])
        ? "Excel" : "API";

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var items = await LoadAsync(token);
                LastUpdated = await UpdateAsync(items, token);
                LastSuccessUtc = DateTime.UtcNow;
                Status = $"Синхронизация выполнена. Обновлено: {LastUpdated}, " +
                    $"не удалось однозначно сопоставить: {LastSkipped}.";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Status = "Не удалось получить часы: " + ex.Message;
                logger.LogWarning(ex, "Curriculum sync failed");
            }

            var interval = Math.Max(1, settings.GetValue("Curriculum:RefreshMinutes", 5));
            try { await Task.Delay(TimeSpan.FromMinutes(interval), token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<List<CurriculumItem>> LoadAsync(CancellationToken token)
    {
        var url = settings["Curriculum:ApiUrl"];
        if (!string.IsNullOrWhiteSpace(url))
        {
            var client = clients.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            var apiKey = settings["Curriculum:ApiKey"];
            if (!string.IsNullOrWhiteSpace(apiKey))
                client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);

            return await client.GetFromJsonAsync<List<CurriculumItem>>(url, token) ?? [];
        }

        var path = settings["Curriculum:ExcelPath"] ?? "imports/curriculum.xlsx";
        if (!Path.IsPathRooted(path))
            path = Path.Combine(AppContext.BaseDirectory, path);
        if (!File.Exists(path))
            throw new FileNotFoundException(
                "Источник часов не найден. Настройте Curriculum:ApiUrl или путь к Excel-файлу.", path);

        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheets.First();
        var columns = Enumerable.Range(1, sheet.LastColumnUsed()?.ColumnNumber() ?? 0)
            .Select(i => (Index: i, Name: sheet.Cell(1, i).GetString().Trim().ToLowerInvariant()))
            .ToDictionary(x => x.Name, x => x.Index);

        int Find(params string[] labels) => labels
            .Where(columns.ContainsKey).Select(x => columns[x]).FirstOrDefault();

        var groupCol = Find("группа", "group");
        var periodCol = Find("период", "period");
        var nameCol = Find("дисциплина", "предмет", "name");
        var hoursCol = Find("часы", "hours");
        var positionCol = Find("столбец", "columnindex");
        if (groupCol == 0 || periodCol == 0 || nameCol == 0 || hoursCol == 0)
            throw new InvalidOperationException(
                "Для часов нужны колонки: Группа, Период, Дисциплина, Часы; " +
                "при совпадающих названиях — Столбец.");

        var output = new List<CurriculumItem>();
        for (var row = 2; row <= (sheet.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var name = sheet.Cell(row, nameCol).GetString().Trim();
            var group = sheet.Cell(row, groupCol).GetString().Trim();
            var period = sheet.Cell(row, periodCol).GetString().Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!int.TryParse(sheet.Cell(row, hoursCol).GetFormattedString(), out var hours))
                continue;
            int? index = null;
            if (positionCol != 0 && int.TryParse(sheet.Cell(row, positionCol).GetFormattedString(), out var parsed))
                index = parsed;
            output.Add(new CurriculumItem(name, group, period, index, hours));
        }
        return output;
    }

    private async Task<int> UpdateAsync(List<CurriculumItem> items, CancellationToken token)
    {
        if (items.Count == 0)
        {
            LastSkipped = 0;
            return 0;
        }
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OmniDbContext>();
        var mappings = await db.SubjectColumns.Include(x => x.Subject)
            .Include(x => x.StudyGroup).Include(x => x.AcademicPeriod)
            .ToListAsync(token);
        var updates = new Dictionary<int, int>();
        var matched = new Dictionary<int, (Subject Subject, SubjectColumn Mapping)>();
        var skipped = 0;

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Group) ||
                string.IsNullOrWhiteSpace(item.Period) || !item.Hours.HasValue || item.Hours.Value < 0)
            {
                skipped++;
                continue;
            }

            var candidates = mappings.Where(x =>
                string.Equals(x.StudyGroup?.Name, item.Group.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.AcademicPeriod?.Name, item.Period.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Subject?.Name, item.Name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (item.ColumnIndex.HasValue)
                candidates = candidates.Where(x => x.ColumnIndex == item.ColumnIndex.Value);

            var matches = candidates.ToArray();
            if (matches.Length != 1 || matches[0].Subject == null)
            {
                // Ambiguous or unknown subject: never assign its hours to
                // another discipline solely because the title matches.
                skipped++;
                continue;
            }

            var mapping = matches[0];
            var subject = mapping.Subject!;
            if (updates.TryGetValue(subject.Id, out var previousHours) && previousHours != item.Hours.Value)
                throw new InvalidOperationException("В ответе API два разных значения часов для одной дисциплины.");
            updates[subject.Id] = item.Hours.Value;
            matched[subject.Id] = (subject, mapping);
        }

        var count = 0;
        foreach (var (subjectId, hours) in updates)
        {
            var (subject, mapping) = matched[subjectId];
            if (subject.StudyHours == hours) continue;

            db.HoursChanges.Add(new HoursChange
            {
                SubjectName = subject.Name,
                GroupName = mapping.StudyGroup!.Name,
                PeriodName = mapping.AcademicPeriod!.Name,
                OldHours = subject.StudyHours,
                NewHours = hours,
                Reason = $"Автоматическая синхронизация часов ({Source})"
            });
            subject.StudyHours = hours;
            subject.HoursUpdatedAt = DateTime.UtcNow;
            count++;
        }
        await db.SaveChangesAsync(token);
        LastSkipped = skipped;
        if (skipped > 0)
            logger.LogWarning("Curriculum: {Skipped} records could not be matched unambiguously", skipped);
        return count;
    }

    // Expected JSON: {"name":"...", "group":"...", "period":"...",
    //                 "columnIndex":3, "hours":96}
    public record CurriculumItem(string Name, string Group, string Period,
        int? ColumnIndex, int? Hours);
}
