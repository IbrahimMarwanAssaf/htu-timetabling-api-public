using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Timetabling.Api.Auth;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Local login (FR-001, NFR-018, D-32): sign in with a user name and password that the administrator created,
/// sign out, and "who am I". The session is an HttpOnly cookie; every later POST/PUT/DELETE also needs the
/// <c>X-XSRF-TOKEN</c> header with the value of the <c>XSRF-TOKEN</c> cookie (antiforgery).
/// </summary>
[ApiController]
[Route("api/auth")]
public class AuthController(UserManager<AppUser> users, SignInManager<AppUser> signIn, IAntiforgery antiforgery) : ControllerBase
{
    public sealed record LoginRequest([Required] string UserName, [Required] string Password);

    public sealed record ChangePasswordRequest([Required] string CurrentPassword, [Required] string NewPassword);

    /// <summary>The signed-in account. <c>InstructorId</c> is set for Instructor accounts only.</summary>
    public sealed record MeDto(string UserName, string Role, int? InstructorId);

    /// <summary>The antiforgery token, also set in the <c>XSRF-TOKEN</c> cookie.</summary>
    public sealed record AntiforgeryDto(string HeaderName, string Token);

    /// <summary>
    /// Signs in. A wrong user name, wrong password, deactivated or locked account all give the same 401, so the answer
    /// does not reveal which accounts exist. Five wrong passwords in a row lock the account for 15 minutes (D-82). On success it sets the session cookie and a fresh XSRF-TOKEN cookie.
    /// Exempt from antiforgery: there is no session yet, and the SameSite=Strict cookies limit login from other sites.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [ProducesResponseType<MeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<MeDto>> Login(LoginRequest request)
    {
        var user = await users.FindByNameAsync(request.UserName.Trim());
        if (user is null || !user.IsActive
            || !(await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true)).Succeeded)
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Sign-in failed.",
                detail: "The user name or password is wrong, or the account is deactivated or locked. "
                    + "Five wrong passwords in a row lock an account for 15 minutes.");
        }

        var principal = await signIn.CreateUserPrincipalAsync(user);
        await HttpContext.SignInAsync(IdentityConstants.ApplicationScheme, principal,
            new AuthenticationProperties { IsPersistent = false });   // session cookie: gone when the browser closes
        HttpContext.User = principal;                                   // so the new antiforgery token belongs to this user
        AuthSetup.IssueAntiforgeryToken(antiforgery, HttpContext);
        return ToMe(principal, user);
    }

    /// <summary>Signs out and issues an anonymous antiforgery token.</summary>
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        AuthSetup.IssueAntiforgeryToken(antiforgery, HttpContext);
        return NoContent();
    }

    /// <summary>
    /// The signed-in user changes their own password (D-74, NFR-018); every role may. The current password is needed, so
    /// someone at an unlocked computer can't take over the account. 400: <c>errors.CurrentPassword</c> when it is wrong,
    /// <c>errors.NewPassword</c> when Identity's rules refuse the new one (D-53); then nothing changes. This session stays
    /// open, the account's other sessions end. Not 401 for a wrong password: 401 means "your session has ended".
    /// </summary>
    [HttpPost("change-password")]
    [Authorize(Policy = Policies.AllRoles)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        if (await users.GetUserAsync(User) is not { } user) return Unauthorized();
        // Checks the current password and the rules, stores the salted hash and renews the security stamp.
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors)
            {
                if (e.Code == nameof(IdentityErrorDescriber.PasswordMismatch))
                    ModelState.AddModelError(nameof(request.CurrentPassword), "The current password is not correct.");
                else ModelState.AddModelError(nameof(request.NewPassword), e.Description);
            }
            return ValidationProblem(ModelState);
        }
        await signIn.RefreshSignInAsync(user);   // a cookie with the new stamp, for this session only
        return NoContent();
    }

    /// <summary>The signed-in account: user name, role and (Instructor role) instructor ID. 401 when not signed in.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<MeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<MeDto>> Me()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        AuthSetup.IssueAntiforgeryToken(antiforgery, HttpContext);
        return ToMe(User, user);
    }

    /// <summary>
    /// A fresh antiforgery token for the current visitor (signed in or not), for a SPA that cannot read the
    /// XSRF-TOKEN cookie. Send it in the header named by <c>headerName</c>.
    /// </summary>
    [HttpGet("antiforgery")]
    [AllowAnonymous]
    [ProducesResponseType<AntiforgeryDto>(StatusCodes.Status200OK)]
    public AntiforgeryDto Antiforgery() => new(AuthSetup.AntiforgeryHeader, AuthSetup.IssueAntiforgeryToken(antiforgery, HttpContext));

    private static MeDto ToMe(ClaimsPrincipal principal, AppUser user) =>
        new(user.UserName!, principal.FindFirstValue(ClaimTypes.Role) ?? "", user.InstructorId);
}
