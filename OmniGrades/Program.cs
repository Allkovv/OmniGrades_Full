using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OmniGrades.Contracts;
using OmniGrades.Data;
using OmniGrades.Services;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 12 * 1024 * 1024);
builder.Services.AddDbContext<OmniDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/index.html";
        options.Cookie.Name = "omni.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = 401;
                return Task.CompletedTask;
            }
            context.Response.Redirect("/index.html");
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddScoped<ExcelImportService>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<CurriculumSyncService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<CurriculumSyncService>());

var app = builder.Build();
await DbSeeder.InitializeAsync(app.Services);

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

// The client sets this custom header for all write operations to discourage
// cross-site form submissions while the session is stored in an HTTP-only cookie.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") &&
        !HttpMethods.IsGet(context.Request.Method) &&
        !HttpMethods.IsHead(context.Request.Method) &&
        context.Request.Headers["X-Omni-Request"] != "1")
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "Не указан заголовок запроса приложения." });
        return;
    }
    await next();
});

var api = app.MapGroup("/api");
api.MapPost("/login", async (LoginRequest request, OmniDbContext db, HttpContext context) =>
{
    var teacher = await db.Teachers.FirstOrDefaultAsync(x => x.Username == request.Username.Trim());
    var verified = teacher != null && new PasswordHasher<Teacher>()
        .VerifyHashedPassword(teacher, teacher.PasswordHash, request.Password) != PasswordVerificationResult.Failed;
    if (!verified) return Results.BadRequest(new { error = "Неверный логин или пароль." });
    var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, teacher!.Id.ToString()),
         new Claim(ClaimTypes.Name, teacher.Username)],
        CookieAuthenticationDefaults.AuthenticationScheme));
    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
    return Results.Ok(new { username = teacher.Username });
});

var secured = api.MapGroup("").RequireAuthorization();
secured.MapPost("/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok();
});
secured.MapGet("/session", (ClaimsPrincipal user) => Results.Ok(new { username = user.Identity?.Name }));

secured.MapGet("/groups", async (OmniDbContext db) =>
    await db.StudyGroups.AsNoTracking().OrderBy(x => x.Name)
        .Select(x => new { x.Id, x.Name, StudentsCount = x.Students.Count }).ToListAsync());
secured.MapPost("/groups", async (NameRequest request, OmniDbContext db) =>
{
    var name = request.Name.Trim();
    if (name.Length is < 1 or > 80) return Results.BadRequest(new { error = "Название группы должно содержать 1–80 символов." });
    if (await db.StudyGroups.AnyAsync(x => x.Name == name))
        return Results.BadRequest(new { error = "Такая группа уже есть." });
    var group = new StudyGroup { Name = name };
    db.StudyGroups.Add(group);
    await db.SaveChangesAsync();
    return Results.Ok(new { group.Id, group.Name });
});
secured.MapGet("/students", async (int? groupId, string? q, OmniDbContext db) =>
{
    var query = db.Students.AsNoTracking().AsQueryable();
    if (groupId.HasValue) query = query.Where(x => x.StudyGroupId == groupId);
    if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.ILike(x.FullName, $"%{q.Trim()}%"));
    return await query.OrderBy(x => x.FullName)
        .Select(x => new { x.Id, x.FullName, GroupId = x.StudyGroupId, Group = x.StudyGroup!.Name })
        .ToListAsync();
});
secured.MapPost("/students", async (StudentRequest request, OmniDbContext db) =>
{
    var name = request.FullName.Trim();
    if (name.Length is < 3 or > 200) return Results.BadRequest(new { error = "Укажите ФИО (3–200 символов)." });
    if (!await db.StudyGroups.AnyAsync(x => x.Id == request.GroupId))
        return Results.BadRequest(new { error = "Группа не найдена." });
    if (await db.Students.AnyAsync(x => x.StudyGroupId == request.GroupId && x.FullName == name))
        return Results.BadRequest(new { error = "Этот студент уже есть в группе." });
    var student = new Student { FullName = name, StudyGroupId = request.GroupId };
    db.Students.Add(student);
    await db.SaveChangesAsync();
    return Results.Ok(new { student.Id, student.FullName });
});
secured.MapGet("/subjects", async (OmniDbContext db) =>
    await db.SubjectColumns.AsNoTracking()
        .OrderBy(x => x.StudyGroup!.Name).ThenBy(x => x.AcademicPeriod!.Name)
        .ThenBy(x => x.ColumnIndex)
        .Select(x => new
        {
            Id = x.SubjectId,
            Name = x.Subject!.Name,
            Group = x.StudyGroup!.Name,
            Period = x.AcademicPeriod!.Name,
            x.ColumnIndex,
            StudyHours = x.Subject.StudyHours,
            HoursUpdatedAt = x.Subject.HoursUpdatedAt
        }).ToListAsync());

// Both automatic imports and manual corrections are kept here, even after
// an individual grade has been deleted or replaced.
secured.MapGet("/changes", async (OmniDbContext db) =>
{
    var grades = await db.GradeChanges.AsNoTracking()
        .OrderByDescending(x => x.ChangedAt).Take(150)
        .Select(x => new
        {
            Type = "Оценка", x.ChangedAt, x.GroupName, x.StudentName,
            x.SubjectName, x.PeriodName, OldValue = x.OldValue ?? "—",
            NewValue = x.NewValue ?? "—", x.Reason, x.ChangedBy
        }).ToListAsync();
    var hourRecords = await db.HoursChanges.AsNoTracking()
        .OrderByDescending(x => x.ChangedAt).Take(150).ToListAsync();
    var hours = hourRecords.Select(x => new
    {
        Type = "Часы", x.ChangedAt, x.GroupName,
        StudentName = "—", x.SubjectName, x.PeriodName,
        OldValue = x.OldHours?.ToString() ?? "—",
        NewValue = x.NewHours?.ToString() ?? "—",
        x.Reason, ChangedBy = "Синхронизация"
    }).ToList();
    return Results.Ok(grades.Concat(hours).OrderByDescending(x => x.ChangedAt).Take(200));
});

secured.MapGet("/curriculum/status", (CurriculumSyncService service) => Results.Ok(new
{
    service.Source,
    service.Status,
    service.LastSuccessUtc,
    service.LastUpdated,
    service.LastSkipped
}));
secured.MapGet("/periods", async (OmniDbContext db) =>
    await db.AcademicPeriods.AsNoTracking().OrderBy(x => x.Id)
        .Select(x => new { x.Id, x.Name }).ToListAsync());

secured.MapGet("/grades", async (int? groupId, int? subjectId, int? periodId, string? q, string? value, OmniDbContext db) =>
{
    var query = db.Grades.AsNoTracking().AsQueryable();
    if (groupId.HasValue) query = query.Where(x => x.Student!.StudyGroupId == groupId);
    if (subjectId.HasValue) query = query.Where(x => x.SubjectId == subjectId);
    if (periodId.HasValue) query = query.Where(x => x.AcademicPeriodId == periodId);
    if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.ILike(x.Student!.FullName, $"%{q.Trim()}%"));
    if (!string.IsNullOrWhiteSpace(value)) query = query.Where(x => x.Value == value);
    return await query.OrderBy(x => x.Student!.FullName).ThenBy(x => x.Subject!.Name)
        .Select(x => new { x.Id, x.StudentId, StudentName = x.Student!.FullName,
            GroupId = x.Student.StudyGroupId, Group = x.Student.StudyGroup!.Name,
            x.SubjectId, SubjectName = x.Subject!.Name, x.AcademicPeriodId,
            ColumnIndex = db.SubjectColumns
                .Where(c => c.SubjectId == x.SubjectId &&
                    c.StudyGroupId == x.Student.StudyGroupId &&
                    c.AcademicPeriodId == x.AcademicPeriodId)
                .Select(c => (int?)c.ColumnIndex).FirstOrDefault(),
            x.Value, x.UpdatedAt }).ToListAsync();
});
secured.MapGet("/students/{id:int}/grades", async (int id, int? periodId, OmniDbContext db) =>
{
    var student = await db.Students.AsNoTracking().Include(x => x.StudyGroup)
        .FirstOrDefaultAsync(x => x.Id == id);
    if (student == null) return Results.NotFound(new { error = "Студент не найден." });
    var query = db.Grades.AsNoTracking().Where(x => x.StudentId == id);
    if (periodId.HasValue) query = query.Where(x => x.AcademicPeriodId == periodId);
    var grades = await query.OrderBy(x => x.Subject!.Name)
        .Select(x => new { x.Id, x.SubjectId, Subject = x.Subject!.Name,
            Hours = x.Subject.StudyHours, x.Value, x.AcademicPeriodId,
            ColumnIndex = db.SubjectColumns
                .Where(c => c.SubjectId == x.SubjectId &&
                    c.StudyGroupId == student.StudyGroupId &&
                    c.AcademicPeriodId == x.AcademicPeriodId)
                .Select(c => (int?)c.ColumnIndex).FirstOrDefault()
        }).ToListAsync();
    return Results.Ok(new { student.Id, student.FullName, Group = student.StudyGroup!.Name, Grades = grades });
});

secured.MapPost("/grades", async (
    GradeRequest request, OmniDbContext db, ClaimsPrincipal user) =>
{
    if (!ExcelImportService.IsValidGrade(request.Value))
        return Results.BadRequest(new { error = "Некорректная оценка." });
    var student = await db.Students.Include(x => x.StudyGroup)
        .FirstOrDefaultAsync(x => x.Id == request.StudentId);
    var subject = await db.Subjects.FindAsync(request.SubjectId);
    var period = await db.AcademicPeriods.FindAsync(request.PeriodId);
    if (student == null || subject == null || period == null)
        return Results.BadRequest(new { error = "Студент, дисциплина или период не найден." });
    if (!await db.SubjectColumns.AnyAsync(x => x.SubjectId == subject.Id &&
        x.AcademicPeriodId == period.Id && x.StudyGroupId == student.StudyGroupId))
        return Results.BadRequest(new { error = "Дисциплина не относится к этой группе и периоду." });

    var value = ExcelImportService.NormalizeGrade(request.Value);
    var grade = await db.Grades.FirstOrDefaultAsync(x =>
        x.StudentId == request.StudentId &&
        x.SubjectId == request.SubjectId &&
        x.AcademicPeriodId == request.PeriodId);
    var old = grade?.Value;
    if (grade == null)
    {
        grade = new Grade
        {
            StudentId = student.Id,
            SubjectId = subject.Id,
            AcademicPeriodId = period.Id
        };
        db.Grades.Add(grade);
    }
    else if (old == value)
    {
        return Results.Ok(new { grade.Id, grade.Value });
    }

    grade.Value = value;
    grade.UpdatedAt = DateTime.UtcNow;
    grade.ImportBatchId = null;
    await db.SaveChangesAsync();
    db.GradeChanges.Add(new GradeChange
    {
        GradeId = grade.Id,
        StudentName = student.FullName,
        GroupName = student.StudyGroup!.Name,
        SubjectName = subject.Name,
        PeriodName = period.Name,
        OldValue = old,
        NewValue = value,
        Reason = "Добавление/изменение вручную через журнал",
        ChangedBy = user.Identity?.Name ?? "Преподаватель"
    });
    await db.SaveChangesAsync();
    return Results.Ok(new { grade.Id, grade.Value });
});

secured.MapPut("/grades/{id:int}", async (
    int id, GradeUpdateRequest request, OmniDbContext db, ClaimsPrincipal user) =>
{
    var grade = await db.Grades.Include(x => x.Student).ThenInclude(x => x!.StudyGroup)
        .Include(x => x.Subject).Include(x => x.AcademicPeriod)
        .FirstOrDefaultAsync(x => x.Id == id);
    if (grade == null) return Results.NotFound(new { error = "Оценка не найдена." });
    if (!ExcelImportService.IsValidGrade(request.Value))
        return Results.BadRequest(new { error = "Некорректная оценка." });
    var value = ExcelImportService.NormalizeGrade(request.Value);
    if (value == grade.Value) return Results.Ok(new { grade.Id, grade.Value });
    if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
        return Results.BadRequest(new { error = "Укажите причину изменения (до 500 символов)." });

    db.GradeChanges.Add(new GradeChange
    {
        GradeId = grade.Id,
        StudentName = grade.Student!.FullName,
        GroupName = grade.Student.StudyGroup!.Name,
        SubjectName = grade.Subject!.Name,
        PeriodName = grade.AcademicPeriod!.Name,
        OldValue = grade.Value,
        NewValue = value,
        Reason = request.Reason.Trim(),
        ChangedBy = user.Identity?.Name ?? "Преподаватель"
    });
    grade.Value = value;
    grade.UpdatedAt = DateTime.UtcNow;
    grade.ImportBatchId = null;
    await db.SaveChangesAsync();
    return Results.Ok(new { grade.Id, grade.Value });
});

secured.MapDelete("/grades/{id:int}", async (
    int id, string? reason, OmniDbContext db, ClaimsPrincipal user) =>
{
    if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
        return Results.BadRequest(new { error = "Для удаления укажите причину (до 500 символов)." });
    var grade = await db.Grades.Include(x => x.Student).ThenInclude(x => x!.StudyGroup)
        .Include(x => x.Subject).Include(x => x.AcademicPeriod)
        .FirstOrDefaultAsync(x => x.Id == id);
    if (grade == null) return Results.NotFound(new { error = "Оценка не найдена." });
    db.GradeChanges.Add(new GradeChange
    {
        GradeId = grade.Id,
        StudentName = grade.Student!.FullName,
        GroupName = grade.Student.StudyGroup!.Name,
        SubjectName = grade.Subject!.Name,
        PeriodName = grade.AcademicPeriod!.Name,
        OldValue = grade.Value,
        NewValue = null,
        Reason = reason.Trim(),
        ChangedBy = user.Identity?.Name ?? "Преподаватель"
    });
    db.Grades.Remove(grade);
    await db.SaveChangesAsync();
    return Results.Ok();
});

secured.MapGet("/imports", async (OmniDbContext db) =>
    await db.ImportBatches.AsNoTracking().OrderByDescending(x => x.ImportedAt)
        .Take(100).Select(x => new { x.Id, x.FileName, x.ImportedAt,
            Group = x.StudyGroup!.Name, Period = x.AcademicPeriod!.Name,
            x.InsertedCount, x.ReplacedCount, x.RemovedCount }).ToListAsync());

secured.MapPost("/imports/preview", async (HttpRequest request, ExcelImportService service) =>
{
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "Выберите файл Excel." });
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    if (file == null) return Results.BadRequest(new { error = "Файл не найден." });
    try
    {
        var preview = await service.ParseAsync(file);
        return Results.Ok(new { preview.Subjects, preview.Students, GradeCount = preview.Grades.Count,
            preview.EmptyCells, preview.Errors, preview.HeaderRow,
            Samples = preview.Grades.Take(8) });
    }
    catch (Exception ex) when (ex is InvalidOperationException or System.IO.InvalidDataException)
    { return Results.BadRequest(new { error = ex.Message }); }
});

secured.MapPost("/imports/apply", async (HttpRequest request, ExcelImportService service, OmniDbContext db) =>
{
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "Отправьте файл Excel." });
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    var group = form["group"].ToString();
    if (file == null || !int.TryParse(form["periodId"], out var periodId))
        return Results.BadRequest(new { error = "Не указан файл или учебный период." });
    try
    {
        var preview = await service.ParseAsync(file);
        var result = await service.ApplyAsync(
            db, preview, file.FileName, group, periodId,
            request.HttpContext.User.Identity?.Name ?? "Преподаватель");
        return Results.Ok(result);
    }
    catch (Exception ex) when (ex is InvalidOperationException or System.IO.InvalidDataException)
    { return Results.BadRequest(new { error = ex.Message }); }
});

secured.MapGet("/export/grades.csv", async (
    int? groupId,
    int? subjectId,
    int? periodId,
    string? q,
    string? value,
    OmniDbContext db) =>
{
    // Keep filters consistent with GET /api/grades and the Journal screen.
    var query = db.Grades.AsNoTracking().AsQueryable();
    if (groupId.HasValue)
        query = query.Where(x => x.Student!.StudyGroupId == groupId.Value);
    if (subjectId.HasValue)
        query = query.Where(x => x.SubjectId == subjectId.Value);
    if (periodId.HasValue)
        query = query.Where(x => x.AcademicPeriodId == periodId.Value);
    if (!string.IsNullOrWhiteSpace(q))
        query = query.Where(x => EF.Functions.ILike(x.Student!.FullName, $"%{q.Trim()}%"));
    if (!string.IsNullOrWhiteSpace(value))
        query = query.Where(x => x.Value == value);

    var items = await query.OrderBy(x => x.Student!.StudyGroup!.Name)
        .ThenBy(x => x.Student!.FullName).ThenBy(x => x.Subject!.Name)
        .Select(x => new { Group = x.Student!.StudyGroup!.Name, Name = x.Student.FullName,
            Subject = x.Subject!.Name, x.Value, Period = x.AcademicPeriod!.Name,
            ColumnIndex = db.SubjectColumns
                .Where(c => c.SubjectId == x.SubjectId &&
                    c.StudyGroupId == x.Student.StudyGroupId &&
                    c.AcademicPeriodId == x.AcademicPeriodId)
                .Select(c => (int?)c.ColumnIndex).FirstOrDefault()
        }).ToListAsync();
    static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    var content = new StringBuilder("Группа;ФИО;Дисциплина;Столбец;Оценка;Период\r\n");
    foreach (var x in items)
        content.AppendLine(string.Join(';', new[] { x.Group, x.Name, x.Subject, x.ColumnIndex?.ToString() ?? "", x.Value, x.Period }.Select(Csv)));
    return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(content.ToString())).ToArray(),
        "text/csv", "omni_grades.csv");
});

app.MapFallbackToFile("index.html");
app.Run();
