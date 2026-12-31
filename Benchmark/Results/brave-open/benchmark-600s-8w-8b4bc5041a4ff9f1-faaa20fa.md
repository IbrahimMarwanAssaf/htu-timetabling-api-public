# Benchmark Fall 2026/27: CP-SAT

All 5 runs finished (CP-SAT 5 of 5), 2026-12-16 13:36 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed |
| --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 12 | 0 (0–0) | 0.0 ± 0.0 | 5/5 |
| A2 | Instructor double bookings | 0 | 4 | 0 (0–0) | 0.0 ± 0.0 | 5/5 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 93.1 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 5/5 |
| A4 | 'No to Saturday' breaches | < 7 | 7 | 6 (5–6) | 5.6 ± 0.5 | 5/5 |
| A5 | Sections without instructor | < 31 | 31 | 0 (0–0) | 0.0 ± 0.0 | 5/5 |
| A6 | Run time (s) | ≤ 600 | n/a | 594.8 (594.7–598.0) | 596.0 ± 1.7 | 5/5 |
|  | All of A1–A6 |  |  |  |  | **5/5** |
|  | Soft penalty (RPT-002) | lower is better | 25,070 | 4,820 (4,460–6,710) | 5,154 ± 936 |  |
|  | First feasible timetable (s) |  | n/a | 8.2 (7.3–10.3) | 8.7 ± 1.4 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD |
| --- | --- | --- | --- | --- |
| SC-001 | 1000 | 4,500 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,400 | 1,200 (1,000–1,200) | 1,120 ± 110 |
| SC-004 | 500 | 5,000 | 2,500 (2,000–4,000) | 2,700 ± 837 |
| SC-009 | 10 | 230 | 190 (180–210) | 190 ± 12 |
| SC-011 | 60 | 780 | 360 (240–360) | 336 ± 54 |
| SC-014 | 200 | 0 | 0 (0–400) | 120 ± 179 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 600 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 360 | 560 (400–600) | 536 ± 78 |
| SC-022 | 2000 | 12,000 | 0 (0–0) | 0.0 ± 0.0 |
| SC-023 | 20 | 200 | 160 (140–160) | 152 ± 11 |
| **Total** |  | 25,070 | 4,820 (4,460–6,710) | 5,154 ± 936 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 12 (HC-001 4; HC-010 4; HC-022 1; HC-023 2; HC-024 1) | 4 | 93.1 | 7 | 31 | n/a | n/a | 25,070 |  |  |  |
| CP-SAT | 1 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 10.3 | 4,820 | yes | 2026-12-16 12:36 | CP-SAT |
| CP-SAT | 2 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 594.8 | 7.3 | 4,460 | yes | 2026-12-16 12:51 | CP-SAT |
| CP-SAT | 3 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 597.6 | 10.2 | 5,310 | yes | 2026-12-16 13:06 | CP-SAT |
| CP-SAT | 4 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 594.7 | 7.6 | 4,470 | yes | 2026-12-16 13:21 | CP-SAT |
| CP-SAT | 5 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 594.8 | 8.2 | 6,710 | yes | 2026-12-16 13:36 | CP-SAT |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 5: seed 2, soft penalty 4,460; unassigned sections: none

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2026/27 |
| Template | Benchmark: Saturday 200 |
| Sections | 149 |
| Snapshot fingerprint (data, template weights, manual draft) | 8b4bc5041a4ff9f1 |
| Seeds CP-SAT | 5: 1, 2, 3, 4, 5 |
| Limit CP-SAT | 600 s per run |
| Workers | 8 |
| Git commit | 6316c7e9d255 |
| Solver build fingerprint | faaa20fa |
| CP-SAT | Google.OrTools 9.15.6755+551ad10d94835c99e5e1e684500d3db398c0e345 |
| GA parameters | GeneticParameters { Population = 120, CrossoverRate = 0.8, Tournament = 3, ElitePart = 0.04, StagnationGenerations = 150, LocalSearchTries = 200, LocalSearchBatch = 8, MutationMoves = 3 } |
| Start | both solvers get the imported manual draft as a hint |
| Other data | 37 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
