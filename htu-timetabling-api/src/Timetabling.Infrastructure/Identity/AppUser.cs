using Microsoft.AspNetCore.Identity;
using Timetabling.Domain.Entities;

namespace Timetabling.Infrastructure.Identity;

/// <summary>
/// A local account (FR-001, NFR-018, D-32). The administrator creates it; there is no self-registration and no
/// external identity provider. The password is kept only as the salted hash of the ASP.NET Core Identity hasher
/// (<see cref="IdentityUser.PasswordHash"/>). Each account has exactly one role (<see cref="AppRoles"/>).
/// </summary>
public class AppUser : IdentityUser
{
    /// <summary>For an Instructor account: the instructor it belongs to (D-30 "my schedule", FR-049). Null otherwise.</summary>
    public int? InstructorId { get; set; }
    public Instructor? Instructor { get; set; }

    /// <summary>False after the administrator deactivates the account: it can no longer sign in.</summary>
    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The four roles of FR-001. "Admin" is the Scheduling Administrator.</summary>
public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Dean = "Dean";
    public const string Instructor = "Instructor";
    public const string Student = "Student";

    public static readonly IReadOnlyList<string> All = [Admin, Dean, Instructor, Student];

    /// <summary>Fixed role rows seeded by the migration, so every database has the same four roles.</summary>
    internal static readonly IReadOnlyList<IdentityRole> Seed =
    [
        new() { Id = "role-admin", Name = Admin, NormalizedName = "ADMIN", ConcurrencyStamp = "seed-admin" },
        new() { Id = "role-dean", Name = Dean, NormalizedName = "DEAN", ConcurrencyStamp = "seed-dean" },
        new() { Id = "role-instructor", Name = Instructor, NormalizedName = "INSTRUCTOR", ConcurrencyStamp = "seed-instructor" },
        new() { Id = "role-student", Name = Student, NormalizedName = "STUDENT", ConcurrencyStamp = "seed-student" },
    ];
}
