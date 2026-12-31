# Benchmark Fall 2025/26: CP-SAT vs GA

All 2 runs finished (CP-SAT 1 of 1, GA 1 of 1), 2026-12-16 04:33 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 33 | 0 (0–0) | 0.0 ± n/a | 1/1 | 0 (0–0) | 0.0 ± n/a | 1/1 |
| A2 | Instructor double bookings | 0 | 8 | 0 (0–0) | 0.0 ± n/a | 1/1 | 0 (0–0) | 0.0 ± n/a | 1/1 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | n/a | n/a | n/a | 0/1 | n/a | n/a | 0/1 |
| A4 | 'No to Saturday' breaches | < 7 | 0 | 0 (0–0) | 0.0 ± n/a | 1/1 | 0 (0–0) | 0.0 ± n/a | 1/1 |
| A5 | Sections without instructor | < 31 | 24 | 4 (4–4) | 4.0 ± n/a | 1/1 | 4 (4–4) | 4.0 ± n/a | 1/1 |
| A6 | Run time (s) | ≤ 600 | n/a | 598.6 (598.6–598.6) | 598.6 ± n/a | 1/1 | 598.0 (598.0–598.0) | 598.0 ± n/a | 1/1 |
|  | All of A1–A6 |  |  |  |  | **0/1** |  |  | **0/1** |
|  | Soft penalty (RPT-002) | lower is better | 24,300 | 5,230 (5,230–5,230) | 5,230 ± n/a |  | 5,190 (5,190–5,190) | 5,190 ± n/a |  |
|  | First feasible timetable (s) |  | n/a | 6.9 (6.9–6.9) | 6.9 ± n/a |  | 0.4 (0.4–0.4) | 0.4 ± n/a |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 0 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| SC-002 | 200 | 0 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| SC-004 | 500 | 8,500 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| SC-009 | 10 | 280 | 230 (230–230) | 230 ± n/a | 230 (230–230) | 230 ± n/a |
| SC-011 | 60 | 960 | 360 (360–360) | 360 ± n/a | 240 (240–240) | 240 ± n/a |
| SC-014 | 200 | 600 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| SC-019 | 300 | 1,200 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| SC-020 | 40 | 760 | 640 (640–640) | 640 ± n/a | 720 (720–720) | 720 ± n/a |
| SC-022 | 2000 | 12,000 | 4,000 (4,000–4,000) | 4,000 ± n/a | 4,000 (4,000–4,000) | 4,000 ± n/a |
| SC-023 | 20 | 0 | 0 (0–0) | 0.0 ± n/a | 0 (0–0) | 0.0 ± n/a |
| **Total** |  | 24,300 | 5,230 (5,230–5,230) | 5,230 ± n/a | 5,190 (5,190–5,190) | 5,190 ± n/a |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 33 (HC-001 8; HC-002 8; HC-010 5; HC-021 2; HC-023 10) | 8 | n/a | 0 | 24 | n/a | n/a | 24,300 |  |  |  |
| CP-SAT | 1 | Feasible | 0 | 0 | n/a | 0 | 4 | 598.6 | 6.9 | 5,230 | no | 2026-12-16 04:23 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | n/a | 0 | 4 | 598.0 | 0.4 | 5,190 | no | 2026-12-16 04:33 | GA (generations 22950, evaluations 7261380, seed 1) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 1: seed 1, soft penalty 5,230; unassigned sections: DB Prog. 1, BI 1, SSDD 1, SSDD 2
- GA, best of 1: seed 1, soft penalty 5,190; unassigned sections: DB Prog. 3, BI 1, SSDD 1, SSDD 2

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2025/26 |
| Template | Benchmark: Saturday 200 |
| Sections | 146 |
| Snapshot fingerprint (data, template weights, manual draft) | 4fbd5d88ee0c0421 |
| Seeds CP-SAT | 1: 1 |
| Seeds GA | 1: 1 |
| Limit CP-SAT | 600 s per run |
| Limit GA | 600 s per run |
| Workers | 8 |
| Git commit | ac18abf308da |
| Solver build fingerprint | 12fca166 |
| CP-SAT | Google.OrTools 9.15.6755+551ad10d94835c99e5e1e684500d3db398c0e345 |
| GA parameters | GeneticParameters { Population = 120, CrossoverRate = 0.8, Tournament = 3, ElitePart = 0.04, StagnationGenerations = 150, LocalSearchTries = 200, LocalSearchBatch = 8, MutationMoves = 3 } |
| Start | both solvers get the imported manual draft as a hint |
| Other data | 37 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
