# Benchmark Fall 2026/27: CP-SAT vs GA

All 6 runs finished (CP-SAT 3 of 3, GA 3 of 3), 2026-12-16 04:12 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 12 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A2 | Instructor double bookings | 0 | 4 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 93.1 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 |
| A4 | 'No to Saturday' breaches | < 7 | 7 | 7 (6–7) | 6.7 ± 0.6 | 1/3 | 7 (5–7) | 6.3 ± 1.2 | 1/3 |
| A5 | Sections without instructor | < 31 | 31 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A6 | Run time (s) | ≤ 600 | n/a | 598.7 (598.7–601.7) | 599.7 ± 1.7 | 2/3 | 598.0 (598.0–598.0) | 598.0 ± 0.0 | 3/3 |
|  | All of A1–A6 |  |  |  |  | **1/3** |  |  | **1/3** |
|  | Soft penalty (RPT-002) | lower is better | 25,070 | 5,110 (4,600–5,870) | 5,193 ± 639 |  | 4,620 (4,360–4,800) | 4,593 ± 221 |  |
|  | First feasible timetable (s) |  | n/a | 7.3 (7.2–10.7) | 8.4 ± 2.0 |  | 0.6 (0.4–1.0) | 0.7 ± 0.3 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 4,500 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,400 | 1,400 (1,200–1,400) | 1,333 ± 115 | 1,400 (1,000–1,400) | 1,267 ± 231 |
| SC-004 | 500 | 5,000 | 2,000 (2,000–3,000) | 2,333 ± 577 | 2,500 (2,000–2,500) | 2,333 ± 289 |
| SC-009 | 10 | 230 | 210 (200–210) | 207 ± 6 | 180 (180–180) | 180 ± 0 |
| SC-011 | 60 | 780 | 360 (300–360) | 340 ± 35 | 180 (180–240) | 200 ± 35 |
| SC-014 | 200 | 0 | 0 (0–200) | 67 ± 115 | 0 (0–200) | 67 ± 115 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 600 | 300 (0–300) | 200 ± 173 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 360 | 520 (480–680) | 560 ± 106 | 400 (360–440) | 400 ± 40 |
| SC-022 | 2000 | 12,000 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-023 | 20 | 200 | 160 (140–160) | 153 ± 12 | 140 (140–160) | 147 ± 12 |
| **Total** |  | 25,070 | 5,110 (4,600–5,870) | 5,193 ± 639 | 4,620 (4,360–4,800) | 4,593 ± 221 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 12 (HC-001 4; HC-010 4; HC-022 1; HC-023 2; HC-024 1) | 4 | 93.1 | 7 | 31 | n/a | n/a | 25,070 |  |  |  |
| CP-SAT | 1 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 601.7 | 10.7 | 5,870 | no | 2026-12-16 03:16 | CP-SAT |
| CP-SAT | 2 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.7 | 7.3 | 5,110 | yes | 2026-12-16 03:39 | CP-SAT |
| CP-SAT | 3 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 598.7 | 7.2 | 4,600 | no | 2026-12-16 04:02 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 1.0 | 4,620 | yes | 2026-12-16 03:26 | GA (generations 20773, evaluations 6572308, seed 1) |
| GA | 2 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 598.0 | 0.6 | 4,360 | no | 2026-12-16 03:49 | GA (generations 21045, evaluations 6658260, seed 2) |
| GA | 3 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 598.0 | 0.4 | 4,800 | no | 2026-12-16 04:12 | GA (generations 21291, evaluations 6736116, seed 3) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 3: seed 3, soft penalty 4,600; unassigned sections: none
- GA, best of 3: seed 2, soft penalty 4,360; unassigned sections: none

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2026/27 |
| Template | Benchmark: Saturday 200 |
| Sections | 149 |
| Snapshot fingerprint (data, template weights, manual draft) | 8b4bc5041a4ff9f1 |
| Seeds CP-SAT | 3: 3, 1, 2 |
| Seeds GA | 3: 3, 1, 2 |
| Limit CP-SAT | 600 s per run |
| Limit GA | 600 s per run |
| Workers | 8 |
| Git commit | ac18abf308da |
| Solver build fingerprint | 12fca166 |
| CP-SAT | Google.OrTools 9.15.6755+551ad10d94835c99e5e1e684500d3db398c0e345 |
| GA parameters | GeneticParameters { Population = 120, CrossoverRate = 0.8, Tournament = 3, ElitePart = 0.04, StagnationGenerations = 150, LocalSearchTries = 200, LocalSearchBatch = 8, MutationMoves = 3 } |
| Start | no hint: neither solver gets the manual draft |
| Other data | 37 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
