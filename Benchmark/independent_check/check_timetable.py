"""Independent check of an exported timetable (supporting check B3, D-67, spec 19.1).

It shares no code with the system: it reads the Excel export as a person would (sheets Sections and Main), takes the rules'
data from Benchmark/Fall2026-27_Benchmark_Input.xlsx, counts the violations itself, and only then compares its counts with
the evaluator's own numbers on sheet Evaluation.

    python Benchmark/independent_check/check_timetable.py "<export>.xlsx"
    python Benchmark/independent_check/check_timetable.py --manual-draft     (the manual timetable of the input workbook)

Exit code: 0 = agrees with the evaluator, 1 = something differs or the file can't be read completely.
Violations alone are not an error: the manual draft has them, and the check must find the same ones.
"""
import argparse
import sys
from collections import Counter, defaultdict
from dataclasses import dataclass, replace
from itertools import combinations
from pathlib import Path

import openpyxl

INPUT = Path(__file__).resolve().parent.parent / "Fall2026-27_Benchmark_Input.xlsx"
NO_HALL, UNASSIGNED, OTHER_SCHOOL = "No hall", "(unassigned)", "(other school)"

# What is counted here. Rules that need data outside the file are named in NOT_CHECKED, never reported as 0.
RULES = {
    "HC-001": "Instructor in two places at once",
    "HC-002": "Two sections in one hall at once",
    "HC-004": "Section larger than its hall",
    "HC-008": "Section missing, extra or more than once",
    "HC-009": "Instructor not eligible for the course",
    "HC-010": "Instructor above the rank limits",
    "HC-012": "Day pair not allowed",
    "HC-013": "Wrong meeting length or outside the six slots",
    "HC-021": "FoC outside IJC-01/IJC-02",
    "HC-022": "IoT outside S-212/S-214",
    "HC-023": "Course needs computers, hall has none",
    "HC-024": "Student group without a clash-free choice",
    "HC-028": "Section that needs a hall has none",
}
NOT_CHECKED = {
    "HC-006": "approved unavailable times are not in the file",
    "HC-011": "real student numbers are not known; sections count as full (22 or 24)",
    "HC-014": "needs the version the run started from",
    "HC-027, HC-029": "no Bootcamp or other-school course in this term; the script stops if it finds one",
}


class CheckError(Exception):
    """The file can't be checked completely. Better no answer than a wrong one."""


@dataclass(frozen=True)
class Row:
    course: str
    number: int
    days: str        # "SUN/WED"
    start: int       # 1-6
    length: int
    hall: str | None
    teacher: str | None

    @property
    def name(self):
        return f"{self.course} {self.number}"

    @property
    def times(self):
        """Every (day, slot) the section occupies."""
        return frozenset((d, s) for d in self.days.split("/") for s in range(self.start, self.start + self.length))


def table(ws, first_header):
    """The rows under the header line whose first cell is first_header, as dictionaries."""
    rows = ws.iter_rows(values_only=True)
    for cells in rows:
        if cells and cells[0] == first_header:
            header = [str(c) for c in cells if c is not None]
            break
    else:
        raise CheckError(f"Sheet {ws.title}: no header '{first_header}'")
    return [dict(zip(header, r)) for r in rows if r and r[0] is not None]


def words(text):
    return [] if text in (None, "") else [w.strip() for w in str(text).split(",") if w.strip()]


class Data:
    """The rules' data, from the benchmark input workbook."""

    def __init__(self, path):
        wb = openpyxl.load_workbook(path, data_only=True)
        self.halls = {r["Hall"]: r for r in table(wb["Halls"], "Hall")}
        grid = table(wb["TimeGrid"], "Type")
        self.slots = {r["Value"]: int(r["No."]) for r in grid if r["Type"] == "Slot"}
        self.patterns = {r["Value"] for r in grid if r["Type"] == "Day pair"}
        self.courses = {r["Workbook label"]: r for r in table(wb["CourseGroups"], "Group ID")}
        self.label = {r["Group ID"]: r["Workbook label"] for r in self.courses.values()}
        self.offered = {r["Label"]: int(r["Sections"]) for r in table(wb["Offering"], "Group ID")}
        self.groups = {}
        ws = wb["ClashGroups"]
        for r in table(ws, ws.cell(1, 1).value):
            self.groups[r[ws.cell(1, 1).value]] = [self.label[g] for g in words(r["Group IDs"])]
        self.teachers = {r["Name"]: r for r in table(wb["Instructors"], "Instructor ID")}
        self.preferences = {r["Name"]: r for r in table(wb["Preferences"], "Instructor ID")}
        self.eligible = {r["Name"]: set(words(r["Eligible (union, D-23)"])) for r in table(wb["Eligibility"], "Instructor ID")}
        self.manual = table(wb["ManualTimetable"], "Day pair")


def read_time(text, slots):
    """'08:30-11:30' -> (1, 2): first slot and number of slots."""
    begin, end = str(text).split("-")
    first = [n for t, n in slots.items() if t.startswith(begin)]
    last = [n for t, n in slots.items() if t.endswith(end)]
    if len(first) != 1 or len(last) != 1 or last[0] < first[0]:
        raise CheckError(f"Time not understood: {text}")
    return first[0], last[0] - first[0] + 1


def read_export(wb, data):
    rows = []
    for r in table(wb["Sections"], "Course"):
        if r["Instructor"] == OTHER_SCHOOL or ", " in str(r["Time"]):
            raise CheckError(f"{r['Course']} {r['Section']}: other-school courses and Bootcamp are not covered by this script")
        start, length = read_time(r["Time"], data.slots)
        if start != int(r["Slot"]):
            raise CheckError(f"{r['Course']} {r['Section']}: slot {r['Slot']} and time {r['Time']} disagree")
        rows.append(Row(r["Course"], int(r["Section"]), r["Days"], start, length,
                        None if r["Hall"] == NO_HALL else r["Hall"],
                        None if r["Instructor"] == UNASSIGNED else r["Instructor"]))
    return rows


def read_hall_view(ws, data):
    """Sheet Main: every filled cell as (section, days, hall, slot, instructor)."""
    cells, days, columns = [], None, {}
    for line in ws.iter_rows(values_only=True):
        if line[0] == "Days":
            columns = {i: data.slots[v] for i, v in enumerate(line) if v in data.slots}
            days = None
            continue
        if line[0]:
            days = line[0] if line[0] in data.patterns else None
        if days is None or not line[1]:
            continue
        hall = None if line[1] == NO_HALL else line[1]
        cells += [(line[i], days, hall, slot, line[i + 1] or None) for i, slot in columns.items() if line[i]]
    return cells


def compare_sheets(rows, cells):
    """The hall view and the section list must tell the same story."""
    expected = Counter((r.name, r.days, r.hall, s, r.teacher) for r in rows for s in range(r.start, r.start + r.length))
    shown = Counter(cells)
    out = [f"Only in sheet Sections: {c}" for c in (expected - shown)]
    return out + [f"Only in sheet Main: {c}" for c in (shown - expected)]


def read_evaluation(ws):
    """The evaluator's own numbers: violations per hard rule, units per soft goal, and the summary."""
    hard, units, summary, part = {}, {}, {}, None
    parts = {"Summary", "Hard violations by rule", "Hard violations", "Soft scores", "Soft violations", "Unassigned sections"}
    for line in ws.iter_rows(values_only=True):
        a, b = line[0], line[1] if len(line) > 1 else None
        c = line[2] if len(line) > 2 else None
        # In the summary, "Hard violations" and "Unassigned sections" are rows with a value, not titles.
        if a in parts and b is None:
            part = a
        elif part == "Summary" and a and b is not None:
            summary[a] = b
        elif part == "Hard violations by rule" and str(a).startswith("HC-"):
            hard[a] = int(b)
        elif part == "Soft scores" and str(a).startswith("SC-"):
            units[a] = int(c)
    if "Hard violations" not in summary:
        raise CheckError("Sheet Evaluation has no summary")
    if sum(hard.values()) != int(summary["Hard violations"]):
        raise CheckError("Sheet Evaluation: the counts per rule don't add up to the total")
    return hard, units, summary


def read_manual(data):
    """The manual draft as it stands in the input workbook."""
    rows = []
    for r in data.manual:
        rows.append(Row(data.label[r["Group ID"]], int(r["Section"]), r["Day pair"], data.slots[r["Slot"]], int(r["Slots"]),
                        r["Hall"], r["Instructor (canonical)"] or None))
    return rows


def clash_free_choice(options):
    """Can one section per course be chosen without an overlap? Keeps every reachable set of occupied times."""
    reachable = {frozenset()}
    for sections in options:
        reachable = {used | s.times for used in reachable for s in sections if not used & s.times}
        if not reachable:
            return False
    return True


def online_in_hall(rows, data):
    """Online sections that stand in a hall. A note, not a violation (D-68): the hall is ignored, so it is wasted space."""
    return [r for r in rows if r.hall is not None and r.course in data.courses and data.courses[r.course]["Online"] == "Yes"]


def check(rows, data, numbers_known=True):
    """Counts every rule on its own. Returns {rule: [what was found]}."""
    found = {rule: [] for rule in RULES}
    for r in rows:
        if r.course not in data.courses:
            raise CheckError(f"{r.name}: course not in the input workbook")
        if r.hall is not None and r.hall not in data.halls:
            raise CheckError(f"{r.name}: hall {r.hall} not in the input workbook")
        if r.teacher is not None and r.teacher not in data.teachers:
            raise CheckError(f"{r.name}: instructor {r.teacher} not in the input workbook")

    ignored = set(online_in_hall(rows, data))
    rows = [replace(r, hall=None) if r in ignored else r for r in rows]

    def clashes(key):
        together = defaultdict(list)
        for r in rows:
            if key(r) is not None:
                together[key(r)].append(r)
        for who, theirs in together.items():
            for a, b in combinations(theirs, 2):
                if a.times & b.times:
                    yield f"{who}: {a.name} and {b.name}"

    found["HC-001"] = list(clashes(lambda r: r.teacher))
    found["HC-002"] = list(clashes(lambda r: r.hall))

    # HC-008. The draft uses a few section numbers twice (CF-015); the import renumbers them, so only amounts are compared.
    amount = Counter(r.course for r in rows)
    for course in sorted(set(amount) | set(data.offered)):
        if amount[course] != data.offered.get(course, 0):
            found["HC-008"].append(f"{course}: {amount[course]} sections, offered {data.offered.get(course, 0)}")
    if numbers_known:
        found["HC-008"] += [f"{name} appears {n} times" for name, n in Counter(r.name for r in rows).items() if n > 1]

    for r in rows:
        course = data.courses[r.course]
        online = course["Online"] == "Yes"
        if r.days not in data.patterns:
            found["HC-012"].append(f"{r.name}: {r.days}")
        if r.length != int(course["Meeting length (slots)"]) or r.start + r.length - 1 > len(data.slots):
            found["HC-013"].append(f"{r.name}: {r.length} slot(s) from slot {r.start}")
        if r.hall is None and not online:
            found["HC-028"].append(r.name)
        if r.teacher and r.course not in data.eligible.get(r.teacher, set()):
            found["HC-009"].append(f"{r.teacher}: {r.name}")
        if r.hall is None:
            continue
        hall = data.halls[r.hall]
        if int(course["Section limit"]) > int(hall["Capacity"]):
            found["HC-004"].append(f"{r.name} in {r.hall}")
        fixed = words(course["Fixed halls"])
        if fixed and r.hall not in fixed:
            found["HC-022" if r.course == "IoT" else "HC-021"].append(f"{r.name} in {r.hall}")
        if course["Needs computers (default)"] == "Yes" and hall["Computers"] != "Yes":
            found["HC-023"].append(f"{r.name} in {r.hall}")

    for name, teacher in data.teachers.items():
        theirs = [r for r in rows if r.teacher == name]
        sections, subjects = len(theirs), len({r.course for r in theirs})
        if sections > int(teacher["Max sections"]) or subjects > int(teacher["Max subjects"]):
            found["HC-010"].append(f"{name}: {sections} sections (max {teacher['Max sections']}), "
                                   f"{subjects} subjects (max {teacher['Max subjects']})")

    for group, courses in data.groups.items():
        options = sorted(([r for r in rows if r.course == c] for c in courses), key=len)
        if not clash_free_choice([o for o in options if o]):
            found["HC-024"].append(group)
    return found


def preference_measures(rows, data):
    """A3: sections in a preferred slot, out of those whose instructor stated slots. A4: 'No to Saturday' breaches."""
    counted, good, saturday = 0, 0, []
    for r in rows:
        answer = data.preferences.get(r.teacher)
        if answer is None:
            continue
        preferred = {data.slots[s] for s in words(answer["Preferred slots"])}
        if preferred:
            counted += 1
            good += all(s in preferred for s in range(r.start, r.start + r.length))
        if answer["OK with Saturday"] == "No" and "SAT" in r.days.split("/"):
            saturday.append(f"{r.teacher}: {r.name}")
    return counted, good, saturday


def report(rows, data, evaluation=None, sheet_differences=(), numbers_known=True, details=True):
    """Prints the result; returns True when nothing differs."""
    found = check(rows, data, numbers_known)
    counted, good, saturday = preference_measures(rows, data)
    empty = [r.name for r in rows if r.teacher is None]
    hard, units, summary = evaluation or ({}, {}, {})
    differences = list(sheet_differences)

    def line(what, text, mine, theirs):
        same = "" if theirs is None else "same" if mine == theirs else "DIFFERENT"
        if same == "DIFFERENT":
            differences.append(f"{what}: this script {mine}, evaluator {theirs}")
        print(f"{what:<8}{text:<56}{mine:>8}{'-' if theirs is None else theirs:>11}  {same}")

    print(f"{'Rule':<8}{'What':<56}{'Script':>8}{'Evaluator':>11}")
    for rule, text in RULES.items():
        line(rule, text, len(found[rule]), hard.get(rule, 0) if evaluation else None)
    line("A1", "All hard violations above", sum(map(len, found.values())), int(summary["Hard violations"]) if evaluation else None)
    line("A2", "Instructor double bookings", len(found["HC-001"]), hard.get("HC-001", 0) if evaluation else None)
    line("A3", f"Sections outside a preferred slot (of {counted})", counted - good, units.get("SC-001"))
    line("A4", "'No to Saturday' breaches", len(saturday), units.get("SC-002"))
    line("A5", "Sections without an instructor", len(empty), int(summary["Unassigned sections"]) if evaluation else None)
    print(f"\nSections: {len(rows)}. A3 = {good}/{counted}" + (f" = {100 * good / counted:.1f} %" if counted else ""))

    if details:
        for rule, items in {**found, "A4": saturday}.items():
            for item in items:
                print(f"  {rule}  {item}")
    wasted = online_in_hall(rows, data)
    if wasted:
        print(f"\nNote, not a violation (D-68): {len(wasted)} online sections stand in a hall: {', '.join(r.name for r in wasted)}")
    print("\nNot checked here:")
    for rule, why in NOT_CHECKED.items():
        print(f"  {rule}: {why}")
    if evaluation:
        print("\nAGREES with the evaluator." if not differences else "\nDIFFERENCES:")
    elif differences:
        print("\nDIFFERENCES:")
    for d in differences:
        print(f"  {d}")
    return not differences


def main(argv=None):
    parser = argparse.ArgumentParser(description="Independent check of an exported timetable (B3, D-67)")
    parser.add_argument("export", nargs="?", help="the Excel file exported by the system")
    parser.add_argument("--manual-draft", action="store_true", help="check the manual timetable of the input workbook instead")
    parser.add_argument("--input", default=INPUT, help="the benchmark input workbook")
    args = parser.parse_args(argv)
    if bool(args.export) == args.manual_draft:
        parser.error("give one exported file, or --manual-draft")
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        data = Data(args.input)
        if args.manual_draft:
            print("Manual draft, as it stands in the benchmark input workbook\n")
            return 0 if report(read_manual(data), data, numbers_known=False) else 1
        wb = openpyxl.load_workbook(args.export, data_only=True)
        rows = read_export(wb, data)
        print(f"{Path(args.export).name}\n")
        return 0 if report(rows, data, read_evaluation(wb["Evaluation"]), compare_sheets(rows, read_hall_view(wb["Main"], data))) else 1
    except (CheckError, KeyError) as e:
        print(f"STOPPED, nothing is confirmed: {e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
