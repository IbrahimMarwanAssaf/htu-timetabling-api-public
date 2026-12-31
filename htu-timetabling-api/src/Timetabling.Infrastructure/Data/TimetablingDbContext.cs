using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Infrastructure.Data;

/// <summary>
/// EF Core context for PostgreSQL (spec §18; postgres-efcore skill). Table and column names are snake_case.
/// It also holds the local accounts of ASP.NET Core Identity (FR-001, NFR-018, D-32): tables users, roles, user_roles…
/// </summary>
public class TimetablingDbContext(DbContextOptions<TimetablingDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Term> Terms => Set<Term>();
    public DbSet<TimeSlot> TimeSlots => Set<TimeSlot>();
    public DbSet<DayPattern> DayPatterns => Set<DayPattern>();
    public DbSet<Hall> Halls => Set<Hall>();
    public DbSet<HallAlias> HallAliases => Set<HallAlias>();
    public DbSet<CourseGroup> CourseGroups => Set<CourseGroup>();
    public DbSet<CourseCode> CourseCodes => Set<CourseCode>();
    public DbSet<PlanCourse> PlanCourses => Set<PlanCourse>();
    public DbSet<ClashGroup> ClashGroups => Set<ClashGroup>();
    public DbSet<RankLimit> RankLimits => Set<RankLimit>();
    public DbSet<SectionLimitSetting> SectionLimits => Set<SectionLimitSetting>();
    public DbSet<ProgramName> Programs => Set<ProgramName>();
    public DbSet<Instructor> Instructors => Set<Instructor>();
    public DbSet<InstructorAlias> InstructorAliases => Set<InstructorAlias>();
    public DbSet<InstructorPreference> InstructorPreferences => Set<InstructorPreference>();
    public DbSet<InstructorUnavailability> InstructorUnavailabilities => Set<InstructorUnavailability>();
    public DbSet<Eligibility> Eligibilities => Set<Eligibility>();
    public DbSet<Offering> Offerings => Set<Offering>();
    public DbSet<Section> Sections => Set<Section>();
    public DbSet<PlaceholderEvent> PlaceholderEvents => Set<PlaceholderEvent>();
    public DbSet<ConstraintTemplate> ConstraintTemplates => Set<ConstraintTemplate>();
    public DbSet<RuleSetting> RuleSettings => Set<RuleSetting>();
    public DbSet<TimetableVersion> TimetableVersions => Set<TimetableVersion>();
    public DbSet<VersionStatusChange> VersionStatusChanges => Set<VersionStatusChange>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<RemovedImportItem> RemovedImportItems => Set<RemovedImportItem>();
    public DbSet<EligibilityChoice> EligibilityChoices => Set<EligibilityChoice>();
    public DbSet<Run> Runs => Set<Run>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);   // Identity tables
        ConfigureAccounts(b);

        b.Entity<Term>().HasIndex(x => x.Name).IsUnique();

        b.Entity<TimeSlot>(e =>
        {
            e.HasKey(x => x.Index);
            e.Property(x => x.Index).ValueGeneratedNever();
            e.ToTable(t => t.HasCheckConstraint("ck_time_slot_index", "index BETWEEN 1 AND 6"));
        });

        b.Entity<DayPattern>().HasIndex(x => x.Code).IsUnique();

        b.Entity<Hall>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_hall_capacity", "capacity > 0"));
            e.HasMany(x => x.Aliases).WithOne().HasForeignKey(x => x.HallId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<HallAlias>().HasIndex(x => x.Alias).IsUnique();

        b.Entity<CourseGroup>(e =>
        {
            e.HasIndex(x => x.Label).IsUnique();
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_course_group_section_limit", "section_limit > 0");
                t.HasCheckConstraint("ck_course_group_meeting_slots", "meeting_slots IN (1, 2)");
                // HC-027, D-06: Bootcamp is taught by another school and its blocks are 3 hours long.
                t.HasCheckConstraint("ck_course_group_bootcamp", "NOT is_bootcamp OR (is_placeholder AND meeting_slots = 2)");
            });
            e.HasMany(x => x.Codes).WithOne().HasForeignKey(x => x.CourseGroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.FixedHalls).WithMany().UsingEntity("course_group_fixed_hall");
        });
        b.Entity<CourseCode>().HasIndex(x => x.Code);   // not unique: '201471' serves two Special Topics groups (D-14)

        b.Entity<PlanCourse>(e =>
        {
            e.HasOne<CourseGroup>().WithMany().HasForeignKey(x => x.CourseGroupId);
            e.HasIndex(x => new { x.Plan, x.Program, x.YearLevel });
        });

        b.Entity<ClashGroup>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
            e.HasMany(x => x.Courses).WithMany().UsingEntity("clash_group_course");
        });

        b.Entity<RankLimit>(e =>
        {
            e.HasKey(x => x.Rank);
            e.Property(x => x.Rank).ValueGeneratedNever();
        });

        // FR-018, D-20: one row, so there is never a question which limits apply.
        b.Entity<SectionLimitSetting>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("section_limits", t => t.HasCheckConstraint("ck_section_limits_one_row", "id = 1 AND pearson > 0 AND other > 0"));
        });

        b.Entity<ProgramName>(e =>
        {
            e.ToTable("programs");
            e.HasKey(x => x.Program);
            e.Property(x => x.Program).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(200);
        });

        b.Entity<Instructor>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
            e.HasMany(x => x.Aliases).WithOne().HasForeignKey(x => x.InstructorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.AvailableInSummer).HasDefaultValue(false);   // D-56
        });
        b.Entity<InstructorAlias>().HasIndex(x => x.Alias).IsUnique();

        b.Entity<InstructorPreference>(e =>
        {
            e.HasOne(x => x.Instructor).WithMany().HasForeignKey(x => x.InstructorId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId);
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.CarriedFromTermId).OnDelete(DeleteBehavior.Restrict);   // D-55
            e.HasIndex(x => new { x.InstructorId, x.TermId }).IsUnique();
            e.OwnsOne(x => x.Provenance);
        });

        b.Entity<InstructorUnavailability>(e =>
        {
            e.HasOne<Instructor>().WithMany().HasForeignKey(x => x.InstructorId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId);
        });

        b.Entity<Eligibility>(e =>
        {
            e.HasOne(x => x.Instructor).WithMany().HasForeignKey(x => x.InstructorId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CourseGroup>().WithMany().HasForeignKey(x => x.CourseGroupId);
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId);
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.CarriedFromTermId).OnDelete(DeleteBehavior.Restrict);   // D-55
            e.HasIndex(x => new { x.InstructorId, x.CourseGroupId, x.Source, x.TermId }).IsUnique();
        });

        b.Entity<Offering>(e =>
        {
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId);
            e.HasOne(x => x.CourseGroup).WithMany().HasForeignKey(x => x.CourseGroupId);
            e.HasIndex(x => new { x.TermId, x.CourseGroupId }).IsUnique();
            e.HasMany(x => x.Sections).WithOne().HasForeignKey(x => x.OfferingId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Section>(e =>
        {
            e.HasIndex(x => new { x.OfferingId, x.Number }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_section_capacity_override", "capacity_override BETWEEN 0 AND 2"));
            e.Property(x => x.IsActive).HasDefaultValue(true);   // D-52, D-83: existing sections stay active
            e.OwnsOne(x => x.Provenance);
            e.HasOne(x => x.Placeholder).WithOne().HasForeignKey<PlaceholderEvent>(x => x.SectionId).OnDelete(DeleteBehavior.Cascade);
        });

        // HC-029, D-09, FR-056: the agreed time and assigned hall of a placeholder section.
        b.Entity<PlaceholderEvent>(e =>
        {
            e.HasKey(x => x.SectionId);
            e.Property(x => x.SectionId).ValueGeneratedNever();
            e.HasOne<DayPattern>().WithMany().HasForeignKey(x => x.DayPatternId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Hall>().WithMany().HasForeignKey(x => x.HallId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_placeholder_event_time", "(day_pattern_id IS NULL) = (start_slot IS NULL) AND (session_slot IS NULL OR start_slot IS NOT NULL)");
                t.HasCheckConstraint("ck_placeholder_event_slots", "start_slot BETWEEN 1 AND 6 AND session_slot BETWEEN 1 AND 6");
            });
        });

        b.Entity<ConstraintTemplate>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
            e.HasMany(x => x.Rules).WithOne().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<RuleSetting>().HasIndex(x => new { x.TemplateId, x.RuleId }).IsUnique();

        b.Entity<TimetableVersion>(e =>
        {
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId);
            e.HasMany(x => x.Assignments).WithOne().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
            // One run saves at most one version (FR-060); deleting a run keeps the version.
            e.HasOne(x => x.Run).WithOne(r => r.ResultVersion).HasForeignKey<TimetableVersion>(x => x.RunId).OnDelete(DeleteBehavior.SetNull);
            // D-50: a Manual draft remembers its source version.
            e.HasOne<TimetableVersion>().WithMany().HasForeignKey(x => x.CopiedFromVersionId).OnDelete(DeleteBehavior.SetNull);
            // D-51: the database itself allows only one Published version per term.
            e.HasIndex(x => x.TermId, "PublishedPerTerm").IsUnique().HasFilter($"status = {(int)VersionStatus.Published}")
                .HasDatabaseName("ix_timetable_versions_term_id_published");
            e.HasIndex(x => x.TermId);
        });

        // Status history of a version (D-51, FR-044): read per version in the order of the changes.
        b.Entity<VersionStatusChange>(e =>
        {
            e.HasOne<TimetableVersion>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.From).HasColumnName("from_status");   // "from" and "to" are SQL keywords
            e.Property(x => x.To).HasColumnName("to_status");
            e.Property(x => x.ChangedBy).HasMaxLength(256);   // the length of an Identity user name
            e.Property(x => x.Comment).HasMaxLength(2000);
        });

        // Optimisation runs (FR-060, NFR-002).
        b.Entity<Run>(e =>
        {
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId);
            e.HasOne<ConstraintTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<TimetableVersion>().WithMany().HasForeignKey(x => x.BaseVersionId).OnDelete(DeleteBehavior.SetNull);   // FR-034
            e.HasIndex(x => new { x.TermId, x.CreatedAt });
            e.HasIndex(x => x.Status);
            // FR-046: written once and read as a whole, so one JSON column instead of a table.
            e.Property(x => x.Rules).HasColumnType("jsonb").HasConversion(
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => JsonSerializer.Deserialize<List<RunRule>>(v, JsonSerializerOptions.Default),
                new ValueComparer<List<RunRule>?>(
                    (a, b) => a == b || (a != null && b != null && a.SequenceEqual(b)),
                    v => v == null ? 0 : v.Count,
                    v => v == null ? null : v.ToList()));
            e.Property(x => x.DataFingerprint).HasMaxLength(16);
            e.ToTable(t => t.HasCheckConstraint("ck_run_time_limit", "time_limit_seconds BETWEEN 1 AND 600"));
        });

        b.Entity<Assignment>(e =>
        {
            e.HasOne(x => x.Section).WithMany().HasForeignKey(x => x.SectionId);
            e.HasOne<DayPattern>().WithMany().HasForeignKey(x => x.DayPatternId).OnDelete(DeleteBehavior.Restrict);   // D-83: a pattern in use is never deleted
            e.HasOne<Hall>().WithMany().HasForeignKey(x => x.HallId);
            e.HasOne<Instructor>().WithMany().HasForeignKey(x => x.InstructorId);
            e.HasIndex(x => new { x.VersionId, x.SectionId }).IsUnique();
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_assignment_start_slot", "start_slot BETWEEN 1 AND 6");
                t.HasCheckConstraint("ck_assignment_session_slot", "session_slot BETWEEN 1 AND 6");   // null passes (HC-027)
            });
        });

        // D-52: what the administrator removed; one record per item (nulls compare equal in the unique index).
        b.Entity<RemovedImportItem>(e =>
        {
            e.HasOne<CourseGroup>().WithMany().HasForeignKey(x => x.CourseGroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Kind, x.CourseGroupId, x.Code, x.HallId, x.InstructorId, x.TermId }).IsUnique().AreNullsDistinct(false);
        });

        // D-61: the administrator's choices with their time; read per instructor and course group.
        b.Entity<EligibilityChoice>(e =>
        {
            e.HasOne<Instructor>().WithMany().HasForeignKey(x => x.InstructorId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CourseGroup>().WithMany().HasForeignKey(x => x.CourseGroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Term>().WithMany().HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.MadeBy).HasMaxLength(256);   // the length of an Identity user name
            e.HasIndex(x => new { x.InstructorId, x.CourseGroupId, x.MadeAt });
        });

        ReferenceData.Seed(b);
    }

    /// <summary>Local accounts (FR-001, NFR-018, D-32): snake_case plural table names and the four seeded roles.</summary>
    private static void ConfigureAccounts(ModelBuilder b)
    {
        b.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            // An instructor can't be deleted while an account points to it; instructors are deactivated instead.
            e.HasOne(x => x.Instructor).WithMany().HasForeignKey(x => x.InstructorId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.InstructorId).IsUnique();   // one account per instructor
        });
        b.Entity<IdentityRole>(e =>
        {
            e.ToTable("roles");
            e.HasData(AppRoles.Seed);
        });
        b.Entity<IdentityUserRole<string>>().ToTable("user_roles");
        b.Entity<IdentityUserClaim<string>>().ToTable("user_claims");
        b.Entity<IdentityUserLogin<string>>().ToTable("user_logins");
        b.Entity<IdentityUserToken<string>>().ToTable("user_tokens");
        b.Entity<IdentityRoleClaim<string>>().ToTable("role_claims");
    }
}
