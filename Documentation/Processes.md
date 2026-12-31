# Processes

The four main processes of the system, read from the code on `main` on 15-12-2026.

## 1. Import of the university files

The import fills the database from the files in `SourceData/` (FR-020). An administrator starts it with a command on the server. The files are only read, never changed.

![Import of the university files](diagrams/process-import.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    start((" "))
    cmd["Command: import, with the SourceData folder<br/>updates the database structure first (migrations)"]
    ref["1  Reference data<br/>course groups, codes, fixed halls, study plans, clash groups"]
    q{"Planned term already saved?"}
    plan["2  Workbook of the planned term<br/>instructors and ranks, offering, sections, manual draft as a version"]
    form["3  Instructor form<br/>preferred slots, Saturday, ticked courses"]
    hist["4  Workbooks of two past terms<br/>who taught what; no new instructors are created"]
    elig["5  Eligibility<br/>taught before, and courses allowed by the administrator"]
    summer["6  Summer availability<br/>set from the last Summer term where it is still unknown"]
    report["Report on the console<br/>counts and the list of issues"]
    finish(((" ")))
    keep["Keep the saved term<br/>its offering and versions are not changed (D-52)"]
    issues["Issue list<br/>unknown label, name or cell: written down with sheet and cell, never guessed"]
    start --> cmd
    cmd --> ref
    ref --> q
    q -->|"no"| plan
    q -->|"yes"| keep
    keep --> form
    plan --> form
    form --> hist
    hist --> elig
    elig --> summer
    summer --> report
    report --> finish
    form -.-> issues
    hist -.-> issues
    plan -.-> issues
    issues -.-> report
```

</details>

- **Nothing is guessed.** If a label or a name is unknown, the importer writes it to the issue list with sheet and cell.
- **It can run again.** It adds what is missing. A term that already has an offering or a version keeps it, so the administrator's work is not overwritten (D-52). Items the administrator removed stay removed.
- **Past terms** (Fall 2025/26 and Summer 2025/26) are read to learn who taught which course. Names that are not known from the planned term are reported, not added.
- The manual draft of the planned term becomes a version with the origin "Import". It is the comparison for the benchmark.

Where code and specification differ: §18.1 plans a separate area where the administrator confirms the data before it is saved, and a saved data-quality report. The code saves directly and prints the report on the console.

## 2. One optimisation run

The administrator chooses term, solver (CP-SAT or GA), constraint template, time limit (1 to 600 seconds) and, if wanted, a version to start from. The run works in the background, so the page stays usable (FR-060).

![One optimisation run](diagrams/process-run.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
sequenceDiagram
    participant B as Browser
    participant A as API controller
    participant D as Database
    participant W as Run worker
    participant S as Solver library
    B->>A: POST /api/runs: term, solver, template, time limit, seed
    A->>A: check settings
    A->>D: save run, status Queued
    A->>W: run id into the queue
    A-->>B: 202 Accepted with the run id
    Note over W: one run at a time
    W->>D: status Running
    D-->>W: term data, weights, starting version with its locks
    W->>S: problem snapshot, time limit, seed, hint
    loop until the solver stops
        S-->>W: progress: best value, time left
        W->>D: save progress every 2 s
        B->>A: GET /api/runs/{id} every 2 s
        A-->>B: status and progress
    end
    opt the administrator cancels
        B->>A: POST /api/runs/{id}/cancel
        A->>W: stop signal
        W->>S: stop, keep the best timetable so far
    end
    S-->>W: timetable and solver status
    alt a timetable was found
        W->>D: new version (Draft) with locks, run Completed or Cancelled
    else no timetable, or an error
        W->>D: run Failed with a message, no version
    end
```

</details>

- **Queue:** only one run works at a time. Others wait.
- **Starting point (hint):** the chosen version, or else the imported manual draft. Locked times, halls and instructors stay as they are.
- **Progress:** the worker saves the best value, the time used and the time left every 2 seconds. The page asks for them every 2 seconds.
- **Result:** a new version with the status Draft. Older versions are never overwritten.
- **Re-optimising with few changes (D-59, D-64):** if a run starts from a version, every changed time, hall or instructor can cost extra, 500 by default.

### Status of a run

![Status of a run](diagrams/process-run-states.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
stateDiagram-v2
    direction LR
    state "Queued" as Queued
    state "Running" as Running
    state "Completed" as Completed
    state "Failed" as Failed
    state "Cancelled" as Cancelled
    [*] --> Queued : new
    Queued --> Running : worker is free
    Running --> Completed : timetable saved
    Running --> Failed : error or no result
    Running --> Cancelled : cancelled - best so far is saved
    Queued --> Cancelled : cancelled before the start
```

</details>

If the server stops during a run, the run is marked as Failed at the next start. Runs that were still waiting go back into the queue. Cancelling a finished run is refused (409).

Where code and specification differ: FR-037 asks for an explanation when no timetable is possible. The code gives a general message, not the exact conflict.

## 3. A manual move with validation

The administrator can change time, hall and instructor of a section in a form or by drag and drop. The server checks the move before and during saving (FR-032, FR-036).

![A manual move with validation](diagrams/process-move.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
sequenceDiagram
    participant B as Browser
    participant A as API controller
    participant D as Database
    participant S as Domains and evaluator
    Note over B: edit form or drag and drop
    B->>A: POST .../assignments/{section}/validate: new time, hall, instructor
    A->>D: read version, section and term data
    alt the version is not a Draft, or it is the imported draft
        A-->>B: 409: cannot be edited, make a copy first
    else a value is never allowed for this section
        A->>S: is the value in the section's domain?
        A-->>B: 422 with the rule ID, e.g. HC-004 hall too small
    else the value is possible
        A->>S: evaluate the timetable before and after the move
        S-->>A: new and solved clashes, change of the penalty
        A-->>B: verdict, nothing is saved
    end
    opt the administrator presses Save
        B->>A: PUT .../assignments/{section}, same data
        A->>S: the same checks again
        A->>D: save in one transaction, version row locked
        A-->>B: saved assignment and verdict
    end
```

</details>

There are two kinds of "not good":

| Kind | Example | What happens |
|---|---|---|
| The value is never allowed for this section | hall too small (HC-004), instructor not eligible (HC-009), wrong day pattern (HC-012) | Refused with the rule ID; it cannot be saved |
| The value collides with other sections | hall or instructor used twice (HC-001, HC-002) | Shown as a new clash; it can be saved, because the next move may solve it |

A draft with hard violations cannot be submitted to the Dean, so a clash between sections does not reach publication.

**Deactivated later:** if a hall or an instructor is deactivated after a version was made, the evaluator reports a hard violation (HC-028 or HC-009). Such a version can no longer be submitted or published until the section is changed.

Only drafts can be edited. The imported draft and all later stages are protected: the administrator first makes a copy with "Copy as Manual draft" (D-50).

## 4. Approval workflow

A timetable is published in fixed steps with two roles (D-30, D-51).

![Approval workflow of a timetable version](diagrams/process-approval.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
stateDiagram-v2
    direction LR
    state "Draft" as Draft
    state "Under review" as UnderReview
    state "Approved" as Approved
    state "Published" as Published
    state "Superseded" as Superseded
    [*] --> Draft
    Draft --> UnderReview : Administrator submits, no hard violation
    UnderReview --> Draft : Dean returns it with a comment
    UnderReview --> Approved : Dean approves
    Approved --> Published : Administrator publishes, hard rules checked again
    Published --> Superseded : a newer version is published
    Superseded --> [*]
```

</details>

| Step | Who | Conditions |
|---|---|---|
| Submit | Administrator | No hard violation. Sections without an instructor are listed. The imported draft cannot be submitted (D-54). |
| Return | Dean | A comment is required. The version becomes a Draft again. |
| Approve | Dean | — |
| Publish | Administrator | Hard rules are checked again. The published version of the term so far becomes Superseded in the same step. |

- Every step is saved with user name, time and comment.
- All other steps are refused (409). Two people cannot change the status at the same time, because the row is locked during the change.
- A published timetable is not edited. A change means: copy, edit, submit, approve and publish again.

### Who sees which version

| Role | Versions |
|---|---|
| Administrator | all |
| Dean | Under review, Approved, Published, Superseded |
| Instructor, Student | Published only |
