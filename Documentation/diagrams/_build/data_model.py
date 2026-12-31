"""The data model pictures. Columns, types and keys come from the EF Core snapshot; only the places are set here."""
from draw import Flow
from model import Er, Model


def diagrams(snapshot):
    m = Model(snapshot)
    out = [overview()]
    out.append(Er(m, "data-1-courses-halls", "Courses, plans, clash groups and halls", 850, 495, {
        "course_codes": (10, 15, 225), "plan_courses": (10, 150, 225), "clash_groups": (10, 360, 225),
        "course_groups": (313, 15, 225), "clash_group_course": (313, 360, 225),
        "course_group_fixed_hall": (615, 15, 225), "halls": (615, 150, 225), "hall_aliases": (615, 360, 225),
    }, {
        ("course_codes", "course_group_id"): dict(sa="r", sb="l"),
        ("plan_courses", "course_group_id"): dict(sa="r", sb="l"),
        ("course_group_fixed_hall", "course_group_id"): dict(sa="l", sb="r"),
        ("course_group_fixed_hall", "fixed_halls_id"): dict(sa="b", sb="t"),
        ("hall_aliases", "hall_id"): dict(sa="t", sb="b"),
        ("clash_group_course", "courses_id"): dict(sa="t", sb="b"),
        ("clash_group_course", "clash_group_id"): dict(sa="l", sb="r"),
    }))
    out.append(Er(m, "data-2-instructors", "Instructors, preferences and eligibility", 880, 480, {
        "instructor_preferences": (10, 15, 250), "instructor_unavailabilities": (10, 270, 250),
        "instructors": (315, 15, 250), "instructor_aliases": (315, 270, 250), "rank_limits": (315, 380, 250),
        "eligibilities": (620, 15, 250), "eligibility_choices": (620, 185, 250),
    }, {
        ("instructor_preferences", "instructor_id"): dict(sa="r", sb="l"),
        ("instructor_unavailabilities", "instructor_id"): dict(sa="r", sb="l", oa=.3, ob=.93),
        ("instructor_aliases", "instructor_id"): dict(sa="t", sb="b"),
        ("eligibilities", "instructor_id"): dict(sa="l", sb="r"),
        ("eligibility_choices", "instructor_id"): dict(sa="l", sb="r", oa=.5, ob=.93),
    }))
    out.append(Er(m, "data-3-terms-offering", "Terms, offering, sections and time", 850, 350, {
        "terms": (10, 15, 225), "time_slots": (10, 200, 225),
        "offerings": (313, 15, 225), "day_patterns": (313, 200, 225),
        "sections": (615, 15, 225), "placeholder_events": (615, 200, 225),
    }, {
        ("offerings", "term_id"): dict(sa="l", sb="r"),
        ("sections", "offering_id"): dict(sa="l", sb="r"),
        ("placeholder_events", "section_id"): dict(sa="t", sb="b"),
        ("placeholder_events", "day_pattern_id"): dict(sa="l", sb="r"),
    }))
    out.append(Er(m, "data-4-versions-runs", "Timetable versions, runs and constraint templates", 880, 490, {
        "assignments": (10, 15, 240), "version_status_changes": (10, 295, 240),
        "timetable_versions": (305, 15, 250), "constraint_templates": (305, 232, 250), "rule_settings": (305, 354, 250),
        "runs": (620, 15, 250),
    }, {
        ("assignments", "version_id"): dict(sa="r", sb="l", oa=.3),
        ("version_status_changes", "version_id"): dict(sa="r", sb="l", oa=.3, ob=.9),
        ("timetable_versions", "run_id"): dict(sa="r", sb="l", oa=.25),
        ("runs", "base_version_id"): dict(sa="l", sb="r", oa=.29),
        ("timetable_versions", "copied_from_version_id"): dict(pts=[(365, 191), (365, 216), (470, 216), (470, 191)]),
        ("runs", "template_id"): dict(sa="l", sb="r"),
        ("rule_settings", "template_id"): dict(sa="t", sb="b"),
    }))
    out.append(Er(m, "data-5-accounts", "Local accounts and roles (ASP.NET Core Identity)", 880, 420, {
        "user_claims": (10, 15, 240), "user_logins": (10, 150, 240), "user_tokens": (10, 285, 240),
        "users": (305, 15, 260), "user_roles": (625, 15, 245), "roles": (625, 130, 245), "role_claims": (625, 285, 245),
    }, {
        ("user_claims", "user_id"): dict(sa="r", sb="l"),
        ("user_logins", "user_id"): dict(sa="r", sb="l"),
        ("user_tokens", "user_id"): dict(sa="r", sb="l"),
        ("user_roles", "user_id"): dict(sa="l", sb="r"),
        ("user_roles", "role_id"): dict(sa="b", sb="t"),
        ("role_claims", "role_id"): dict(sa="t", sb="b"),
    }))
    out.append(Er(m, "data-6-removed-items", "Import items removed by the administrator", 560, 260, {
        "removed_import_items": (10, 15, 260), "course_groups": (325, 15, 225),
    }, {("removed_import_items", "course_group_id"): dict(sa="r", sb="l")}))
    shown = {t for d in out[1:] for t in d.full}
    assert shown == set(m.tables), f"tables without a picture: {set(m.tables) - shown}"
    return out


def overview():
    f = Flow("data-overview", "The main tables and how they are connected", 860, 480, direction="BT")

    def n(id, x, y, t, fill="blue"):
        f.node(id, x, y, 220, 64, f"{id}\n{t}", fill)
    n("terms", 20, 20, "one semester, e.g. Fall 2026/27", "green")
    n("offerings", 320, 20, "a course taught in a term", "green")
    n("course_groups", 620, 20, "a course with all its codes", "green")
    n("eligibilities", 20, 150, "who may teach what")
    n("sections", 320, 150, "the items to schedule", "green")
    n("instructors", 20, 270, "name, rank, limits")
    n("assignments", 320, 270, "time, hall, instructor, locks", "amber")
    n("halls", 620, 270, "capacity, computers")
    n("users", 20, 400, "local accounts with a role", "grey")
    n("timetable_versions", 320, 400, "a saved timetable with a status", "amber")
    n("runs", 620, 400, "one solver run, its settings", "amber")
    f.edge("offerings", "terms", sa="l", sb="r").edge("offerings", "course_groups", sa="r", sb="l")
    f.edge("sections", "offerings", sa="t", sb="b")
    f.edge("eligibilities", "course_groups", pts=[(130, 150), (130, 117), (730, 117), (730, 84)])
    f.edge("eligibilities", "instructors")
    f.edge("assignments", "sections", sa="t", sb="b").edge("assignments", "instructors", sa="l", sb="r")
    f.edge("assignments", "halls", sa="r", sb="l").edge("assignments", "timetable_versions")
    f.edge("users", "instructors", sa="t", sb="b")
    f.edge("timetable_versions", "runs", sa="r", sb="l")
    return f
