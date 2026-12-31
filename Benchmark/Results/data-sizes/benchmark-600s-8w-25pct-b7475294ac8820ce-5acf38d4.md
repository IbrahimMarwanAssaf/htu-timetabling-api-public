# Benchmark Fall 2026/27, SYNTHETIC DATA SET with 37 of 149 sections: CP-SAT vs GA

All 6 runs finished (CP-SAT 3 of 3, GA 3 of 3), 2026-12-16 14:40 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 5 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A2 | Instructor double bookings | 0 | 1 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 88.9 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 |
| A4 | 'No to Saturday' breaches | < 7 | 5 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A5 | Sections without instructor | < 31 | 10 | 6 (6–6) | 6.0 ± 0.0 | 3/3 | 6 (6–6) | 6.0 ± 0.0 | 3/3 |
| A6 | Run time (s) | ≤ 600 | n/a | 3.2 (3.1–5.4) | 3.9 ± 1.3 | 3/3 | 598.0 (598.0–598.0) | 598.0 ± 0.0 | 3/3 |
|  | All of A1–A6 |  |  |  |  | **3/3** |  |  | **3/3** |
|  | Soft penalty (RPT-002) | lower is better | 8,220 | 5,070 (5,070–5,070) | 5,070 ± 0 |  | 5,530 (5,110–5,570) | 5,403 ± 255 |  |
|  | First feasible timetable (s) |  | n/a | 1.1 (1.0–3.9) | 2.0 ± 1.7 |  | 0.0 (0.0–0.1) | 0.1 ± 0.1 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 1,500 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,000 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-004 | 500 | 500 | 500 (500–500) | 500 ± 0 | 1,000 (500–1,000) | 833 ± 289 |
| SC-009 | 10 | 80 | 50 (50–50) | 50.0 ± 0.0 | 50 (50–50) | 50.0 ± 0.0 |
| SC-011 | 60 | 660 | 360 (360–360) | 360 ± 0 | 360 (360–360) | 360 ± 0 |
| SC-014 | 200 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 300 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 120 | 160 (160–160) | 160 ± 0 | 160 (80–160) | 133 ± 46 |
| SC-022 | 2000 | 4,000 | 4,000 (4,000–4,000) | 4,000 ± 0 | 4,000 (4,000–4,000) | 4,000 ± 0 |
| SC-023 | 20 | 60 | 0 (0–0) | 0.0 ± 0.0 | 40 (0–40) | 26.7 ± 23.1 |
| **Total** |  | 8,220 | 5,070 (5,070–5,070) | 5,070 ± 0 | 5,530 (5,110–5,570) | 5,403 ± 255 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 5 (HC-001 1; HC-010 3; HC-023 1) | 1 | 88.9 | 5 | 10 | n/a | n/a | 8,220 |  |  |  |
| CP-SAT | 1 | Optimal | 0 | 0 | 100.0 | 0 | 6 | 5.4 | 3.9 | 5,070 | yes | 2026-12-16 14:10 | CP-SAT |
| CP-SAT | 2 | Optimal | 0 | 0 | 100.0 | 0 | 6 | 3.2 | 1.0 | 5,070 | yes | 2026-12-16 14:20 | CP-SAT |
| CP-SAT | 3 | Optimal | 0 | 0 | 100.0 | 0 | 6 | 3.1 | 1.1 | 5,070 | yes | 2026-12-16 14:30 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | 100.0 | 0 | 6 | 598.0 | 0.1 | 5,570 | yes | 2026-12-16 14:20 | GA (generations 66627, evaluations 21080892, seed 1) |
| GA | 2 | Feasible | 0 | 0 | 100.0 | 0 | 6 | 598.0 | 0.0 | 5,530 | yes | 2026-12-16 14:30 | GA (generations 74751, evaluations 23651316, seed 2) |
| GA | 3 | Feasible | 0 | 0 | 100.0 | 0 | 6 | 598.0 | 0.0 | 5,110 | yes | 2026-12-16 14:40 | GA (generations 74839, evaluations 23679124, seed 3) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 3: seed 1, soft penalty 5,070; unassigned sections: DB Prog. 3, ML 5, CRP 1, CRP 3, CRP 8, Cloud 2
- GA, best of 3: seed 3, soft penalty 5,110; unassigned sections: DB Prog. 2, ML 5, FoC 5, FoC 13, CRP 1, Cloud 2

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2026/27, SYNTHETIC DATA SET with 37 of 149 sections |
| Template | Benchmark: Saturday 200 |
| Sections | 37 |
| Snapshot fingerprint (data, template weights, manual draft) | b7475294ac8820ce |
| Seeds CP-SAT | 3: 1, 2, 3 |
| Seeds GA | 3: 1, 2, 3 |
| Limit CP-SAT | 600 s per run |
| Limit GA | 600 s per run |
| Workers | 8 |
| Git commit | 8e092af74622 |
| Solver build fingerprint | 5acf38d4 |
| CP-SAT | Google.OrTools 9.15.6755+551ad10d94835c99e5e1e684500d3db398c0e345 |
| GA parameters | GeneticParameters { Population = 120, CrossoverRate = 0.8, Tournament = 3, ElitePart = 0.04, StagnationGenerations = 150, LocalSearchTries = 200, LocalSearchBatch = 8, MutationMoves = 3 } |
| Start | both solvers get the imported manual draft as a hint |
| Synthetic data set | about 25 % of the sections, with the instructors who teach them in the manual draft; all halls (NFR-003, RPT-010). The targets of A1–A6 are for the full term, so 'passed' says nothing here |
| Other data | 8 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
