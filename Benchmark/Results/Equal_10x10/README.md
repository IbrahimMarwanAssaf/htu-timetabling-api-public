# Official benchmark: 10 CP-SAT + 10 GA runs (D-86)

Run on 26-12-2026, 01:22 to 04:59. These are the **official figures**. They replace the 5 + 10 runs of 15/16-12-2026, which stay in `Benchmark/Results/` as the earlier test.

- **Full report:** `benchmark-600s-8w-8b4bc5041a4ff9f1-859dec35.md` (every run) and `.csv`
- **Timetables and database:** private, because they contain instructor names
- **Quality over time:** `../Time_study/`

## Results

Fall 2026/27, 149 sections, 600 seconds, 8 workers, template "Benchmark: Saturday 200", the manual draft as the start. Median, with the lowest and highest value in brackets.

| Measure | Target | Manual | CP-SAT (10 runs) | GA (10 runs) |
|---|---|---|---|---|
| A1 Broken hard rules | 0 | 12 | 0 | 0 |
| A2 Double bookings | 0 | 4 | 0 | 0 |
| A3 Preferred time | at least 93% | 93.1% | 100% | 100% |
| A4 Saturday sections | fewer than 7 | 7 | 7 (5–7) | 5 (4–6) |
| A5 Without an instructor | fewer than 31 | 31 | 0 | 0 |
| A6 Run time (s) | at most 600 | – | 594.7 (594.7–594.8) | 598.0 |
| First valid timetable (s) | – | – | 7.3 (7.0–8.1) | 0.6 (0.4–1.0) |
| Total soft penalty | lower is better | 25,070 | 4,860 (4,410–5,750) | 4,285 (4,130–4,970) |
| **Runs that meet all six** | | | **4 of 10** | **10 of 10** |

- The 6 CP-SAT runs that failed all missed only A4, with 7 Saturday sections: one too many.
- The median penalty of the GA is about 12% lower than that of CP-SAT. Compared with the manual timetable: GA 83% lower, CP-SAT 81% lower.
- The GA penalties are the same as on 16-12, seed by seed. They show that the GA is repeatable; they are not new evidence.
- The independent Python script agrees with the evaluator on all 20 timetables.

Soft penalty of each run (seeds 1 to 10):

| Seed | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |
|---|---|---|---|---|---|---|---|---|---|---|
| CP-SAT | 5,350 | 5,750 | 4,630 | 4,570 | 4,860 | 4,860 | 5,480 | 4,410 | 4,780 | 5,560 |
| GA | 4,230 | 4,730 | 4,970 | 4,710 | 4,790 | 4,220 | 4,230 | 4,130 | 4,340 | 4,140 |

Soft penalty by goal (median):

| Goal | Manual | CP-SAT | GA |
|---|---|---|---|
| SC-001 preferred times | 4,500 | 0 | 0 |
| SC-002 no Saturday | 1,400 | 1,400 | 1,000 |
| SC-004 preferred courses | 5,000 | 2,000 | 2,000 |
| SC-009 hall fits the size | 230 | 190 | 180 |
| SC-011 balanced load | 780 | 300 | 240 |
| SC-014 avoid the 16:00 slot | 0 | 0 | 200 |
| SC-019 few day pairs | 600 | 0 | 0 |
| SC-020 spread a course over instructors | 360 | 540 | 440 |
| SC-022 minimum load | 12,000 | 0 | 0 |
| SC-023 online sections in the last slot | 200 | 160 | 160 |

Quality over time (3 seeds each, median soft penalty; `../Time_study/`):

| Seconds | 100 | 200 | 300 | 400 | 500 | 600 | 900 | 1,200 | 1,800 |
|---|---|---|---|---|---|---|---|---|---|
| CP-SAT | only 2 of 3 runs valid | 8,000 | 5,680 | 5,360 | 5,280 | 4,940 | 4,800 | 4,760 | 4,480 |
| GA | 4,790 | 4,790 | 4,730 | 4,730 | 4,730 | 4,710 | 4,710 | 4,710 | 4,710 |

The GA is almost finished after 100 to 300 seconds. CP-SAT still improves after 600 seconds. No run proved the best possible timetable: CP-SAT's lower bound after 1,800 seconds is 2,740 to 2,760. Limits: 3 seeds, one term, one computer; A4 was not recorded over time.
