namespace Timetabling.Api.Tests.Rights;

/// <summary>
/// Who may call an endpoint. <see cref="Anyone"/> needs no login; every other value needs an active account.
/// </summary>
[Flags]
public enum Who
{
    Student = 1,
    Instructor = 2,
    Dean = 4,
    Admin = 8,
    AdminAndDean = Admin | Dean,
    AllRoles = Admin | Dean | Instructor | Student,
    Anyone = 16 | AllRoles,
}

/// <summary>
/// One row of the rights table: method and route as the API declares them, the roles that may call it, and the spec IDs
/// that say so. <c>Open</c> names the question the owner was asked where the spec did not state the right, and so where
/// to read the answer (<see cref="RightsTable.Questions"/>).
/// </summary>
public sealed record Right(string Method, string Route, Who Who, string Spec, string? Open = null)
{
    public override string ToString() => $"{Method} {Route}";
}

/// <summary>
/// The rights of every endpoint of the API (FR-001…FR-003, NFR-008), in one place. <see cref="EndpointRightsTests"/> finds the
/// endpoints in the running application and fails when one is missing here, so a new endpoint needs a row first.
/// Which versions a role sees inside an endpoint it may call is D-51 and is tested separately.
/// </summary>
public static class RightsTable
{
    /// <summary>Rights the spec did not state, asked to the owner, with the answer. All three were decided on 20-12-2026 (D-77).</summary>
    public static readonly IReadOnlyDictionary<string, string> Questions = new Dictionary<string, string>
    {
        ["Q1"] = "May the Dean read the planning data (instructors with rank, limits, preferences, form answers and eligible courses; offerings; clash groups; templates)? "
                 + "The spec only names loads, evaluation, acceptance and export for the Dean (D-57). "
                 + "Answer: yes, kept as built (D-77).",
        ["Q2"] = "May instructors and students read the general lists (terms, halls, course groups, all instructor names) also while nothing is published? "
                 + "Answer: yes, kept as built (D-77).",
        ["Q3"] = "May instructors and students see the version's name, its run ID and copied-from ID, and the lock flags of the sections? D-57 doesn't name them. "
                 + "The IDs open nothing for these roles. "
                 + "Answer: no, implemented (D-77): for them the name is '<term> timetable', the run and copied-from IDs are null and the locks are false.",
    };

    public static readonly IReadOnlyList<Right> All =
    [
        // Login. Accounts are created by the administrator only; there is no self-registration.
        new("POST",   "api/auth/login",                                     Who.Anyone,       "FR-001, D-32, D-53"),
        new("GET",    "api/auth/antiforgery",                               Who.Anyone,       "FR-001, NFR-008"),
        new("POST",   "api/auth/logout",                                    Who.AllRoles,     "FR-001"),
        new("POST",   "api/auth/change-password",                           Who.AllRoles,     "FR-001, NFR-018, D-74"),
        new("GET",    "api/auth/me",                                        Who.AllRoles,     "FR-001, FR-049"),
        new("GET",    "openapi/{documentName}.json",                        Who.Anyone,       "Development only; holds no data"),

        new("GET",    "api/accounts",                                       Who.Admin,        "FR-001, NFR-018, D-32"),
        new("GET",    "api/accounts/{id}",                                  Who.Admin,        "FR-001, NFR-018, D-32"),
        new("POST",   "api/accounts",                                       Who.Admin,        "FR-001, NFR-018, D-32"),
        new("POST",   "api/accounts/{id}/reset-password",                   Who.Admin,        "FR-001, NFR-018, D-32"),
        new("POST",   "api/accounts/{id}/deactivate",                       Who.Admin,        "FR-001, NFR-018, D-32"),
        new("POST",   "api/accounts/{id}/activate",                         Who.Admin,        "FR-001, NFR-018, D-32"),

        // The published timetable: what instructors and students need to show it.
        new("GET",    "api/versions",                                       Who.AllRoles,     "FR-002, FR-003, D-51, D-77", "Q3"),
        new("GET",    "api/versions/{id:guid}",                             Who.AllRoles,     "FR-002, FR-003, D-51, D-77", "Q3"),
        new("GET",    "api/versions/{id:guid}/assignments",                 Who.AllRoles,     "FR-002, FR-003, D-51, D-57, D-77", "Q3"),
        new("GET",    "api/terms/{termId:int}/published-groups",            Who.AllRoles,     "FR-049, D-62"),
        new("GET",    "api/terms/{termId:int}/published-timetable/export.xlsx", Who.AllRoles, "FR-047, D-57, D-77, D-83"),   // ?mine=true: Instructor only
        new("GET",    "api/terms/{termId:int}/published-timetable/export.pdf",  Who.AllRoles, "FR-047, D-57, D-77, D-83"),
        new("GET",    "api/instructor-names",                               Who.AllRoles,     "FR-002, FR-003, FR-049", "Q2"),
        new("GET",    "api/terms",                                          Who.AllRoles,     "FR-002, FR-003", "Q2"),
        new("GET",    "api/time-grid",                                      Who.AllRoles,     "FR-002, FR-003", "Q2"),
        new("GET",    "api/halls",                                          Who.AllRoles,     "FR-002, FR-003, FR-049", "Q2"),
        new("GET",    "api/course-groups",                                  Who.AllRoles,     "FR-002, FR-003", "Q2"),

        // Internal figures and export.
        new("GET",    "api/versions/{id:guid}/evaluation",                  Who.AdminAndDean, "D-57"),
        new("GET",    "api/versions/{id:guid}/acceptance",                  Who.AdminAndDean, "D-57"),
        new("GET",    "api/versions/{id:guid}/export.xlsx",                 Who.AdminAndDean, "FR-047, D-57"),
        new("GET",    "api/versions/{id:guid}/export.pdf",                  Who.AdminAndDean, "FR-047, D-57, D-83"),
        new("GET",    "api/versions/{id:guid}/changes",                     Who.AdminAndDean, "D-57, D-59, D-60"),
        new("GET",    "api/versions/{id:guid}/history",                     Who.AdminAndDean, "D-51, FR-044"),
        new("GET",    "api/terms/{termId:int}/baseline",                    Who.AdminAndDean, "D-60"),

        // AI assistant: explains internal figures, so only for those who may see them.
        new("GET",    "api/assistant",                                      Who.AdminAndDean, "FR-045, D-57, D-70"),
        new("POST",   "api/assistant/messages",                             Who.AdminAndDean, "FR-045, D-57, D-70"),

        // Approval workflow.
        new("POST",   "api/versions/{id:guid}/submit",                      Who.Admin,        "D-51, FR-059"),
        new("POST",   "api/versions/{id:guid}/return",                      Who.Dean,         "D-51, FR-059"),
        new("POST",   "api/versions/{id:guid}/approve",                     Who.Dean,         "D-51, FR-059"),
        new("POST",   "api/versions/{id:guid}/publish",                     Who.Admin,        "D-51, FR-059"),

        // Editing and optimisation: the administrator prepares (D-02).
        new("POST",   "api/versions/{id:guid}/copy",                        Who.Admin,        "D-02, D-50"),
        new("PUT",    "api/versions/{versionId:guid}/assignments/{sectionId:int}",          Who.Admin, "D-02, D-50, FR-036"),
        new("POST",   "api/versions/{versionId:guid}/assignments/{sectionId:int}/validate", Who.Admin, "D-02, D-50, FR-036"),
        new("PUT",    "api/versions/{versionId:guid}/assignments/{sectionId:int}/locks",    Who.Admin, "D-02, D-50, FR-035"),
        new("GET",    "api/runs",                                           Who.Admin,        "D-60"),
        new("GET",    "api/runs/{id:guid}",                                 Who.Admin,        "D-60"),
        new("GET",    "api/runs/{id:guid}/inputs",                          Who.Admin,        "FR-046, D-60"),
        new("POST",   "api/runs",                                           Who.Admin,        "D-02, FR-060"),
        new("POST",   "api/runs/{id:guid}/cancel",                          Who.Admin,        "D-02, FR-060"),

        // Planning data: the administrator maintains it (D-02).
        new("GET",    "api/instructors",                                    Who.AdminAndDean, "D-57 (loads)", "Q1"),
        new("GET",    "api/instructors/{id:int}",                           Who.AdminAndDean, "D-57 (loads)", "Q1"),
        new("GET",    "api/instructors/{id:int}/eligibility",               Who.AdminAndDean, "FR-051", "Q1"),
        new("GET",    "api/instructors/{id:int}/removed-courses",           Who.AdminAndDean, "FR-051, D-61", "Q1"),
        new("GET",    "api/instructors/form-answers",                       Who.AdminAndDean, "D-55", "Q1"),
        new("POST",   "api/instructors",                                    Who.Admin,        "FR-051, D-21"),
        new("PUT",    "api/instructors/{id:int}",                           Who.Admin,        "FR-051, D-21"),
        new("POST",   "api/instructors/{id:int}/deactivate",                Who.Admin,        "FR-051"),
        new("PUT",    "api/instructors/{id:int}/overrides",                 Who.Admin,        "FR-051, D-21"),
        new("POST",   "api/instructors/{id:int}/aliases",                   Who.Admin,        "FR-051"),
        new("DELETE", "api/instructors/{id:int}/aliases/{alias}",           Who.Admin,        "FR-051"),
        new("POST",   "api/instructors/{id:int}/eligibility",               Who.Admin,        "FR-051, D-55"),
        new("DELETE", "api/instructors/{id:int}/eligibility",               Who.Admin,        "FR-051, D-55"),
        new("GET",    "api/instructors/{id:int}/unavailable-times",         Who.Admin,        "FR-013, HC-006, D-25"),
        new("PUT",    "api/instructors/{id:int}/unavailable-times",         Who.Admin,        "FR-013, HC-006, D-25"),

        new("GET",    "api/offerings/{termId:int}",                         Who.AdminAndDean, "FR-050", "Q1"),
        new("GET",    "api/offerings/{termId:int}/{courseGroupId:int}",     Who.AdminAndDean, "FR-050", "Q1"),
        new("GET",    "api/offerings/{termId:int}/without-instructors",     Who.AdminAndDean, "FR-050, D-61", "Q1"),
        new("POST",   "api/offerings/{termId:int}",                         Who.Admin,        "FR-050, D-11"),
        new("DELETE", "api/offerings/{termId:int}/{courseGroupId:int}",     Who.Admin,        "FR-050, D-11"),
        new("PUT",    "api/offerings/{termId:int}/{courseGroupId:int}/section-count", Who.Admin, "FR-050, D-11"),
        new("PUT",    "api/sections/{id:int}",                              Who.Admin,        "FR-050, D-20"),
        new("POST",   "api/sections/{id:int}/deactivate",                   Who.Admin,        "FR-050, D-52, D-83"),
        new("POST",   "api/sections/{id:int}/reactivate",                   Who.Admin,        "FR-050, D-52, D-83"),

        new("GET",    "api/terms/{id:int}",                                 Who.AdminAndDean, "FR-050", "Q1"),
        new("POST",   "api/terms",                                          Who.Admin,        "FR-050, D-61"),
        new("POST",   "api/terms/{id:int}/prefill-offering",                Who.Admin,        "FR-050, D-11, D-85"),
        new("GET",    "api/terms/{id:int}/other-school-courses",            Who.Admin,        "FR-050, D-85"),

        // The instructor form: deadline, own answers, and the administrator's decision on unavailable times.
        new("GET",    "api/terms/{termId:int}/preference-form",             Who.AdminAndDean | Who.Instructor, "FR-048, D-29, D-83"),
        new("PUT",    "api/terms/{termId:int}/preference-form",             Who.Admin,        "FR-048, D-29, D-83"),
        new("GET",    "api/my/preference-forms",                            Who.Instructor,   "FR-048, D-83"),
        new("GET",    "api/my/preference-forms/{termId:int}",               Who.Instructor,   "FR-048, D-83"),
        new("PUT",    "api/my/preference-forms/{termId:int}",               Who.Instructor,   "FR-048, D-83"),
        new("GET",    "api/terms/{termId:int}/preference-answers",          Who.Admin,        "FR-048, D-55, D-83"),
        new("POST",   "api/terms/{termId:int}/preference-answers/{instructorId:int}/unavailable-times/decision", Who.Admin, "FR-048, HC-006, D-25, D-83"),

        new("GET",    "api/halls/{id:int}",                                 Who.AdminAndDean, "FR-014", "Q1"),
        new("POST",   "api/halls",                                          Who.Admin,        "FR-014, D-83"),
        new("PUT",    "api/halls/{id:int}",                                 Who.Admin,        "D-02, FR-014"),
        new("POST",   "api/halls/{id:int}/aliases",                         Who.Admin,        "D-02, FR-014"),
        new("DELETE", "api/halls/{id:int}/aliases/{alias}",                 Who.Admin,        "D-02, FR-014"),
        new("GET",    "api/course-groups/{id:int}",                         Who.AdminAndDean, "FR-052", "Q1"),
        new("POST",   "api/course-groups",                                  Who.Admin,        "FR-011, FR-052, D-83"),
        new("PUT",    "api/course-groups/{id:int}",                         Who.Admin,        "D-02, FR-052"),
        new("GET",    "api/clash-groups",                                   Who.AdminAndDean, "FR-016", "Q1"),
        new("POST",   "api/clash-groups",                                   Who.Admin,        "FR-016, D-83"),
        new("PUT",    "api/clash-groups/{id:int}",                          Who.Admin,        "FR-016, D-83"),
        new("DELETE", "api/clash-groups/{id:int}",                          Who.Admin,        "FR-016, D-83"),

        // Settings: limits, time grid, study plans and program names (D-83).
        new("GET",    "api/settings/limits",                                Who.AdminAndDean, "FR-018, D-83"),
        new("PUT",    "api/settings/limits",                                Who.Admin,        "FR-018, D-20, D-21, D-83"),
        new("PUT",    "api/settings/time-slots",                            Who.Admin,        "FR-015, D-03, D-83"),
        new("POST",   "api/settings/day-patterns",                          Who.Admin,        "FR-015, D-04, D-83"),
        new("PUT",    "api/settings/day-patterns/{id:int}",                 Who.Admin,        "FR-015, D-04, D-83"),
        new("DELETE", "api/settings/day-patterns/{id:int}",                 Who.Admin,        "FR-015, D-04, D-83"),
        new("GET",    "api/settings/plans",                                 Who.AdminAndDean, "FR-016, D-83"),
        new("POST",   "api/settings/plans",                                 Who.Admin,        "FR-016, D-44, D-83"),
        new("PUT",    "api/settings/plans/{id:int}",                        Who.Admin,        "FR-016, D-44, D-83"),
        new("DELETE", "api/settings/plans/{id:int}",                        Who.Admin,        "FR-016, D-44, D-83"),
        new("GET",    "api/settings/programs",                              Who.AdminAndDean, "FR-010, D-83"),
        new("PUT",    "api/settings/programs/{program}",                    Who.Admin,        "FR-010, D-83"),

        // Excel upload and the data-quality check (D-83, contract part C).
        new("POST",   "api/imports/preview",                                Who.Admin,        "FR-020, FR-061, D-31, D-83"),
        new("POST",   "api/imports/{previewId:guid}/confirm",               Who.Admin,        "FR-020, FR-061, D-31, D-83"),
        new("GET",    "api/terms/{termId:int}/data-quality",                Who.AdminAndDean, "FR-023, RPT-012, D-83"),

        new("GET",    "api/templates",                                      Who.AdminAndDean, "FR-054", "Q1"),
        new("GET",    "api/templates/{id:int}",                             Who.AdminAndDean, "FR-054", "Q1"),
        new("POST",   "api/templates/{id:int}/copy",                        Who.Admin,        "D-02, FR-054"),
        new("PUT",    "api/templates/{id:int}/name",                        Who.Admin,        "D-02, FR-054"),
        new("DELETE", "api/templates/{id:int}",                             Who.Admin,        "D-02, FR-054"),
        new("POST",   "api/templates/{id:int}/default",                     Who.Admin,        "D-02, FR-054"),
        new("PUT",    "api/templates/{id:int}/rules",                       Who.Admin,        "D-02, FR-054"),
    ];
}
