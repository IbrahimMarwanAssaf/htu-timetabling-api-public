# Stages of the implementation

What was built when. Dates and times come from the Git history of both repositories and from `DEVELOPMENT_LOG.md`. The state is 16-12-2026.

## 1. Overview

Green stages are finished, the yellow one is running, the grey ones are planned.

![Stages of the implementation](diagrams/stages.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    s1["1  Specification<br/>29-11 to 14-12-2026: drafts 0.1 and 0.2, version 1.0 approved"]
    s2["2  Data model and import<br/>14-12: entities, database, import of the workbooks"]
    s3["3  Evaluator and solvers<br/>14-12: shared evaluator, CP-SAT, genetic algorithm"]
    s4["4  Runs, export, moves, login<br/>14-12: queue, Excel file, locks, management endpoints, accounts"]
    s5["5  Workflow and screens<br/>15-12: approval, new terms, management and report pages"]
    s6["6  Change requests<br/>15-12: small changes after publication, placeholders, Bootcamp"]
    s7["7  Checks and benchmark<br/>15 and 16-12: demo, independent check, benchmark, corrections"]
    s8["8  Integration and report<br/>planned to 26-12: results, rehearsal"]
    s9["9  Submission<br/>27-12-2026"]
    s1 --> s2
    s2 --> s3
    s3 --> s4
    s4 --> s5
    s5 --> s6
    s6 --> s7
    s7 -.-> s8
    s8 -.-> s9
```

</details>

The order follows the delivery order agreed in `SIGN_OFF_BRIEF.md` §7: data model and import, management screens, evaluator, CP-SAT, genetic algorithm, workflow and publication. In practice the management screens came after the solvers, because the solvers were the larger risk for the deadline.

## 2. Stages

| # | Stage | Date | Result | Main IDs |
|---|---|---|---|---|
| 0 | Frontend prototype | 18-11-2026 | First version of the React app (first commit of the frontend repository) | — |
| 1 | Specification | 29-11 to 14-12-2026 | Draft 0.1 (29-11), 0.2 with study plans and owner's answers (01-12), 0.3 and 1.0 (14-12). Approved by the owner for development on 14-12. | D-01 to D-42 |
| 2 | Data model and import | 14-12, 13:28–14:43 | Solution with four projects, entities, first migration, import of the workbooks and the form, first read endpoints | D-36, FR-020 |
| 3a | Shared evaluator | 14-12, 14:52–15:01 | Hard rules and soft goals; the manual draft is scored as baseline | NFR-006, D-47 |
| 3b | CP-SAT | 14-12, 15:04 | Solver with the same rules as the evaluator | D-36 |
| 3c | Genetic algorithm | 14-12, 15:28 | Second solver behind the same interface | FR-031 |
| 4a | Frontend connected | 14-12, 15:17–16:15 | Real data in the app; runs, versions and Excel download on the pages | FE-01 to FE-04, FE-10, FE-13 |
| 4b | Background runs | 14-12, 16:04 | Queue, progress, cancel, acceptance measures | FR-060 |
| 4c | Excel export | 14-12, 16:06 | Workbook with five sheets | FR-047 |
| 4d | Moves, locks, copies | 14-12, 16:17–16:27 | Manual moves with validation; editing only in drafts | FR-035, FR-036, D-50 |
| 4e | Management endpoints | 14-12, 16:25–16:48 | Change reference data, offering and templates; a second import keeps the edits | D-52 |
| 4f | Local login | 14-12, 16:43 | Accounts, roles, protection of the endpoints | FR-001, D-32 |
| 5a | Stronger GA, benchmark command | 15-12, 10:40–11:52 | Repeatable GA, better moves, several seeds, report files | RPT-009, D-58 |
| 5b | Approval workflow | 15-12, 10:45–11:29 | Submit, return, approve, publish, history, rights per role | D-51, D-54, D-57 |
| 5c | New terms | 15-12, 10:41–11:44 | Create a term and take over last year's offering | FR-050, D-55, D-56 |
| 5d | Management, move and workflow pages | 15-12, from 10:35 | Pages for instructors, reference data, offering, templates, accounts and manual moves | FE-05 to FE-08, FE-11, FE-12, FE-16 |
| — | Meeting with the supervisor | 15-12, after 12:00 | Verbal agreement to specification changes 1.1 to 1.11 | D-63 |
| 6a | Requests after the meeting | 15-12, 13:39–14:30 | Few changes when re-optimising, comparison for the Dean, published timetable by program and year, reports page | D-59 to D-62 |
| 6b | Other schools and Bootcamp | 15-12, 14:39–17:11 | Placeholder sections, Bootcamp patterns, their place in the soft goals | HC-027, HC-029, D-65, D-66 |
| 7 | Checks and benchmark | 15-12, 15:50 to 16-12, 04:33 | Demo copy, independent check script, option without hint, benchmark with 15 runs, checks B1 to B5 | D-58, D-67, D-68 |
| 8 | Corrections after the checks | 16-12, night | Final check of missing halls and deactivated people, unavailable times, arrow keys in the timetable, all roles tried in the browser | D-69, HC-006, HC-009, HC-028 |

## 3. Changes of the specification during development

Changes were not made silently: each got a decision number and a new version of the specification.

| Versions | Date | Reason |
|---|---|---|
| 1.1 to 1.9 | 14-12-2026 | Questions that came up while building: clash groups, units of the soft goals, benchmark template, editing, workflow, second import, login |
| 1.10 to 1.13 | 15-12-2026 | New terms, rights, number of benchmark runs, owner's answers after the supervisor meeting |
| 1.14 to 1.18 | 15-12-2026 | Scope of the sign-off, cost per change, placeholders, supporting checks, halls of online sections |
| 1.19 | 16-12-2026 | The text describes what is built; functions that were not built are named as future work |

## 4. Problems on the way

| Problem | What was done |
|---|---|
| Measures A3 and A4 were wrong if a template switched a goal off; found with the new Reports page | Fixed on 15-12: they are counted from the rules themselves |
| Several developers' sessions worked at the same time | Each worked on its own branch; a branch was merged only after build and tests |
| Benchmark started on battery power | The three runs concerned are kept in a separate folder and repeated on mains power |
| The computer froze during the sixth benchmark run (after 16:40) | Finished runs were saved; the command continues with the missing ones |

## 5. State and next steps

**Finished on 16-12-2026:** the benchmark with its supporting checks, the tests for the rights of every role, the check of all pages with keyboard and phone width, and the check of the specification row by row.

**Open until the deadline on 27-12-2026:**

| Planned | Step |
|---|---|
| 25-12 | Integration of frontend and backend, corrections |
| 26-12 | Final figures for the report, rehearsal of the demo |
| 27-12 | Submission |
| open date | Written sign-off; real data for courses of other schools |

**Agreed as future work (D-43):** PDF export, form for instructors inside the system, upload page for Excel files, and other points of the decision.
