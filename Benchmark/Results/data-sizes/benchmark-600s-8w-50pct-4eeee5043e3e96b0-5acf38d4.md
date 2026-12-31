# Benchmark Fall 2026/27, SYNTHETIC DATA SET with 75 of 149 sections: CP-SAT vs GA

All 6 runs finished (CP-SAT 3 of 3, GA 3 of 3), 2026-12-16 15:12 +03:00.

Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.

## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)

| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) | GA mean ± SD | GA passed |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | Hard violations | 0 | 6 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A2 | Instructor double bookings | 0 | 2 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A3 | Sections in a preferred slot (%) | ≥ 93 | 94.6 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 | 100.0 (100.0–100.0) | 100.0 ± 0.0 | 3/3 |
| A4 | 'No to Saturday' breaches | < 7 | 5 | 0 (0–0) | 0.0 ± 0.0 | 3/3 | 0 (0–0) | 0.0 ± 0.0 | 3/3 |
| A5 | Sections without instructor | < 31 | 19 | 1 (1–1) | 1.0 ± 0.0 | 3/3 | 1 (1–2) | 1.3 ± 0.6 | 3/3 |
| A6 | Run time (s) | ≤ 600 | n/a | 36.9 (32.7–39.2) | 36.3 ± 3.3 | 3/3 | 598.0 (598.0–598.0) | 598.0 ± 0.0 | 3/3 |
|  | All of A1–A6 |  |  |  |  | **3/3** |  |  | **3/3** |
|  | Soft penalty (RPT-002) | lower is better | 12,170 | 6,900 (6,900–6,900) | 6,900 ± 0 |  | 7,060 (6,320–8,020) | 7,133 ± 852 |  |
|  | First feasible timetable (s) |  | n/a | 2.9 (2.9–2.9) | 2.9 ± 0.0 |  | 0.1 (0.0–0.3) | 0.1 ± 0.1 |  |

SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.

## Soft penalty by goal (RPT-002)

| Goal | Weight | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | GA median (min–max) | GA mean ± SD |
| --- | --- | --- | --- | --- | --- | --- |
| SC-001 | 1000 | 1,500 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-002 | 200 | 1,000 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-004 | 500 | 500 | 2,000 (2,000–2,000) | 2,000 ± 0 | 2,000 (1,500–3,000) | 2,167 ± 764 |
| SC-009 | 10 | 130 | 100 (100–100) | 100.0 ± 0.0 | 100 (100–100) | 100.0 ± 0.0 |
| SC-011 | 60 | 660 | 300 (300–300) | 300 ± 0 | 300 (300–300) | 300 ± 0 |
| SC-014 | 200 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-018 | 400 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-019 | 300 | 0 | 0 (0–0) | 0.0 ± 0.0 | 0 (0–0) | 0.0 ± 0.0 |
| SC-020 | 40 | 280 | 400 (400–400) | 400 ± 0 | 520 (320–560) | 467 ± 129 |
| SC-022 | 2000 | 8,000 | 4,000 (4,000–4,000) | 4,000 ± 0 | 4,000 (4,000–4,000) | 4,000 ± 0 |
| SC-023 | 20 | 100 | 100 (100–100) | 100.0 ± 0.0 | 100 (100–100) | 100.0 ± 0.0 |
| **Total** |  | 12,170 | 6,900 (6,900–6,900) | 6,900 ± 0 | 7,060 (6,320–8,020) | 7,133 ± 852 |

For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.

## All runs (RPT-009)

| Solver | Seed | Status | A1 | A2 | A3 (%) | A4 | A5 | A6 (s) | First feasible (s) | Soft penalty | All passed | Finished | Detail |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Manual draft |  |  | 6 (HC-001 2; HC-010 3; HC-023 1) | 2 | 94.6 | 5 | 19 | n/a | n/a | 12,170 |  |  |  |
| CP-SAT | 1 | Optimal | 0 | 0 | 100.0 | 0 | 1 | 36.9 | 2.9 | 6,900 | yes | 2026-12-16 14:41 | CP-SAT |
| CP-SAT | 2 | Optimal | 0 | 0 | 100.0 | 0 | 1 | 32.7 | 2.9 | 6,900 | yes | 2026-12-16 14:51 | CP-SAT |
| CP-SAT | 3 | Optimal | 0 | 0 | 100.0 | 0 | 1 | 39.2 | 2.9 | 6,900 | yes | 2026-12-16 15:02 | CP-SAT |
| GA | 1 | Feasible | 0 | 0 | 100.0 | 0 | 2 | 598.0 | 0.3 | 6,320 | yes | 2026-12-16 14:51 | GA (generations 41022, evaluations 12979332, seed 1) |
| GA | 2 | Feasible | 0 | 0 | 100.0 | 0 | 1 | 598.0 | 0.0 | 8,020 | yes | 2026-12-16 15:01 | GA (generations 39817, evaluations 12598192, seed 2) |
| GA | 3 | Feasible | 0 | 0 | 100.0 | 0 | 1 | 598.0 | 0.1 | 7,060 | yes | 2026-12-16 15:12 | GA (generations 40967, evaluations 12961952, seed 3) |

## Best run per solver (FR-058)

Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.

- CP-SAT, best of 3: seed 1, soft penalty 6,900; unassigned sections: Cloud 2
- GA, best of 3: seed 3, soft penalty 7,060; unassigned sections: Cloud 2

## Settings (NFR-010)

| Setting | Value |
| --- | --- |
| Term | Fall 2026/27, SYNTHETIC DATA SET with 75 of 149 sections |
| Template | Benchmark: Saturday 200 |
| Sections | 75 |
| Snapshot fingerprint (data, template weights, manual draft) | 4eeee5043e3e96b0 |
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
| Synthetic data set | about 50 % of the sections, with the instructors who teach them in the manual draft; all halls (NFR-003, RPT-010). The targets of A1–A6 are for the full term, so 'passed' says nothing here |
| Other data | 17 instructors, 12 halls, 12 clash groups |
| Computer | 20 logical processors, Microsoft Windows 10.0.26300, .NET 10.0.15 |
