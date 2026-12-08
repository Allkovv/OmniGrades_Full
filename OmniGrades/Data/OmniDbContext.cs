using Microsoft.EntityFrameworkCore;

namespace OmniGrades.Data;

public class OmniDbContext(DbContextOptions<OmniDbContext> options) : DbContext(options)
{
    public DbSet<Teacher> Teachers => Set<Teacher>();
    public DbSet<StudyGroup> StudyGroups => Set<StudyGroup>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<AcademicPeriod> AcademicPeriods => Set<AcademicPeriod>();
    public DbSet<Grade> Grades => Set<Grade>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<SubjectColumn> SubjectColumns => Set<SubjectColumn>();
    public DbSet<GradeChange> GradeChanges => Set<GradeChange>();
    public DbSet<HoursChange> HoursChanges => Set<HoursChange>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Teacher>().HasIndex(x => x.Username).IsUnique();
        model.Entity<StudyGroup>().HasIndex(x => x.Name).IsUnique();
        model.Entity<Student>().HasIndex(x => new { x.StudyGroupId, x.FullName }).IsUnique();
        model.Entity<Subject>().HasIndex(x => x.Name);
        model.Entity<SubjectColumn>().HasIndex(x => new { x.StudyGroupId, x.AcademicPeriodId, x.ColumnIndex }).IsUnique();
        model.Entity<SubjectColumn>().HasIndex(x => new { x.StudyGroupId, x.AcademicPeriodId, x.SubjectId }).IsUnique();
        model.Entity<SubjectColumn>().HasOne(x => x.Subject).WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<SubjectColumn>().HasOne(x => x.StudyGroup).WithMany().HasForeignKey(x => x.StudyGroupId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<SubjectColumn>().HasOne(x => x.AcademicPeriod).WithMany().HasForeignKey(x => x.AcademicPeriodId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<AcademicPeriod>().HasIndex(x => x.Name).IsUnique();
        model.Entity<Grade>().HasIndex(x => new { x.StudentId, x.SubjectId, x.AcademicPeriodId }).IsUnique();
        model.Entity<Grade>().HasOne(x => x.Student).WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<Grade>().HasOne(x => x.Subject).WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Grade>().HasOne(x => x.AcademicPeriod).WithMany().HasForeignKey(x => x.AcademicPeriodId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Grade>().HasOne(x => x.ImportBatch).WithMany().HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.SetNull);
        model.Entity<ImportBatch>().HasOne(x => x.StudyGroup).WithMany().HasForeignKey(x => x.StudyGroupId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<ImportBatch>().HasOne(x => x.AcademicPeriod).WithMany().HasForeignKey(x => x.AcademicPeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}
