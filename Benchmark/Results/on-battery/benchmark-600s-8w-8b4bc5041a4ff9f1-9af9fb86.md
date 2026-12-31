# Benchmark Fall 2026/27: CP-SAT vs GA

**Incomplete: 5 of 15 runs finished (CP-SAT 3 of 5, GA 2 of 10).** Last update 2026-12-15 16:40 +03:00. Start the same command again to run the rest.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

**Different number of seeds (D-58):** CP-SAT 3, GA 2. Compare the medians and the share of passed runs. The best of more runs is better by chance alone, so the best runs are not directly comparable.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 12 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 2/2 |
| A2 | Instructor double bookings | 0 | 4 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 2/2 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 93.1 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 2/2 |
| A4 | 'No to Saturday' breaches | < 7 | 7 | 5 (5–6) | 5.3 ± 0.6 | 3/3 | 5 (4–6) | 5.0 ± 1.4 | 2/2 |
| A5 | Sections without instructor | < 31 | 31 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 2/2 |
| A6 | Run time (s) | ≤ 600 | n/a | 599.0 (598.7–599.0) | 598.9 ± 0.2 | 3/3 | 598.0 (598.0–598.0) | 598.0 ± 0.0 | 2/2 |
|  | All of A1–A6 |  |  |  |  | **3/3** |  |  | **2/2** |
|  | Soft penalty (RPT-002) | lower is better | 25,070 | 5,360 (4,520–5,580) | 5,153 ± 559 |  | 4,480 (4,230–4,730) | 4,480 ± 354 |  |
|  | First feasible timetable (s) |  | n/a | 8.2 (8.1–8.9) | 8.4 ± 0.4 |  | 0.4 (0.1–0.6) | 0.4 ± 0.3 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 4,500 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,400 | 1,000 (1,000–1,200) | 1,067 ± 115 | 1,000 (800–1,200) | 1,000 ± 283 |
| SC-004 | 500 | 5,000 | 2,500 (2,000–3,000) | 2,500 ± 500 | 2,250 (2,000–2,500) | 2,250 ± 354 |
| SC-009 | 10 | 230 | 200 (180–200) | 193 ± 12 | 180 (170–190) | 180 ± 14 |
| SC-011 | 60 | 780 | 420 (300–420) | 380 ± 69 | 240 (240–240) | 240 ± 0 |
| SC-014 | 200 | 0 | 200 (200–400) | 267 ± 115 | 200 (0–400) | 200 ± 283 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 600 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 360 | 680 (400–680) | 587 ± 162 | 460 (440–480) | 460 ± 28 |
| SC-022 | 2000 | 12,000 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-023 | 20 | 200 | 160 (160–160) | 160 ± 0 | 150 (140–160) | 150 ± 14 |
| **Total** |  | 25,070 | 5,360 (4,520–5,580) | 5,153 ± 559 | 4,480 (4,230–4,730) | 4,480 ± 354 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 12 (HC-001 4; HC-010 4; HC-022 1; HC-023 2; HC-024 1) | 4 | 93.1 | 7 | 31 | n/a | n/a | 25,070 |  |  |  |
| CP-SAT | 1 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 599.0 | 8.2 | 5,360 | yes | 2026-12-15 16:00 | CP-SAT |
| CP-SAT | 2 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 599.0 | 8.9 | 5,580 | yes | 2026-12-15 16:20 | CP-SAT |
| CP-SAT | 3 | Feasible | 0 | 0 | 100.0 | 5 | 0 | 598.7 | 8.1 | 4,520 | yes | 2026-12-15 16:40 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | 100.0 | 4 | 0 | 598.0 | 0.6 | 4,230 | yes | 2026-12-15 16:10 | GA (generations 17787, evaluations 5627592, seed 1) |
| GA | 2 | Feasible | 0 | 0 | 100.0 | 6 | 0 | 598.0 | 0.1 | 4,730 | yes | 2026-12-15 16:30 | GA (generations 18574, evaluations 5876644, seed 2) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 3: seed 3, soft penalty 4,520; unassigned sections: none
- GA, best of 2: seed 1, soft penalty 4,230; unassigned sections: none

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
