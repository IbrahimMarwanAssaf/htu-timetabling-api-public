# Placeholder events and Bootcamp patterns (HC-027, HC-029, FR-056)

Placeholder events are courses that other schools teach to SCI students: English, Arabic, Military Sciences, maths, Entrepreneurship Bootcamp, Leadership Camp (D-09). SCI doesn't staff them, but the students must be able to attend them, so they take part in the student clash rule.

## 1. Design

**How a placeholder is stored.** It is an ordinary course group with the flag `is_placeholder`, offered in a term with ordinary sections. Everything that already works by section keeps working: clash groups, versions, copies, locks, re-optimisation and change counts. What is new:

| Where | New | Meaning |
|---|---|---|
| `course_groups` | `is_placeholder`, `is_bootcamp` | Both `false` for every existing course. The database allows `is_bootcamp` only together with `is_placeholder` and 2-slot meetings (D-06). |
| `placeholder_events` | one row per section, only when there is something to store | Agreed time (day pattern, slot, and for Bootcamp the session slot) and assigned hall. No row, or no time = the system proposes the time. |
| `day_patterns` | `session_day` and two rows: `SUN/WED+TUE`, `MON/THU+SAT` | The two Bootcamp patterns (HC-027), allowed in Fall, Spring and Summer (D-65; migration `BootcampInSummer`). `session_day` is 0 for the existing six patterns. |
| `assignments` | `session_slot` | The slot of the Bootcamp 1-hour session. Empty for every other section. |

**How it is placed.** A placement was "one day pattern, one start slot, one hall, one instructor". Bootcamp needs a second slot, because its session can be at another time than its 3-hour blocks. So a placement got one optional part, the session slot. A Bootcamp time option is therefore *pattern + start of the blocks + slot of the session*: 2 × 5 × 6 = 60 options. CP-SAT, the GA and the manual-move check take these options from the same shared list (`Domains`).

**What each rule does with a placeholder**

| Rule | Placeholder |
|---|---|
| HC-024, HC-030 student clashes | Counts like any other course of its clash groups: the students need one clash-free choice of sections that includes it. |
| HC-027 | Bootcamp uses one of its two patterns and has a session slot; no other course may use them. |
| HC-029 | Never an instructor. A hall only if it is the assigned one. |
| HC-014 locks | An agreed time is locked: the solvers keep it and a manual move of it is refused. A proposed time can be locked in a version like any other (D-27). |
| HC-002 hall clash, HC-008 scheduled once, HC-012/HC-013 day patterns and slots | As for every section. |
| HC-004 capacity | Only when the number of students was entered; an unknown size is never guessed. |
| HC-011 limits 22/24 | Not applied: they are SCI's own limits (D-20). |
| A3, A4, A5, loads (HC-010, SC-011, SC-022) | Never counted: there is no instructor. |
| SC-013 change counts (D-59) | A changed time or hall counts, so a time under discussion with another school isn't moved without reason. |
| SC-014 avoid 16:00–17:30 | Only a time the system proposes, also if it was locked later. An agreed time never counts. A Bootcamp costs one unit if a 3-hour block or its 1-hour session is in that slot, and never more than one (D-66). |
| SC-018 year-4 courses never clash | Every placeholder of a year-4 clash group, agreed or proposed, as if it were a required course. Two courses that always clash also break HC-024, so this penalty only appears in timetables that aren't valid. |
| SC-019 at most two day pairs | Every placeholder of the clash group, agreed or proposed. A Bootcamp counts as one day pair, that of its 3-hour blocks (SUN/WED or MON/THU), in Summer too. Its session day is free, but the session still blocks its slot: the choice must be clash-free including it (D-66). |
| Other soft goals (SC-001, SC-002, SC-009, SC-023, …) | Not applied (D-65). There is no Saturday goal for placeholders. |

**Why existing rows and placements are not affected.** Every new column is empty or `false` for existing rows, and nothing is rewritten. Without a placeholder in the term, the solvers receive the same input as before: the two Bootcamp patterns are handed to them only when a Bootcamp is offered, and ordinary courses never get them as an option. The GA also draws the same random numbers, so one seed gives the same timetable before and after.

## 2. Entering the data

Placeholders are entered with a file and a command, not through a screen (D-43). The file format is shown in [`placeholders.sample.json`](placeholders.sample.json), whose content is **Sample data**: every course, time, group and hall in it is invented.

1. Copy the sample file and replace its content with what the other schools confirmed. Set `sampleData` to `false`.
2. Run, from `htu-timetabling-api/`:

   ```
   dotnet run --project src/Timetabling.Api -- placeholders "Fall 2026/27" <file.json>
   ```
3. Optimise again. Versions made before have no time for the new sections and show them as "not scheduled" (HC-008), as for any newly added section.

The database must have the migration `PlaceholderEvents` first, and for a Bootcamp in Summer also `BootcampInSummer`. The command doesn't run migrations.

| Field | Meaning |
|---|---|
| `label`, `title`, `codes` | As for any course. The label can't be one of SCI's own courses. `codes` may be left out. |
| `mode` | `Agreed`: every section has an `agreed` time, which is locked. `Proposed`: no section has one; the system proposes the times (D-09). |
| `meetingSlots` | 1 = 90 minutes, 2 = 3-hour block. |
| `bootcamp` | `true` for Bootcamp: `meetingSlots` is 2, `days` is `SUN/WED+TUE` or `MON/THU+SAT`, and `sessionSlot` is the slot of the 1-hour session. |
| `groups` | The student groups that take the course: program, plan version, year level. |
| `sections` | `number`; `size` if it is known; `hall` only if an SCI hall is assigned. |

**Checks.** The whole file is checked first. If anything is wrong, all problems are listed and nothing is entered. A file marked `sampleData: true` is refused unless `--allow-sample` is given, which is meant for a trial database.

**Running it again (D-52).** Only missing things are added: new courses, a time that wasn't agreed before, a hall that wasn't assigned before. Every other difference is listed and the stored value is kept. `--replace` makes the file's values win, for example when a school changes an agreed time. It never deletes a section; that is done on the Offering screen. A placeholder the administrator removed from the term isn't brought back, unless `--replace` is given.

**University import.** Importing `SourceData` again leaves placeholders and their clash groups alone.

### Estimate from the study plans (D-79)

Until the other schools send their real data (D-78), an **estimate** can be shown in a separate term:

```
dotnet run --project src/Timetabling.Api -- add-placeholder-estimate ["Fall 2026/27"] ["Fall 2026/27 with other schools (estimate)"] [--dry-run | --rebuild]
```

- It copies the source term to a new term with the same kind and year (offering, form answers, unavailable times, term eligibility, removals and the imported draft as a Draft). The source term is only read.
- It adds the Fall other-school courses of the study plans (`PlaceholderEstimator.Fall2026`) through the same importer, with times **proposed** by the system. Each title starts with *Estimate (D-79)*, each label ends with *(est.)*.
- Number of sections (D-79, spec v1.31): for each program sharing the course, the required SCI course with the largest section count in the same plan semester of the source term; the estimate is the sum of these SCI courses, each counted once even when several programs share it; a course shared with FoC takes FoC's count. A case this rule doesn't cover stops the command, and nothing is written.
- Running it again keeps the copy and adds only what is missing. `--dry-run` prints the estimate only. `--rebuild` deletes the existing copy (its versions, runs, offering and term data; never the source term, and not if another term refers to it) and makes it again.
- The derivation and the figures: `Analysis/Placeholder_Estimate_Fall2026-27.md`.

## 3. Where placeholders appear

| Place | Placeholder |
|---|---|
| Assignments of a version | Included, with `isPlaceholder` and, for Bootcamp, `sessionSlot`. |
| Manual move | A proposed time can be moved and locked. An agreed time, the hall and the instructor can't be changed there (422 with HC-014 or HC-029). |
| Copy, locks, re-optimise, change counts | Work as for every section; the session slot is part of the time. |
| Submitting a version | Never in the list of unassigned sections. |
| Published timetable by program and year | Included, because students attend them. |
| Offering screen | Included, with the agreed time and hall. Left out of "courses without instructors". |
| New term | The courses and the number of sections are copied. Agreed times and halls are not: they belong to one term. |
| Excel, sheet Main (halls) | Only with an assigned hall. A Bootcamp session has its day in the cell, for example "Camp 1 (TUE)". In Summer no pattern has both MON and THU, so those 3-hour blocks are shown by day too: "Camp 1 (MON)" and "Camp 1 (THU)". |
| Excel, Sections and Programs | Included, with "(other school)" as the instructor. |
| Excel, Instructors | Left out. |

## 4. Decisions of the owner (D-65 and D-66, 15-12-2026)

| Question | Decision | Built? |
|---|---|---|
| Do soft goals apply to placeholders? | SC-018 and SC-019 yes; SC-014 only for proposed times; SC-013 as before; no others, no Saturday goal. | Yes |
| How does a Bootcamp count in SC-014 and SC-019? | SC-014: one unit in total if a 3-hour block or the session is at 16:00–17:30 (proposed times only). SC-019: one day pair, that of its blocks; the session day is free (D-66). | Yes |
| Can Bootcamp run in Summer? | Yes, with the same two patterns as in Fall and Spring. | Yes |
| Does an elective placeholder count in the student clash rule? | Yes (HC-030). | Yes |
| Are there other forms than a day pair or Bootcamp? | No. | Yes |
| Does the system decide the number of sections? | No, the administrator gives it. | Yes |
| May a hall be assigned with a manual move? | No, only in the file. | Yes |
| Do agreed times carry over to a new term? | No. | Yes |
| How long is the 1-hour Bootcamp session in the timetable and the hall report? | The whole 90-minute slot. | Yes |
