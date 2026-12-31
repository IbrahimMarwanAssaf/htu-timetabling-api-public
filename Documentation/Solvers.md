# Solvers and evaluator

How the system finds a timetable and how it judges one. Read from `Timetabling.Solver` on `main`, 15-12-2026.

> **Results follow.** This file has no benchmark figures. They are added to [section 6](#6-benchmark-results) after the runs are complete.

## 1. How the parts fit together

The task: give every section a time, a hall and an instructor. **Hard rules** (HC) must be met. **Soft goals** (SC) should be met as well as possible; each has a weight.

Two different solvers do this, CP-SAT and a genetic algorithm (GA). Both get the same input, and one shared evaluator judges every result (FR-031, NFR-006). So the comparison is fair, and a timetable made by hand is judged by the same rules.

![How the two solvers and the evaluator fit together](diagrams/solver-overview.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    db[("Database<br/>term, offering, rules")]
    inst["ProblemInstance<br/>a fixed snapshot of one term with weights and locks"]
    dom["Domains<br/>allowed times, halls and instructors per section"]
    cp["CP-SAT solver<br/>exact search with constraints; gives a lower bound"]
    ga["Genetic algorithm<br/>improves many timetables step by step"]
    tt["Timetable<br/>one time, hall and instructor per section"]
    ev["Shared evaluator<br/>hard violations, soft penalty, unassigned sections"]
    man["Manual or imported timetable<br/>moves, SourceData"]
    out["Used by<br/>run result, manual check, review, reports, export, benchmark"]
    db --> inst
    inst --> dom
    dom --> cp
    dom --> ga
    cp --> tt
    ga --> tt
    tt --> ev
    man --> ev
    ev -->|"one verdict"| out
    ga <-->|"fitness of every timetable"| ev
```

</details>

| Part | In plain words |
|---|---|
| `ProblemInstance` | A fixed copy of one term: sections, halls, instructors, clash groups, weights, locks. It does not change during a run. |
| `Domains` | For each section, the list of times, halls and instructors that are possible at all. Example: a hall that is too small is not in the list. |
| Solver | Chooses one value from each list, so that the choices fit together |
| Evaluator | Counts violations and penalties of a finished timetable |

`Domains` is also used by the check of a manual move. A locked time, hall or instructor is a list with only one value (HC-014).

## 2. The shared evaluator

![The shared evaluator](diagrams/solver-evaluator.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart LR
    in["Input<br/>snapshot and one timetable"]
    ev["Evaluator<br/>runs all 27 rule classes"]
    hard["16 classes for hard rules (HC)<br/>always checked, every violation is listed with the sections it touches"]
    soft["12 classes for soft goals (SC)<br/>penalty = units x weight, if the goal is switched on in the template"]
    un["Unassigned sections<br/>no time, hall or instructor found; listed, not hidden (FR-058)"]
    in --> ev
    ev --> soft
    ev --> hard
    ev --> un
```

</details>

The evaluator has one small class per rule, 27 in total.

- **Hard rules, 16 classes:** HC-001, HC-002, HC-004, HC-006, HC-008, HC-009, HC-010, HC-011, HC-012 (with HC-013 and HC-020), HC-014, HC-021 (with HC-022), HC-023, HC-024 (with HC-030), HC-027, HC-028, HC-029.
- **Soft goals, 12 classes:** see the table below.
- **Unassigned sections** are listed separately. They are not a hard violation (D-23, FR-058).

A soft goal is counted in units. The penalty is units × weight, and the sum of all penalties is the score: **lower is better**.

| Goal | One unit is | Default weight |
|---|---|---|
| SC-022 Minimum load | a section missing to the minimum | 2000 |
| SC-001 Preferred time | a section outside the instructor's preferred slots | 1000 |
| SC-004 Ticked course | a section of a course the instructor did not tick | 500 |
| SC-018 Graduating students | a pair of year-4 required courses (or placeholders) that always overlap | 400 |
| SC-019 Two day pairs | a clash group that does not fit into two day pairs | 300 |
| SC-014 Overflow slot | a section that uses the slot 16:00–17:30; online sections and agreed times of other schools do not count | 200 |
| SC-002 Saturday | a Saturday section of an instructor who said no | 100 |
| SC-011 Balanced loads | one section of difference between highest and lowest load in a rank | 60 |
| SC-020 Spread a course | a third or further section of one course for the same instructor | 40 |
| SC-023 Online sections | an online section that is not in the last slot | 20 |
| SC-009 Hall fit | a section with more than 10 empty seats | 10 |
| SC-013 Few changes | a changed time, hall or instructor; only when a run starts from a version with this setting | 500, set per run |

Three more goals need no class of their own. SC-003 exchanges the weights of SC-001 and SC-004 for instructors who care more about the course than the time. SC-015 (same hall on both days) is always met, because a section has only one hall. SC-021 is switched off (D-47).

Placeholders (courses of other schools, Bootcamp) count in SC-018 and SC-019, and in SC-014 only when the system proposes their time (D-65). A Bootcamp counts as one unit and one day pair (D-66). This was merged on 15-12-2026. Terms without placeholders are not affected, so the benchmark stays valid; a test proves it.

An online section that stands in a hall, as in the manual draft, is not a violation. The hall is ignored (D-68).

The benchmark uses the template "Benchmark: Saturday 200", which has the default weights but 200 for SC-002 (D-49).

## 3. CP-SAT

CP-SAT is a solver from Google OR-Tools. It gets the problem as yes/no questions and rules about the answers. It can prove how good a solution is.

![The CP-SAT solver](diagrams/solver-cpsat.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    a["1  Allowed values<br/>for each section, take only the times, halls and instructors in its domain"]
    b["2  Yes/no variables<br/>one per section and time, section and hall, section and instructor; exactly one of each is chosen"]
    c["3  Hard rules as constraints<br/>no double booking, student clashes, section and subject limits"]
    d["4  Cost to keep small<br/>soft penalties with the template's weights, and a very high cost per unassigned section"]
    e["5  Search<br/>starts from the hint, uses several threads, stops at the time limit or when the best is proven"]
    g["Timetable, its cost and a lower bound"]
    x["Empty domain<br/>result: not feasible, with a message"]
    h["Hint<br/>the imported draft or the chosen version"]
    p["Progress<br/>best cost, bound, time left"]
    a --> b
    b --> c
    c --> d
    d --> e
    e --> g
    a -.-> x
    h -.-> e
    e -.-> p
```

</details>

- **Yes/no questions**, for example: "Is this section on this day pattern and slot?", "Is it in this hall?", "Does this instructor teach it?". For the instructor, "nobody" is also a possible answer.
- **Hard rules** are part of the model, so the solver cannot break them.
- **Cost:** the soft penalties, plus 1,000,000 for each section without an instructor. So the solver first tries to assign everything and then improves the goals.
- **Lower bound:** a value that no solution can beat. The gap between cost and bound shows how far the result may be from the best one.
- **Time limit:** it includes the time for building the model.
- With several threads and a time limit, two runs with the same seed can give different results.

Possible outcomes: best solution proven, solution found, proven impossible, nothing found in time, or model not valid.

## 4. Genetic algorithm

The GA keeps many timetables at once and improves them from generation to generation. It also uses local search, so it is a "memetic" algorithm.

![The genetic algorithm](diagrams/solver-ga.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    a["1  First population: 120 timetables<br/>the starting timetable, and others built one section at a time"]
    b["2  Fitness from the shared evaluator<br/>hard violations count most, then unassigned sections, then soft penalties"]
    q{"Limit reached, or stopped?"}
    c["3  Choose parents<br/>the best of three random timetables, twice"]
    d["4  Cross<br/>each course takes its whole plan from one of the two parents"]
    e["5  Change<br/>one to three moves; half of them at places with a violation"]
    g["6  Local search on the best<br/>200 small tries; a try stays if it is not worse"]
    r["Best timetable found<br/>only valid with 0 hard violations"]
    w["No progress for 150 generations?<br/>the worse half is built again"]
    a --> b
    b --> q
    q -->|"no"| c
    c --> d
    d --> e
    e --> g
    q -->|"yes"| r
    g --> b
    g -.-> w
    w -.-> b
```

</details>

- **One timetable** is a row of numbers: for each section, which time, hall and instructor of its list is chosen.
- **Fitness** comes only from the shared evaluator: 10,000,000 per hard violation, 1,000,000 per unassigned section, plus the soft penalty. Lower is better.
- **Keeping the best:** the best 4 % go unchanged into the next generation.
- **Crossing** happens for 80 % of the new timetables. Otherwise a parent is copied.
- **Local search:** 200 small changes are tried on the best timetable of each generation.
- **Restart of the worse half:** if nothing improves for 150 generations, the worse half of the population is built again. This helps the search to leave a dead end.
- **Repeatable:** with a fixed number of generations, the same seed gives the same result with any number of threads. With a time limit, a faster computer reaches more generations.
- The GA does not prove anything: it gives no lower bound. A result with a hard violation counts as "no solution".

## 5. Comparison of the two methods

| | CP-SAT | Genetic algorithm |
|---|---|---|
| Hard rules | built into the model | high penalty, must reach 0 |
| Proof of quality | lower bound | none |
| Same seed, same result | not certain with several threads and a time limit | yes, with a fixed number of generations |
| Start | hint | hint is one of the 120 first timetables |
| Judged by | shared evaluator | shared evaluator |

In both cases the start is the manual draft, or the version chosen by the administrator. This must be stated with the results (§19.1).

## 6. Benchmark results

**Official benchmark (D-86):** Fall 2026/27 with 149 sections, 600 seconds per run, 8 workers, template "Benchmark: Saturday 200", the manual draft as the start, computer on mains power. 10 runs with CP-SAT and 10 with the GA, each with another seed. Finished on 26-12-2026. All numbers come from the shared evaluator. Full report, all timetables and a database dump: `Benchmark/Results/Equal_10x10/`.

Medians, with the lowest and highest value in brackets:

| # | Measure | Target | Manual draft | CP-SAT (10 runs) | GA (10 runs) |
|---|---|---|---|---|---|
| A1 | Violations of hard rules | 0 | 12 | 0 | 0 |
| A2 | Double bookings of instructors | 0 | 4 | 0 | 0 |
| A3 | Sections in preferred slots | at least 93 % | 93.1 % | 100 % | 100 % |
| A4 | Saturday sections for instructors who said no | below 7 | 7 | 7 (5–7) | 5 (4–6) |
| A5 | Sections without an instructor | below 31 | 31 | 0 | 0 |
| A6 | Time of a full run, seconds | at most 600 | — | 594.7 (594.7–594.8) | 598.0 |
| | **Runs that meet all six (B1)** | | | **4 of 10** | **10 of 10** |
| | Time to the first timetable without hard violations, seconds | | — | 7.3 (7.0–8.1) | 0.6 (0.4–1.0) |
| | Total soft penalty (B2, lower is better) | | 25,070 | 4,860 (4,410–5,750) | 4,285 (4,130–4,970) |

- **All six failed CP-SAT runs missed only A4,** with 7 Saturday sections: one too many.
- **The GA is better on the full term within 600 seconds:** every run passes, and its median penalty is about 12 % lower.
- The GA penalties are the same as on 16-12-2026, seed by seed. This shows that it is repeatable, but it is not new evidence.
- **Worse than the draft:** SC-020 (spread a course over several instructors) rose from 360 to a median of 540 with CP-SAT and 440 with the GA. SC-014 (avoid 16:00–17:30) is 0 in the draft and 0 to 400 in the runs. The Saturday goal SC-002 did not improve in the median of CP-SAT (1,400).
- **B3:** the independent Python script agrees with the evaluator on all 20 timetables.

**Quality over time (RPT-009):** 3 seeds per solver, up to 1,800 seconds, same settings. Median soft penalty; report: `Benchmark/Results/Time_study/`.

| Seconds | 100 | 200 | 300 | 400 | 500 | 600 | 900 | 1,200 | 1,800 |
|---|---|---|---|---|---|---|---|---|---|
| CP-SAT | 2 of 3 runs valid | 8,000 | 5,680 | 5,360 | 5,280 | 4,940 | 4,800 | 4,760 | 4,480 |
| GA | 4,790 | 4,790 | 4,730 | 4,730 | 4,730 | 4,710 | 4,710 | 4,710 | 4,710 |

The GA is almost finished after 100 to 300 seconds. CP-SAT still improves after 600 seconds and catches up with the GA (these three GA seeds are weaker than its median over 10 seeds, 4,285). No run is proven optimal: CP-SAT's lower bound after 1,800 seconds is 2,740 to 2,760. **Limits:** 3 seeds, one term, one computer, and A4 was not recorded over time.

### Earlier test of 15/16-12-2026 (5 + 10 runs)

These figures are kept for the history. They are not the official ones any more.

**Setup (D-58):** Fall 2026/27 with 149 sections, 600 seconds per run, 8 workers, template "Benchmark: Saturday 200", the manual draft as the start, computer on mains power. 5 runs with CP-SAT and 10 with the GA, each with another seed. Finished on 16-12-2026. All numbers come from the shared evaluator. Full report: `Benchmark/Results/benchmark-600s-8w-8b4bc5041a4ff9f1-9af9fb86.md`.

Medians, with the lowest and highest value in brackets:

| # | Measure | Target | Manual draft | CP-SAT (5 runs) | GA (10 runs) |
|---|---|---|---|---|---|
| A1 | Violations of hard rules | 0 | 12 | 0 | 0 |
| A2 | Double bookings of instructors | 0 | 4 | 0 | 0 |
| A3 | Sections in preferred slots | at least 93 % | 93.1 % | 100 % | 100 % |
| A4 | Saturday sections for instructors who said no | below 7 | 7 | 6 (5–7) | 5 (4–6) |
| A5 | Sections without an instructor | below 31 | 31 | 0 | 0 |
| A6 | Time of a full run, seconds | at most 600 | — | 598.8 (598.7–602.0) | 598.0 |
| | **Runs that meet all six (B1)** | | | **3 of 5** | **10 of 10** |
| | Time to the first timetable without hard violations, seconds | | — | 8.2 (7.5–10.5) | 0.2 (0.1–0.8) |
| | Total soft penalty (B2, lower is better) | | 25,070 | 4,520 (4,420–6,560) | 4,285 (4,130–4,970) |

**The two CP-SAT runs that failed:**

- Seed 1 had 7 Saturday sections (A4) and took 601.1 seconds (A6).
- Seed 2 took 602.0 seconds (A6) and met everything else. CP-SAT gets 600 seconds, but needs a moment to stop, so some runs end 1 to 2 seconds late.

**CP-SAT again, with an earlier stop.** CP-SAT kept only 2 seconds to stop. Since 16-12-2026 it keeps 1 % of the time limit (6 of 600 seconds). Its 5 runs were repeated with the same seeds and the same data; the GA was not changed. Report: `benchmark-600s-8w-8b4bc5041a4ff9f1-faaa20fa.md`.

| Seed | Before: A4 | A6 (s) | Penalty | All met | After: A4 | A6 (s) | Penalty | All met |
|---|---|---|---|---|---|---|---|---|
| 1 | 7 | 601.1 | 6,560 | no | 7 | 595.0 | 4,750 | no |
| 2 | 6 | 602.0 | 4,440 | no | 6 | 594.8 | 4,460 | yes |
| 3 | 5 | 598.7 | 4,520 | yes | 6 | 597.6 | 5,310 | yes |
| 4 | 6 | 598.8 | 5,540 | yes | 5 | 594.7 | 4,470 | yes |
| 5 | 5 | 598.7 | 4,420 | yes | 5 | 594.8 | 6,710 | yes |
| | | | median 4,520 | **3 of 5** | | | median 4,750 | **4 of 5** |

- The time limit (A6) is now met in every run. Seed 1 still has 7 Saturday sections, so CP-SAT does not reach 5 of 5.
- The penalties differ in both directions, because a run with 8 threads never repeats exactly. This is chance, not an effect of the 4 seconds.
- Seed 1 ran twice: during the first run a browser was open. The decision to repeat it and to count the repeat was made before its result was seen. The first run met all six measures (A4 = 6); it is in `Benchmark/Results/brave-open/`.

**What this shows:**

- Both methods remove all hard violations and give every section an instructor, in every run.
- In this test the GA was more reliable and its median penalty was lower by about 5 %. The number of runs is small, and the best single runs are not comparable, because the GA had more of them.
- Every run has a lower total penalty than the manual draft (B2). **One goal got worse:** SC-020 (spread a course over several instructors) rose from 360 to a median of 520 with CP-SAT and 440 with the GA. SC-014 (avoid 16:00–17:30) is 0 in the draft and 0 to 400 in the runs.
- A large part of the draft's penalty comes from its 31 sections without an instructor, so the totals are not fully comparable.
- The lower bound of CP-SAT is not in the saved results. No run proved that its timetable is the best possible one.

**B3, independent check:** all six timetables of B4 and 10 earlier exports give the same counts as the evaluator. The 15 timetables of the main benchmark were not saved, so they could not be checked this way. The 20 timetables of the official benchmark were saved and all agree.

**B4, without the manual draft as a start** (3 runs per solver, report `benchmark-600s-8w-nohint-8b4bc5041a4ff9f1-12fca166.md`):

| | CP-SAT | GA |
|---|---|---|
| A1, A2, A3, A5 | 0, 0, 100 %, 0 | 0, 0, 100 %, 0 |
| A4 per run (below 7) | 7, 6, 7 | 5, 7, 7 |
| A6 | 1 of 3 runs too long (601.7 s) | met |
| **Runs that meet all six** | **1 of 3** | **1 of 3** |
| Total soft penalty | 5,110 (4,600–5,870) | 4,620 (4,360–4,800) |

Without the draft both methods still solve all hard rules and the penalty is only a little higher. The Saturday target is then often missed by one section. So the draft is not needed for a valid timetable, but it helps to reach A4.

**Data sizes (NFR-003, RPT-010):** how do the solvers behave when the problem is smaller? Two **synthetic** sets were taken from Fall 2026/27: 37 and 75 of the 149 sections. A set takes instructors spread over the ranks, with all sections they teach in the manual draft; draft sections without an instructor fill up the rest. All halls, rules and weights stay the same. 3 runs per solver and set, 600 seconds, 8 workers, the draft as the start, on mains power, finished on 16-12-2026. Reports: `Benchmark/Results/data-sizes/`. The 149-section figures are those of the official benchmark (D-86). Medians, lowest and highest value in brackets:

| | 37 sections, 8 instructors | 75 sections, 17 instructors | 149 sections, full term |
|---|---|---|---|
| **CP-SAT:** runs | 3 | 3 | 10 |
| Best possible timetable proven | 3 of 3 | 3 of 3 | 0 of 10 |
| Run time, seconds | 3.2 (3.1–5.4) | 36.9 (32.7–39.2) | 594.7 (time limit) |
| Sections without an instructor | 6 | 1 | 0 |
| Soft penalty | 5,070 | 6,900 | 4,860 (4,410–5,750) |
| **GA:** runs | 3 | 3 | 10 |
| Run time, seconds | 598.0 (time limit) | 598.0 (time limit) | 598.0 (time limit) |
| Sections without an instructor | 6 | 1 (1–2) | 0 |
| Soft penalty | 5,530 (5,110–5,570) | 7,060 (6,320–8,020) | 4,285 (4,130–4,970) |
| Generations, about | 72,000 | 41,000 | 21,000 |

- No run has a hard violation, at any size.
- **CP-SAT is the better method on the small sets:** it proves the best possible result in seconds. Twice the sections took about 11 times as long, and for the full term 10 minutes were not enough for a proof.
- **The GA is the better method on the full term** within the time limit, by its median penalty and by the runs that meet A1 to A6. On the small sets it stays 1 to 10 % above the best possible penalty (37 sections), or ends up to 16 % above it or with one section more without an instructor (75 sections). It cannot know that it is close, so it always uses the whole time.
- The GA run with the penalty 6,320 is not better than CP-SAT: it leaves 2 sections without an instructor instead of 1, and that counts first (FR-058).
- **Limits:** three sizes of one term, and 3 runs per solver on the small sets. The sets are made from real data but are not real terms. The sections without an instructor come from the small group of people, not from the solvers: CP-SAT proved that they can't be avoided. Penalties of different sizes must not be compared with each other, only the two solvers at the same size.

**B5, second term:** Fall 2025/26 with 146 sections, 1 run per solver, on a copy of the database. Report: `Benchmark/Results/B5_Fall2025-26/`. **Assumption:** the eligibility list of Fall 2026/27 is used, because none exists for this term. There are no form answers either, so A3 and A4 are not available. (The report prints 0 for A4 and "0 of 1 passed"; both only mean that the answers are missing.)

| | Manual timetable | CP-SAT | GA |
|---|---|---|---|
| A1 Hard violations | 33 | 0 | 0 |
| A2 Double bookings | 8 | 0 | 0 |
| A5 Sections without an instructor | 24 | 4 | 4 |
| A6 Seconds | — | 598.6 | 598.0 |
| Total soft penalty | 24,300 | 5,230 | 5,190 |

Four sections stay without an instructor. For three of them this can't be avoided with this list: nobody is eligible for BI (1 section) and SSDD (2 sections). The fourth is in DB Prog.: the only eligible person already teaches the maximum of 4 sections, partly in other courses.

**Code after the benchmark:** on 16-12-2026 three rule checks were corrected (D-69). They don't change this data: the manual draft still has 12 hard violations, and an automatic test shows that the GA gives exactly the same timetable for the same seed.

## 7. Differences from the specification

| Topic | Code on `main` | State |
|---|---|---|
| A classroom section needs a hall (HC-028) | The evaluator reports a classroom section without a hall, or with a deactivated one | solved on 16-12-2026 (D-69) |
| Deactivated hall or instructor | Reported as a hard violation (HC-028, HC-009), so such a version can't be submitted or published | solved on 16-12-2026 (D-69) |
| Cost of an unassigned section | 1,000,000 and 10,000,000 are technical values and are now described in §16 of the specification | solved on 16-12-2026 |
| HC-006 unavailable times | The administrator enters them on the Instructors page | solved on 16-12-2026 (D-69) |
| Switching off a hard rule in a template (FR-054) | Not possible on purpose: hard rules are always on. The specification now says so | solved on 16-12-2026 |
| Explanation when there is no solution (FR-037) | General message only | future work (D-69) |
