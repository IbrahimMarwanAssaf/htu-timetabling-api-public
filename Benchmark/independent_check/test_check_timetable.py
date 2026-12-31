"""Tests of the independent check (B3, D-67): python -m unittest discover -s Benchmark/independent_check

The exported files here are made by the test in the layout of TimetableWorkbook.cs, in a temporary folder. Each planted
mistake must be found, and a wrong number on sheet Evaluation must be noticed.
"""
import contextlib
import io
import tempfile
import unittest
from collections import Counter
from dataclasses import replace
from pathlib import Path

import openpyxl

import check_timetable as ct

DATA = ct.Data(ct.INPUT)
# The evaluator's numbers for the manual draft (DEVELOPMENT_LOG; Benchmark/Results, row "Manual draft").
MANUAL_HARD = {"HC-001": 4, "HC-010": 4, "HC-022": 1, "HC-023": 2, "HC-024": 1}


def manual_rows():
    """The manual draft with the repeated section numbers renumbered, as the import does."""
    seen, rows = Counter(), []
    for r in ct.read_manual(DATA):
        seen[r.course] += 1
        rows.append(replace(r, number=seen[r.course]))
    return rows


def write_export(path, rows, hard=MANUAL_HARD, sc001=8, sc002=7, main_rows=None):
    """An export in the system's layout. main_rows: what sheet Main shows, when it should differ."""
    times = {n: t for t, n in DATA.slots.items()}
    wb = openpyxl.Workbook()
    ws = wb.active
    ws.title = "Main"
    for days in sorted(DATA.patterns):
        ws.append(["Days", "HALL"] + [x for n in range(1, 7) for x in (times[n], "Instructor")])
        first = True
        for hall in [*DATA.halls, None]:
            line = [days if first else None, hall or ct.NO_HALL] + [None] * 12
            first = False
            extra = []
            for r in main_rows or rows:
                if r.days == days and r.hall == hall:
                    cells = [None] * 14
                    cells[1] = hall or ct.NO_HALL
                    target = line if all(line[2 * s] is None for s in range(r.start, r.start + r.length)) else cells
                    for s in range(r.start, r.start + r.length):
                        target[2 * s], target[2 * s + 1] = r.name, r.teacher
                    if target is cells:
                        extra.append(cells)
            ws.append(line)
            for cells in extra:
                ws.append(cells)
        ws.append([])
        ws.append([])
    ws.append(["Term: Fall 2026/27"])

    ws = wb.create_sheet("Sections")
    for line in (["Sections"], ["Term: Fall 2026/27"], []):
        ws.append(line)
    ws.append(["Course", "Title", "Codes", "Section", "Days", "Slot", "Time", "Hall", "Instructor", "Rank",
               "Lock time", "Lock hall", "Lock instructor", "Source cell"])
    for r in rows:
        time = times[r.start].split("-")[0] + "-" + times[r.start + r.length - 1].split("-")[1]
        ws.append([r.course, "", "", r.number, r.days, r.start, time, r.hall or ct.NO_HALL, r.teacher or ct.UNASSIGNED,
                   "", "No", "No", "No", ""])

    ws = wb.create_sheet("Evaluation")
    total, empty = sum(hard.values()), sum(r.teacher is None for r in rows)
    for line in (["Evaluation (shared evaluator)"], [], ["Summary"], ["Template", "T"], ["Feasible", "No"],
                 ["Hard violations", total], ["Soft penalty", 1], ["Unassigned sections", empty], [],
                 ["Hard violations by rule"], ["Rule", "Violations"], *map(list, hard.items()), [],
                 ["Hard violations"], ["Rule", "Message", "Sections", "Instructor", "Hall", "Units"],
                 ["HC-001", "a message", "", "", "", 1], [],
                 ["Soft scores"], ["Goal", "Weight", "Units", "Penalty"],
                 ["SC-001", 1000, sc001, 1], ["SC-002", 200, sc002, 1], ["Total", "", "", 1], [],
                 ["Soft violations"], ["Rule", "Message", "Sections", "Instructor", "Hall", "Units"],
                 ["SC-001", "a message", "", "", "", 99]):
        ws.append(line)
    wb.save(path)


class IndependentCheck(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = str(Path(folder.name) / "export.xlsx")

    def run_on_export(self, *args, **kwargs):
        write_export(self.path, *args, **kwargs)
        out, err = io.StringIO(), io.StringIO()
        out.reconfigure = lambda **_: None
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = ct.main([self.path])
        return code, out.getvalue() + err.getvalue()

    def counts(self, rows):
        return {rule: len(items) for rule, items in ct.check(rows, DATA).items() if items}

    def test_manual_draft_gives_the_evaluators_numbers(self):
        rows = manual_rows()
        self.assertEqual(MANUAL_HARD, self.counts(rows))
        counted, good, saturday = ct.preference_measures(rows, DATA)
        self.assertEqual((116, 108, 7, 31), (counted, good, len(saturday), sum(r.teacher is None for r in rows)))

    def test_a_correct_export_agrees(self):
        code, text = self.run_on_export(manual_rows())
        self.assertEqual(0, code, text)
        self.assertIn("AGREES", text)

    def test_a_wrong_evaluator_number_is_noticed(self):
        for change in ({"hard": {**MANUAL_HARD, "HC-001": 3}}, {"hard": {**MANUAL_HARD, "HC-004": 1}}, {"sc001": 7}, {"sc002": 0}):
            with self.subTest(change):
                code, text = self.run_on_export(manual_rows(), **change)
                self.assertEqual(1, code)
                self.assertIn("DIFFERENT", text)

    def test_hall_view_that_differs_from_the_section_list_is_noticed(self):
        rows = manual_rows()
        moved = [replace(rows[0], teacher="Somebody else"), *rows[1:]]
        code, text = self.run_on_export(rows, main_rows=moved)
        self.assertEqual(1, code)
        self.assertIn("Only in sheet Main", text)

    def test_every_planted_mistake_is_found(self):
        rows = manual_rows()

        def first(test):
            return next(i for i, r in enumerate(rows) if test(r))

        def count(changed, rule):
            return len(ct.check(changed, DATA)[rule])

        def change(i, **values):
            return [*rows[:i], replace(rows[i], **values), *rows[i + 1:]]

        normal = first(lambda r: r.hall and r.teacher and r.length == 1)
        other = first(lambda r: r.hall and r.hall != rows[normal].hall and r.length == 1)
        foc = first(lambda r: r.course == "FoC")
        stranger = next(t for t in DATA.teachers if rows[normal].course not in DATA.eligible.get(t, set()))
        mistakes = {
            "HC-002": change(other, hall=rows[normal].hall, days=rows[normal].days, start=rows[normal].start),
            "HC-008": rows[1:],
            "HC-009": change(normal, teacher=stranger),
            "HC-012": change(normal, days="SUN/TUE"),
            "HC-013": change(normal, length=2, start=1),
            "HC-021": change(foc, hall="N-001"),
            "HC-023": change(foc, hall="N-001"),
            "HC-028": change(normal, hall=None),
        }
        for rule, changed in mistakes.items():
            with self.subTest(rule):
                self.assertEqual(count(rows, rule) + 1, count(changed, rule))

        with self.subTest("HC-008, section twice"):
            self.assertGreater(count([*rows, rows[0]], "HC-008"), 0)
        with self.subTest("HC-004, hall too small"):
            small = {**DATA.halls[rows[normal].hall], "Capacity": 5}
            saved, DATA.halls = DATA.halls, {**DATA.halls, rows[normal].hall: small}
            try:
                self.assertGreater(count(rows, "HC-004"), 0)
            finally:
                DATA.halls = saved

    def test_the_hall_of_an_online_section_is_a_note_only(self):
        """The manual draft puts all 10 CRP sections in halls (D-68); they neither count nor clash."""
        rows = manual_rows()
        self.assertEqual({"CRP"}, {r.course for r in ct.online_in_hall(rows, DATA)})
        self.assertEqual(10, len(ct.online_in_hall(rows, DATA)))
        online = next(r for r in rows if r.course == "CRP")
        same_place = replace(next(r for r in rows if r.course == "SDLC"), hall=online.hall, days=online.days, start=online.start)
        self.assertEqual([], ct.check([online, same_place], DATA)["HC-002"])
        code, text = self.run_on_export(rows)
        self.assertEqual(0, code, text)
        self.assertIn("10 online sections stand in a hall", text)

    def test_a_three_hour_block_clashes_in_its_second_slot(self):
        a = ct.Row("Game Design", 1, "SUN/WED", 1, 2, "S-207", None)
        b = ct.Row("SDLC", 1, "SUN/WED", 2, 1, "S-207", None)
        self.assertEqual(1, len(ct.check([a, b], DATA)["HC-002"]))
        self.assertEqual(0, len(ct.check([a, replace(b, start=3)], DATA)["HC-002"]))

    def test_student_groups_need_one_choice_without_overlap(self):
        def row(course, number, start):
            return ct.Row(course, number, "SUN/WED", start, 1, None, None)
        self.assertFalse(ct.clash_free_choice([[row("A", 1, 1)], [row("B", 1, 1)]]))
        self.assertTrue(ct.clash_free_choice([[row("A", 1, 1)], [row("B", 1, 1), row("B", 2, 2)]]))
        # Each pair fits, all three together do not.
        self.assertFalse(ct.clash_free_choice([[row(c, 1, 1), row(c, 2, 2)] for c in "ABC"]))

    def test_unknown_names_and_other_schools_stop_the_check(self):
        rows = manual_rows()
        for changed in ([replace(rows[0], hall="X-999"), *rows[1:]], [replace(rows[0], teacher=ct.OTHER_SCHOOL), *rows[1:]]):
            code, text = self.run_on_export(changed)
            self.assertEqual(1, code)
            self.assertIn("nothing is confirmed", text)


if __name__ == "__main__":
    unittest.main()
