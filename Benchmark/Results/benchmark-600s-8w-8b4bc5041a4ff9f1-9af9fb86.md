# Benchmark Fall 2026/27: CP-SAT vs GA

All 15 runs finished (CP-SAT 5 of 5, GA 10 of 10), 2026-12-16 03:05 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

**Different number of seeds (D-58):** CP-SAT 5, GA 10. Compare the medians and the share of passed runs. The best of more runs is better by chance alone, so the best runs are not directly comparable.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 12 | 0 (0–0) | 0.0 ± 0.0 | 5/5 | 0 (0–0) | 0.0 ± 0.0 | 10/10 |
| A2 | Instructor double bookings | 0 | 4 | 0 (0–0) | 0.0 ± 0.0 | 5/5 | 0 (0–0) | 0.0 ± 0.0 | 10/10 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 93.1 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 5/5 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 10/10 |
| A4 | 'No to Saturday' breaches | < 7 | 7 | 6 (5–7) | 5.8 ± 0.8 | 4/5 | 5 (4–6) | 5.2 ± 0.6 | 10/10 |
| A5 | Sections without instructor | < 31 | 31 | 0 (0–0) | 0.0 ± 0.0 | 5/5 | 0 (0–0) | 0.0 ± 0.0 | 10/10 |
| A6 | Run time (s) | ≤ 600 | n/a | 598.8 (598.7–602.0) | 599.8 ± 1.6 | 3/5 | 598.0 (598.0–598.0) | 598.0 ± 0.0 | 10/10 |
|  | All of A1–A6 |  |  |  |  | **3/5** |  |  | **10/10** |
|  | Soft penalty (RPT-002) | lower is better | 25,070 | 4,520 (4,420–6,560) | 5,096 ± 943 |  | 4,285 (4,130–4,970) | 4,449 ± 315 |  |
|  | First feasible timetable (s) |  | n/a | 8.2 (7.5–10.5) | 8.9 ± 1.3 |  | 0.2 (0.1–0.8) | 0.4 ± 0.3 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 4,500 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,400 | 1,200 (1,000–1,400) | 1,160 ± 167 | 1,000 (800–1,200) | 1,040 ± 126 |
| SC-004 | 500 | 5,000 | 2,000 (2,000–3,500) | 2,500 ± 707 | 2,000 (2,000–3,000) | 2,250 ± 354 |
| SC-009 | 10 | 230 | 200 (180–220) | 196 ± 17 | 180 (170–190) | 181 ± 9 |
| SC-011 | 60 | 780 | 360 (300–420) | 360 ± 42 | 240 (180–360) | 246 ± 53 |
| SC-014 | 200 | 0 | 0 (0–200) | 80 ± 110 | 200 (0–400) | 140 ± 135 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 600 | 0 (0–300) | 120 ± 164 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 360 | 520 (320–680) | 520 ± 130 | 440 (360–480) | 440 ± 38 |
| SC-022 | 2000 | 12,000 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-023 | 20 | 200 | 160 (160–160) | 160 ± 0 | 160 (140–160) | 152 ± 10 |
| **Total** |  | 25,070 | 4,520 (4,420–6,560) | 5,096 ± 943 | 4,285 (4,130–4,970) | 4,449 ± 315 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 12 (HC-001 4; HC-010 4; HC-022 1; HC-023 2; HC-024 1) | 4 | 93.1 | 7 | 31 | n/a | n/a | 25,070 |  |  |  |
| CP-SAT | 1 | Feasible | 0 | 0 | 100.0 | 7 | 0 | 601.1 | 10.0 | 6,560 | no | 2026-12-16 00:45 | CP-SAT |
| CP-SAT | 2 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 602.0 | 10.5 | 4,440 | no | 2026-12-16 01:20 | CP-SAT |
| CP-SAT | 3 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.7 | 8.2 | 4,520 | yes | 2026-12-15 16:40 | CP-SAT |
| CP-SAT | 4 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.8 | 7.5 | 5,540 | yes | 2026-12-16 01:55 | CP-SAT |
| CP-SAT | 5 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.7 | 8.1 | 4,420 | yes | 2026-12-16 02:30 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | 100.0 | 4 | 0 | 598.0 | 0.7 | 4,230 | yes | 2026-12-16 00:55 | GA (generations 21366, evaluations 6759996, seed 1) |
| GA | 2 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.1 | 4,730 | yes | 2026-12-15 16:30 | GA (generations 18574, evaluations 5876644, seed 2) |
| GA | 3 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.1 | 4,970 | yes | 2026-12-16 01:05 | GA (generations 21485, evaluations 6797420, seed 3) |
| GA | 4 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.8 | 4,710 | yes | 2026-12-16 01:30 | GA (generations 20688, evaluations 6545568, seed 4) |
| GA | 5 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.1 | 4,790 | yes | 2026-12-16 01:40 | GA (generations 20791, evaluations 6578056, seed 5) |
| GA | 6 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.7 | 4,220 | yes | 2026-12-16 02:05 | GA (generations 21342, evaluations 6752412, seed 6) |
| GA | 7 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.1 | 4,230 | yes | 2026-12-16 02:15 | GA (generations 21365, evaluations 6759620, seed 7) |
| GA | 8 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.4 | 4,130 | yes | 2026-12-16 02:40 | GA (generations 21108, evaluations 6678408, seed 8) |
| GA | 9 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.1 | 4,340 | yes | 2026-12-16 02:50 | GA (generations 21013, evaluations 6648328, seed 9) |
| GA | 10 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.0 | 0.3 | 4,140 | yes | 2026-12-16 03:05 | GA (generations 21618, evaluations 6839688, seed 10) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 5: seed 5, soft penalty 4,420; unassigned sections: none
- GA, best of 10: seed 8, soft penalty 4,130; unassigned sections: none

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2026/27 |
| Template | Benchmark: Saturday 200 |
| Sections | 149 |
| Snapshot fingerprint (data, template weights, manual draft) | 8b4bc5041a4ff9f1 |
| Seeds CP-SAT | 5: 1, 2, 3, 4, 5 |
| Seeds GA | 10: 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 |
| Limit CP-SAT | 600 s per run |
| Limit GA | 600 s per run |
| Workers | 8 |
| Git commit | fd49a905dcb7 |
| Solver build fingerprint | 9af9fb86 |
| CP-SAT | Google.OrTools 9.15.6755+551ad10d94835c99e5e1e684500d3db398c0e345 |
| GA parameters | GeneticParameters { Population = 120, CrossoverRate = 0.8, Tournament = 3, ElitePart = 0.04, StagnationGenerations = 150, LocalSearchTries = 200, LocalSearchBatch = 8, MutationMoves = 3 } |
| Start | both solvers get the imported manual draft as a hint |
| Other data | 37 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
