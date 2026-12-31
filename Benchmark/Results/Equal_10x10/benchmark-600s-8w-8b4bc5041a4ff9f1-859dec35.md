# Benchmark Fall 2026/27: CP-SAT vs GA

All 20 runs finished (CP-SAT 10 of 10, GA 10 of 10), 2026-12-26 04:59 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 12 | 0 (0–0) | 0.0 ± 0.0 | 10/10 | 0 (0–0) | 0.0 ± 0.0 | 10/10 |
| A2 | Instructor double bookings | 0 | 4 | 0 (0–0) | 0.0 ± 0.0 | 10/10 | 0 (0–0) | 0.0 ± 0.0 | 10/10 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 93.1 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 10/10 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 10/10 |
| A4 | 'No to Saturday' breaches | < 7 | 7 | 7 (5–7) | 6.5 ± 0.7 | 4/10 | 5 (4–6) | 5.2 ± 0.6 | 10/10 |
| A5 | Sections without instructor | < 31 | 31 | 0 (0–0) | 0.0 ± 0.0 | 10/10 | 0 (0–0) | 0.0 ± 0.0 | 10/10 |
| A6 | Run time (s) | ≤ 600 | n/a | 594.7 (594.7–594.8) | 594.7 ± 0.0 | 10/10 | 598.0 (598.0–598.0) | 598.0 ± 0.0 | 10/10 |
|  | All of A1–A6 |  |  |  |  | **4/10** |  |  | **10/10** |
|  | Soft penalty (RPT-002) | lower is better | 25,070 | 4,860 (4,410–5,750) | 5,025 ± 469 |  | 4,285 (4,130–4,970) | 4,449 ± 315 |  |
|  | First feasible timetable (s) |  | n/a | 7.3 (7.0–8.1) | 7.4 ± 0.4 |  | 0.6 (0.4–1.0) | 0.6 ± 0.2 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 4,500 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,400 | 1,400 (1,000–1,400) | 1,300 ± 141 | 1,000 (800–1,200) | 1,040 ± 126 |
| SC-004 | 500 | 5,000 | 2,000 (2,000–3,000) | 2,350 ± 474 | 2,000 (2,000–3,000) | 2,250 ± 354 |
| SC-009 | 10 | 230 | 190 (160–210) | 191 ± 15 | 180 (170–190) | 181 ± 9 |
| SC-011 | 60 | 780 | 300 (240–420) | 318 ± 64 | 240 (180–360) | 246 ± 53 |
| SC-014 | 200 | 0 | 0 (0–200) | 60 ± 97 | 200 (0–400) | 140 ± 135 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 600 | 0 (0–300) | 90 ± 145 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 360 | 540 (480–640) | 560 ± 60 | 440 (360–480) | 440 ± 38 |
| SC-022 | 2000 | 12,000 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-023 | 20 | 200 | 160 (140–160) | 156 ± 8 | 160 (140–160) | 152 ± 10 |
| **Total** |  | 25,070 | 4,860 (4,410–5,750) | 5,025 ± 469 | 4,285 (4,130–4,970) | 4,449 ± 315 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 12 (HC-001 4; HC-010 4; HC-022 1; HC-023 2; HC-024 1) | 4 | 93.1 | 7 | 31 | n/a | n/a | 25,070 |  |  |  |
| CP-SAT | 1 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 594.7 | 7.4 | 5,350 | yes | 2026-12-26 01:32 | CP-SAT |
| CP-SAT | 2 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 594.7 | 7.2 | 5,750 | no | 2026-12-26 01:54 | CP-SAT |
| CP-SAT | 3 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 594.7 | 7.3 | 4,630 | no | 2026-12-26 02:16 | CP-SAT |
| CP-SAT | 4 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 594.8 | 7.2 | 4,570 | yes | 2026-12-26 02:38 | CP-SAT |
| CP-SAT | 5 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 594.7 | 8.1 | 4,860 | no | 2026-12-26 03:00 | CP-SAT |
| CP-SAT | 6 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 594.7 | 7.1 | 4,860 | no | 2026-12-26 03:22 | CP-SAT |
| CP-SAT | 7 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 594.7 | 7.1 | 5,480 | yes | 2026-12-26 03:44 | CP-SAT |
| CP-SAT | 8 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 594.7 | 7.8 | 4,410 | yes | 2026-12-26 04:05 | CP-SAT |
| CP-SAT | 9 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 594.7 | 7.9 | 4,780 | no | 2026-12-26 04:27 | CP-SAT |
| CP-SAT | 10 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 594.7 | 7.0 | 5,560 | no | 2026-12-26 04:49 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | 100.0 | 4 | 0 | 598.0 | 0.7 | 4,230 | yes | 2026-12-26 01:42 | GA (generations 21231, evaluations 6717276, seed 1) |
| GA | 2 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.8 | 4,730 | yes | 2026-12-26 02:04 | GA (generations 19956, evaluations 6313896, seed 2) |
| GA | 3 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.4 | 4,970 | yes | 2026-12-26 02:26 | GA (generations 21295, evaluations 6737320, seed 3) |
| GA | 4 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 1.0 | 4,710 | yes | 2026-12-26 02:48 | GA (generations 21194, evaluations 6705644, seed 4) |
| GA | 5 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.6 | 4,790 | yes | 2026-12-26 03:10 | GA (generations 21301, evaluations 6739396, seed 5) |
| GA | 6 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.6 | 4,220 | yes | 2026-12-26 03:32 | GA (generations 21203, evaluations 6708428, seed 6) |
| GA | 7 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.5 | 4,230 | yes | 2026-12-26 03:54 | GA (generations 21178, evaluations 6700468, seed 7) |
| GA | 8 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.4 | 4,130 | yes | 2026-12-26 04:15 | GA (generations 21336, evaluations 6750516, seed 8) |
| GA | 9 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.7 | 4,340 | yes | 2026-12-26 04:37 | GA (generations 21264, evaluations 6727764, seed 9) |
| GA | 10 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.7 | 4,140 | yes | 2026-12-26 04:59 | GA (generations 21139, evaluations 6688084, seed 10) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 10: seed 8, soft penalty 4,410; unassigned sections: none
- GA, best of 10: seed 8, soft penalty 4,130; unassigned sections: none

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2026/27 |
| Template | Benchmark: Saturday 200 |
| Sections | 149 |
| Snapshot fingerprint (data, template weights, manual draft) | 8b4bc5041a4ff9f1 |
| Seeds CP-SAT | 10: 10, 1, 2, 3, 4, 5, 6, 7, 8, 9 |
| Seeds GA | 10: 10, 1, 2, 3, 4, 5, 6, 7, 8, 9 |
| Limit CP-SAT | 600 s per run |
| Limit GA | 600 s per run |
| Workers | 8 |
| Git commit | a73dffdf2fc5 |
| Solver build fingerprint | 859dec35 |
| CP-SAT | Google.OrTools 9.15.6755+551ad10d94835c99e5e1e684500d3db398c0e345 |
| GA parameters | GeneticParameters { Population = 120, CrossoverRate = 0.8, Tournament = 3, ElitePart = 0.04, StagnationGenerations = 150, LocalSearchTries = 200, LocalSearchBatch = 8, MutationMoves = 3 } |
| Start | both solvers get the imported manual draft as a hint |
| Other data | 37 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
