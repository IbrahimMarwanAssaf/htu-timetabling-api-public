# Testing and validation

What is tested, how to run it, how the result is accepted, and what the tests cannot show.

All tests were run on `main` on 16-12-2026 and passed: 317 backend tests, 106 frontend tests and 9 tests of the independent check. The numbers below come from these runs.

## 1. Levels

![Levels of testing](diagrams/testing-levels.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart BT
    e["Acceptance: benchmark on real data<br/>A1-A6 for both solvers, supporting checks B1-B5"]
    e2["benchmark command<br/>results in Solvers.md"]
    d["Independent check<br/>Python script that counts the rules again from an exported file"]
    d2["Python unittest<br/>9 tests of the script itself"]
    c["Integration: API + database<br/>import, export, endpoints, roles, runs, workflow"]
    c2["xUnit + PostgreSQL<br/>175 cases"]
    b["Component: evaluator and solvers<br/>the rules one by one, both solvers on small random problems, recorded timetables"]
    b2["xUnit<br/>135 cases"]
    a["Unit: logic without a server<br/>clash groups in C#, page logic in TypeScript"]
    a2["xUnit 7 cases<br/>Node test runner 106 tests"]
    e -.-> e2
    d -.-> d2
    c -.-> c2
    b -.-> b2
    a -.-> a2
    a --> b
    b --> c
    c --> d
    d --> e
```

</details>

| Level | Where | Test methods | Cases | Needs |
|---|---|---|---|---|
| Unit, C# | `Timetabling.Domain.Tests` | 1 | 7 | nothing |
| Component, C# | `Timetabling.Solver.Tests` | 78 | 135 | nothing |
| Integration, C# | `Timetabling.Api.Tests` | 119 | 175 | PostgreSQL for 127 of the cases |
| **Backend together** | | **198** | **317** | |
| Unit, TypeScript | frontend, `src/domain` and `src/services` (23 files) | 106 | 106 | Node.js |
| Independent check, Python | `Benchmark/independent_check` | 9 | 9 | Python |

One test method can run with several inputs; each input is one case.

### What the main groups check

| Group | Examples |
|---|---|
| Evaluator | Small timetables with a known mistake, rule by rule: the right rule must report it |
| CP-SAT and evaluator agree | On small random problems, the cost of CP-SAT is the same as the count of the evaluator |
| Genetic algorithm | Same seed gives the same result; locks are kept |
| Few changes | A run from a version counts every changed time, hall and instructor (SC-013) |
| Recorded timetables | Saved results must keep their score, so an unwanted change of a rule is noticed |
| Import | The import gives the same data as the benchmark input file; a second import does not overwrite edits |
| Export | An exported workbook can be read by the importer again |
| Endpoints | Right answers and error codes, also for wrong input |
| Roles | Each role sees and changes only what it may |
| Workflow | Allowed and refused steps, and two changes at the same time |
| Frontend | Filters, reports, page access, texts, requests to the server and their errors |

## 2. How to run the tests

Backend, without a database (190 cases run, the other 127 are skipped):

```powershell
cd htu-timetabling-api
dotnet test
```

For all 317 cases, start the project's PostgreSQL container and set the environment variable `HTU_TEST_DB` to the connection string of a **test database**. The database name must end in `_test`. The tests delete and create this database again, so never use the real one. Do not write the connection string into a file of the repository.

If the API is running at the same time, use a separate output folder:

```powershell
dotnet test --artifacts-path artifacts
```

Frontend, in its own repository, folder `frontend`:

```powershell
pnpm test
```

```powershell
pnpm check
```

```powershell
pnpm build
```

`pnpm check` looks for type errors, and `pnpm build` shows that the app can be built.

Independent check, from the main folder of the repository:

```powershell
python -m unittest discover -s Benchmark/independent_check
```

## 3. Validation plan

Tests show that the parts work as written. Validation shows that the result is good enough for the school. It uses the real term Fall 2026/27 and compares with the timetable made by hand (§19.1, D-35).

### Acceptance measures

All six must be met. Targets and the figures of the manual draft are from §19.1.

| # | Measure | Target | Manual draft |
|---|---|---|---|
| A1 | Violations of hard rules | 0 | 12 |
| A2 | Double bookings of instructors | 0 | 4 |
| A3 | Sections in preferred slots | at least 93 % | 93 % |
| A4 | Saturday sections for instructors who said no | below 7 | 7 |
| A5 | Sections without an instructor | below 31 | 31 |
| A6 | Time of a full run | at most 10 minutes | — |

**Plan (D-86):** 10 runs with CP-SAT and 10 with the GA (D-58 planned 5 and 10), each with another seed, 600 seconds, the same snapshot of the data and the template "Benchmark: Saturday 200". The `benchmark` command runs them one after the other and writes a CSV and a report.

### Supporting checks (D-67)

They do not decide the acceptance. They show how much the result can be trusted.

| # | Check | State on 26-12-2026 |
|---|---|---|
| B1 | How many of the 20 runs meet A1 to A6 | done: 14 of 20 (GA 10 of 10, CP-SAT 4 of 10); all were expected, so B1 is not met |
| B2 | Total soft penalty lower than that of the manual draft, shown per goal | done: lower in all 20 runs |
| B3 | A separate Python script counts the rules again from the exported Excel file | done for all 20 timetables of the official benchmark, 18 earlier timetables (including the six of B4) and the 26 files of test 15: the same counts as the evaluator |
| B4 | 3 runs per solver without the manual draft as a hint | done: 1 of 3 runs per solver meets A1 to A6; the Saturday measure is missed by one section in the others, and one run was too long |
| B5 | A second term, Fall 2025/26, with assumed eligibility | done, 1 run per solver |

### Results

All 20 runs finished on 26-12-2026. **The GA met all six measures in 10 of 10 runs, CP-SAT in 4 of 10.** Both reached 0 hard violations, 0 double bookings and 0 sections without an instructor in every run. The six CP-SAT runs missed only the Saturday measure, with 7 sections instead of fewer than 7. In the earlier test of 16-12-2026 CP-SAT passed 3 of 5 runs, and 4 of 5 after it was changed to stop earlier. The tables and the checks B1 to B5 are in [Solvers.md, section 6](Solvers.md#6-benchmark-results).

**Data sizes (NFR-003, RPT-010):** both solvers also ran on synthetic sets of 37 and 75 sections, 3 runs each. CP-SAT proved the best possible timetable in about 3 and 37 seconds; on the full term it could not in 10 minutes, where the GA is better. Table and limits: [Solvers.md, section 6](Solvers.md#6-benchmark-results).

## 4. Why an independent check

The evaluator judges the solvers, and the same team wrote both. A wrong idea about a rule could be in both places and stay hidden. The Python script shares no code with the evaluator. It reads the exported timetable, checks 13 hard rules and counts A2 to A5. Both must give the same numbers.

It cannot check three rules from the exported file: HC-006 (unavailable times), HC-011 (section limits) and HC-014 (locks).

## 5. Limits

- **No automatic tests of the pages.** The frontend tests check logic and requests, not clicks in a browser. The pages were checked by hand.
- **Tests with a database are skipped without `HTU_TEST_DB`.** A green result with skipped tests is not the full result.
- **Real data from one school.** The benchmark uses one term; B5 adds a second one with assumptions.
- **The manual draft is the starting hint** of both solvers. B4 shows the results without it.
- **The Saturday weight of 200 was chosen on the same data** that is used for the benchmark (D-49).
- **The manual draft leaves 31 sections without an instructor,** so goals about instructors are not fully comparable.
- **HC-024** guarantees one clash-free choice of sections per clash group. It does not prove that every student gets a seat, because student numbers are not available.
- **Not tested:** many users at the same time, and long-term operation. No such test is in the code.
