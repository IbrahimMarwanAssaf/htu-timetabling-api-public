using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Api.Controllers.Management;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Account management by the Scheduling Administrator (FR-001, NFR-018, D-32): create, list, reset a password,
/// deactivate and reactivate. There is no self-registration. Passwords are never returned; only Identity's salted
/// hash is stored. Each account has exactly one role: Admin, Dean, Instructor or Student. An Instructor account
/// is linked to one instructor (<c>instructorId</c>), for "my schedule" later (D-30, FR-049).
/// </summary>
[ApiController]
[Route("api/accounts")]
[Authorize(Policy = Policies.Admin)]
public class AccountsController(UserManager<AppUser> users, TimetablingDbContext db) : ControllerBase
{
    public sealed record AccountDto(string Id, string UserName, string Role, int? InstructorId, string? InstructorName,
        bool IsActive, DateTimeOffset CreatedAt);

    public sealed record CreateAccountRequest(
        [Required] string UserName,
        [Required] string Password,
        [Required] string Role,
        int? InstructorId);

    public sealed record ResetPasswordRequest([Required] string NewPassword);

    /// <summary>All accounts, by user name.</summary>
    [HttpGet]
    public async Task<IReadOnlyList<AccountDto>> List(CancellationToken ct) => await LoadAsync(null, ct);

    [HttpGet("{id}")]
    [ProducesResponseType<AccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountDto>> Get(string id, CancellationToken ct) =>
        (await LoadAsync(id, ct)).SingleOrDefault() is { } dto ? dto : NotFound();

    /// <summary>
    /// Creates an account. 400: unknown role, a password Identity's rules refuse (<c>errors.Password</c>), an Instructor
    /// account without an existing instructor, or an instructor on another role. 409: the user name is taken, or the
    /// instructor already has an account.
    /// </summary>
    [HttpPost]
    [ProducesResponseType<AccountDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AccountDto>> Create(CreateAccountRequest request, CancellationToken ct)
    {
        var userName = request.UserName.Trim();
        var role = AppRoles.All.FirstOrDefault(r => string.Equals(r, request.Role?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (role is null)
            ModelState.AddModelError(nameof(request.Role), $"Role must be one of {string.Join(", ", AppRoles.All)}.");
        else if (role == AppRoles.Instructor && request.InstructorId is null)
            ModelState.AddModelError(nameof(request.InstructorId), "An Instructor account needs instructorId.");
        else if (role != AppRoles.Instructor && request.InstructorId is not null)
            ModelState.AddModelError(nameof(request.InstructorId), "Only an Instructor account is linked to an instructor.");
        if (request.InstructorId is { } iid && !await db.Instructors.AnyAsync(i => i.Id == iid, ct))
            ModelState.AddModelError(nameof(request.InstructorId), $"Instructor {iid} does not exist.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        if (await users.FindByNameAsync(userName) is not null)
            return this.ConflictProblem($"The user name '{userName}' is taken.");
        if (request.InstructorId is { } linked && await db.Users.AnyAsync(u => u.InstructorId == linked, ct))
            return this.ConflictProblem($"Instructor {linked} already has an account.");

        var user = new AppUser { UserName = userName, InstructorId = request.InstructorId, CreatedAt = DateTimeOffset.UtcNow };
        var created = await users.CreateAsync(user, request.Password);   // hashes the password (NFR-018)
        if (!created.Succeeded) return IdentityProblem(created);
        var added = await users.AddToRoleAsync(user, role!);
        if (!added.Succeeded) return IdentityProblem(added);

        return CreatedAtAction(nameof(Get), new { id = user.Id }, (await LoadAsync(user.Id, ct)).Single());
    }

    /// <summary>
    /// Sets a new password chosen by the administrator. The account's open sessions end, and a lock after wrong
    /// passwords is lifted (D-82).
    /// </summary>
    [HttpPost("{id}/reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetPassword(string id, ResetPasswordRequest request)
    {
        if (await users.FindByIdAsync(id) is not { } user) return NotFound();
        // Validate first, so a refused password leaves the old one in place.
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, user, request.NewPassword);
            if (!check.Succeeded) return IdentityProblem(check);
        }
        user.PasswordHash = users.PasswordHasher.HashPassword(user, request.NewPassword);   // salted hash only (NFR-018)
        user.LockoutEnd = null;                                                             // D-82
        user.AccessFailedCount = 0;
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user);   // ends the account's open sessions
        return NoContent();
    }

    /// <summary>
    /// Deactivates an account: it can't sign in and its open sessions end. Past data is kept. 409 for your own account
    /// or the last active administrator, so the system always keeps one administrator.
    /// </summary>
    [HttpPost("{id}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deactivate(string id)
    {
        if (await users.FindByIdAsync(id) is not { } user) return NotFound();
        if (user.Id == users.GetUserId(User)) return this.ConflictProblem("You can't deactivate your own account.");
        if (user.IsActive && await users.IsInRoleAsync(user, AppRoles.Admin)
            && (await users.GetUsersInRoleAsync(AppRoles.Admin)).Count(u => u.IsActive) <= 1)
            return this.ConflictProblem("This is the last active administrator.");

        user.IsActive = false;
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user);   // ends the account's open sessions
        return NoContent();
    }

    /// <summary>Lets a deactivated account sign in again.</summary>
    [HttpPost("{id}/activate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Activate(string id)
    {
        if (await users.FindByIdAsync(id) is not { } user) return NotFound();
        user.IsActive = true;
        await users.UpdateAsync(user);
        return NoContent();
    }

    /// <summary>Accounts with their role and instructor name: two simple queries, joined in memory (few accounts).</summary>
    private async Task<List<AccountDto>> LoadAsync(string? id, CancellationToken ct)
    {
        var accounts = await db.Users.AsNoTracking()
            .Where(u => id == null || u.Id == id)
            .Select(u => new { u.Id, u.UserName, u.InstructorId, InstructorName = u.Instructor != null ? u.Instructor.Name : null, u.IsActive, u.CreatedAt })
            .ToListAsync(ct);
        var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id select new { ur.UserId, r.Name })
            .ToDictionaryAsync(x => x.UserId, x => x.Name, ct);
        return accounts
            .Select(u => new AccountDto(u.Id, u.UserName!, roles.GetValueOrDefault(u.Id) ?? "", u.InstructorId, u.InstructorName, u.IsActive, u.CreatedAt))
            .OrderBy(a => a.UserName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>400 with Identity's messages, e.g. the password rules, under <c>errors.Password</c> or <c>errors.UserName</c>.</summary>
    private ActionResult IdentityProblem(IdentityResult result)
    {
        foreach (var e in result.Errors)
            ModelState.AddModelError(e.Code.Contains("Password", StringComparison.Ordinal) ? "Password" :
                e.Code.Contains("UserName", StringComparison.Ordinal) ? "UserName" : e.Code, e.Description);
        return ValidationProblem(ModelState);
    }
}
