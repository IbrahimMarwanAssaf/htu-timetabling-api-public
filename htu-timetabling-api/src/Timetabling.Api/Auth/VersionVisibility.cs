using System.Security.Claims;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Auth;

/// <summary>
/// Which timetable versions a role may see (D-51, FR-044, FR-059): Admin all; Dean Under review, Approved, Published
/// and Superseded; Instructor and Student only Published (one per term). Every endpoint that returns a version or
/// anything read from it filters with this method and answers 404 for the rest, so a hidden version looks like one
/// that does not exist.
/// </summary>
public static class VersionVisibility
{
    public static IQueryable<TimetableVersion> VisibleTo(this IQueryable<TimetableVersion> versions, ClaimsPrincipal user) =>
        user.IsInRole(AppRoles.Admin) ? versions
        : user.IsInRole(AppRoles.Dean) ? versions.Where(v => v.Status == VersionStatus.UnderReview || v.Status == VersionStatus.Approved
            || v.Status == VersionStatus.Published || v.Status == VersionStatus.Superseded)
        : versions.Where(v => v.Status == VersionStatus.Published);
}
