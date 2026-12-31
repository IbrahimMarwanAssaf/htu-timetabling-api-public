# Data model

The database has 35 tables: 28 of the system itself and 7 of ASP.NET Core Identity for accounts. They were built step by step in 13 migrations. The tables, columns, types and keys in the pictures are read by a script from the EF Core model (`TimetablingDbContextModelSnapshot.cs`, 15-12-2026), so they match the code.

## How to read the pictures

- **PK** is the primary key, **FK** a foreign key. A `?` after the type means the value may be empty.
- `1`, `0..1` and `*` at the line ends mean "exactly one", "none or one" and "any number".
- `to terms` in the type column means: this foreign key points to the table `terms`, which is in another picture.
- Columns are in alphabetical order after the key, as in the EF Core file.
- Choices such as status or rank are saved as numbers. Their meaning is in section 8.

## 1. Overview

The overview shows only the most important tables. An arrow points from the table with the foreign key to the table it needs. Versions and runs also point to their term.

![The main tables and how they are connected](diagrams/data-overview.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart BT
    terms["terms<br/>one semester, e.g. Fall 2026/27"]
    offerings["offerings<br/>a course taught in a term"]
    course_groups["course_groups<br/>a course with all its codes"]
    eligibilities["eligibilities<br/>who may teach what"]
    sections["sections<br/>the items to schedule"]
    instructors["instructors<br/>name, rank, limits"]
    assignments["assignments<br/>time, hall, instructor, locks"]
    halls["halls<br/>capacity, computers"]
    users["users<br/>local accounts with a role"]
    timetable_versions["timetable_versions<br/>a saved timetable with a status"]
    runs["runs<br/>one solver run, its settings"]
    offerings --> terms
    offerings --> course_groups
    sections --> offerings
    eligibilities --> course_groups
    eligibilities --> instructors
    assignments --> sections
    assignments --> instructors
    assignments --> halls
    assignments --> timetable_versions
    users --> instructors
    timetable_versions --> runs
```

</details>

The main idea: a **term** has an **offering**, an offering has **sections**, and a **timetable version** gives every section one **assignment** with time, hall and instructor. Several versions of the same term can exist next to each other.

## 2. Courses, study plans, clash groups and halls

![Courses, plans, clash groups and halls](diagrams/data-1-courses-halls.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
erDiagram
    course_codes {
        int id PK
        text code
        int course_group_id FK
    }
    plan_courses {
        int id PK
        int course_group_id FK
        bool is_elective
        int plan
        int program
        text semester
        int year_level
    }
    clash_groups {
        int id PK
        text name
        int plan
        int program
        int year_level
    }
    course_groups {
        int id PK
        bool is_bootcamp
        bool is_online
        bool is_placeholder
        bool is_timetabled
        text label
        int meeting_slots
        bool needs_computers
        int pearson
        int section_limit
        text title
    }
    clash_group_course {
        int clash_group_id PK, FK
        int courses_id PK, FK
    }
    course_group_fixed_hall {
        int course_group_id PK, FK
        int fixed_halls_id PK, FK
    }
    halls {
        int id PK
        int capacity
        text code
        text equipment "nullable"
        bool has_computers
        bool is_active
    }
    hall_aliases {
        int id PK
        text alias
        int hall_id FK
    }
    course_groups ||--o{ course_codes : course_group_id
    halls ||--o{ hall_aliases : hall_id
    course_groups ||--o{ plan_courses : course_group_id
    clash_groups ||--o{ clash_group_course : clash_group_id
    course_groups ||--o{ clash_group_course : courses_id
    course_groups ||--o{ course_group_fixed_hall : course_group_id
    halls ||--o{ course_group_fixed_hall : fixed_halls_id
```

</details>

| Table | Meaning |
|---|---|
| `course_groups` | One course as it is timetabled. A course can have several codes (2022 and 2026 plan) but is taught together. Holds the section limit and whether it needs computers, is online, is a placeholder (taught by another school) or a Bootcamp. |
| `course_codes` | The codes of a course group. A code is not unique in this table. |
| `plan_courses` | Where a course stands in a study plan: program, plan, year, semester, elective or not |
| `clash_groups`, `clash_group_course` | Courses of one program, plan and year. Their students must have at least one choice of sections without a clash (HC-024). |
| `halls`, `hall_aliases` | Halls with capacity and equipment, and the other spellings found in the workbooks |
| `course_group_fixed_hall` | The halls a course must use, if it has fixed halls (HC-021, HC-022) |

`meeting_slots` is 1 for normal courses and 2 for courses with a 3-hour block (D-39). The database checks that a Bootcamp is also a placeholder with 2 slots.

## 3. Instructors, preferences and eligibility

![Instructors, preferences and eligibility](diagrams/data-2-instructors.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
erDiagram
    instructor_preferences {
        int id PK
        int carried_from_term_id FK "to terms, nullable"
        int instructor_id FK
        bool ok_with_saturday
        int_array preferred_slots
        int priority
        int term_id FK "to terms"
        text provenance "4 columns - file, sheet, cell, time"
    }
    instructor_unavailabilities {
        int id PK
        bool approved
        int day
        int instructor_id FK
        int slot_index
        int term_id FK "to terms"
    }
    instructors {
        int id PK
        bool available_in_summer
        bool is_active
        int max_sections_override "nullable"
        int max_subjects_override "nullable"
        int min_sections_override "nullable"
        text name
        int rank
        int summer_availability_source "nullable"
    }
    instructor_aliases {
        int id PK
        text alias
        int instructor_id FK
    }
    rank_limits {
        int rank PK
        int max_sections
        int max_subjects
    }
    eligibilities {
        int id PK
        int carried_from_term_id FK "to terms, nullable"
        int course_group_id FK "to course_groups"
        int instructor_id FK
        int source
        int term_id FK "to terms, nullable"
    }
    eligibility_choices {
        int id PK
        bool allowed
        int course_group_id FK "to course_groups"
        int instructor_id FK
        timestamptz made_at
        text made_by "nullable"
        int term_id FK "to terms"
    }
    instructors ||--o{ eligibilities : instructor_id
    instructors ||--o{ eligibility_choices : instructor_id
    instructors ||--o{ instructor_aliases : instructor_id
    instructors ||--o{ instructor_preferences : instructor_id
    instructors ||--o{ instructor_unavailabilities : instructor_id
```

</details>

| Table | Meaning |
|---|---|
| `instructors`, `instructor_aliases` | Instructor with rank, active flag and Summer availability, and other spellings of the name |
| `rank_limits` | Most sections and most subjects per rank (HC-010). It has no foreign key: `instructors.rank` holds the same number. |
| `instructor_preferences` | Form answers for one term: preferred slots, Saturday, what matters more (time or course). One row per instructor and term. |
| `instructor_unavailabilities` | Times an instructor cannot teach (HC-006). The administrator enters them per term on the Instructors page (D-69). |
| `eligibilities` | Who may teach which course, and why: ticked in the form, taught before, or allowed by the administrator (D-23) |
| `eligibility_choices` | The administrator's own decision for one instructor, course and term: allowed or removed (D-61) |

The three `..._override` columns in `instructors` replace the limits of the rank for one person. `carried_from_term_id` shows that a row was copied from an earlier term when a new term started (D-55).

## 4. Terms, offering, sections and time

![Terms, offering, sections and time](diagrams/data-3-terms-offering.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
erDiagram
    terms {
        int id PK
        int academic_year_start
        int kind
        text name
    }
    time_slots {
        int index PK
        time end
        bool is_overflow
        time start
    }
    offerings {
        int id PK
        int course_group_id FK "to course_groups"
        int term_id FK
    }
    day_patterns {
        int id PK
        text code
        int days
        bool for_fall_spring
        bool for_summer
        int session_day
    }
    sections {
        int id PK
        int capacity_override
        int number
        int offering_id FK
        int planning_size "nullable"
        text provenance "4 columns - file, sheet, cell, time"
    }
    placeholder_events {
        int section_id PK, FK
        int day_pattern_id FK "nullable"
        int hall_id FK "to halls, nullable"
        int session_slot "nullable"
        int start_slot "nullable"
    }
    terms ||--o{ offerings : term_id
    day_patterns |o--o{ placeholder_events : day_pattern_id
    sections ||--o| placeholder_events : section_id
    offerings ||--o{ sections : offering_id
```

</details>

| Table | Meaning |
|---|---|
| `terms` | Fall, Spring or Summer of one academic year |
| `offerings` | A course group taught in a term; each pair exists only once |
| `sections` | The numbered sections of an offering, with the planned size and 0 to 2 extra seats (D-20) |
| `placeholder_events` | Agreed time and hall of a section that another school teaches (HC-029); all parts may be empty |
| `day_patterns` | Allowed combinations of days, e.g. Sunday and Wednesday. Flags show if they are for Fall/Spring or for Summer (HC-012). The two Bootcamp patterns are for all terms (HC-027, D-65). |
| `time_slots` | The six time slots of a day. The sixth is the overflow slot. |

`start_slot` and `session_slot` are plain numbers from 1 to 6. The database checks the range; there is no foreign key to `time_slots`. `session_slot` is only for the 1-hour session of a Bootcamp (HC-027).

The `provenance_*` columns (file, sheet, cell, import time) show where an imported row came from (DATA-003). They exist for `sections` and `instructor_preferences`.

## 5. Timetable versions, runs and constraint templates

![Timetable versions, runs and constraint templates](diagrams/data-4-versions-runs.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
erDiagram
    assignments {
        bigint id PK
        int day_pattern_id FK "to day_patterns"
        int hall_id FK "to halls, nullable"
        int instructor_id FK "to instructors, nullable"
        bool lock_hall
        bool lock_instructor
        bool lock_time
        int section_id FK "to sections"
        int session_slot "nullable"
        int start_slot
        uuid version_id FK
    }
    version_status_changes {
        bigint id PK
        timestamptz changed_at
        text changed_by
        text comment "nullable"
        int from_status
        int to_status
        uuid version_id FK
    }
    timetable_versions {
        uuid id PK
        uuid copied_from_version_id FK "nullable"
        timestamptz created_at
        text name
        int origin
        uuid run_id FK "nullable"
        int status
        int term_id FK "to terms"
    }
    constraint_templates {
        int id PK
        bool is_default
        text name
    }
    rule_settings {
        int id PK
        bool enabled
        text rule_id
        int template_id FK
        int weight "nullable"
    }
    runs {
        uuid id PK
        uuid base_version_id FK "nullable"
        bigint bound "nullable"
        int change_weight "nullable"
        timestamptz created_at
        double elapsed_seconds "nullable"
        int engine
        text engine_detail "nullable"
        text error_message "nullable"
        double eta_seconds "nullable"
        timestamptz finished_at "nullable"
        bigint objective "nullable"
        int seed
        int solutions_found
        text solver_status "nullable"
        timestamptz started_at "nullable"
        int status
        int template_id FK "nullable"
        int term_id FK "to terms"
        int time_limit_seconds
        double wall_seconds "nullable"
        int workers
    }
    timetable_versions ||--o{ assignments : version_id
    constraint_templates ||--o{ rule_settings : template_id
    timetable_versions |o--o{ runs : base_version_id
    constraint_templates |o--o{ runs : template_id
    timetable_versions |o--o{ timetable_versions : copied_from_version_id
    runs |o--o| timetable_versions : run_id
    timetable_versions ||--o{ version_status_changes : version_id
```

</details>

| Table | Meaning |
|---|---|
| `timetable_versions` | One complete timetable of a term with its status and origin (import, manual, CP-SAT, GA) |
| `assignments` | Day pattern, start slot, hall and instructor of one section in one version, and three locks |
| `version_status_changes` | History of the approval: who changed which status, when, with which comment (D-51) |
| `runs` | One optimisation: solver, settings, progress, result and error message. Also the rules and weights it used (`rules`) and a fingerprint of its data (`data_fingerprint`), because both can be edited later (FR-046, NFR-010); empty for runs made before 16-12-2026 |
| `constraint_templates`, `rule_settings` | A named set of rules: which are switched on and with what weight (D-26) |

Important details:

- A hall can be empty for online courses. An instructor can be empty when nobody was found; the system lists such sections.
- A run and its version are connected one to one: `timetable_versions.run_id`. A run without a result has no version.
- `runs.base_version_id` is the version a run started from; `copied_from_version_id` is the source of a manual copy (D-50).
- `change_weight` is the cost per change when a run should change as little as possible (D-64).
- An index in the database allows only **one published version per term**.
- Penalties and violations are **not saved**. The shared evaluator counts them again each time they are shown, so they always fit the current data.

## 6. Accounts and roles

![Local accounts and roles](diagrams/data-5-accounts.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
erDiagram
    user_claims {
        int id PK
        text claim_type "nullable"
        text claim_value "nullable"
        text user_id FK
    }
    user_logins {
        text login_provider PK
        text provider_key PK
        text provider_display_name "nullable"
        text user_id FK
    }
    user_tokens {
        text user_id PK, FK
        text login_provider PK
        text name PK
        text value "nullable"
    }
    users {
        text id PK
        int access_failed_count
        text concurrency_stamp "nullable"
        timestamptz created_at
        text email "nullable"
        bool email_confirmed
        int instructor_id FK "to instructors, nullable"
        bool is_active
        bool lockout_enabled
        timestamptz lockout_end "nullable"
        text normalized_email "nullable"
        text normalized_user_name "nullable"
        text password_hash "nullable"
        text phone_number "nullable"
        bool phone_number_confirmed
        text security_stamp "nullable"
        bool two_factor_enabled
        text user_name "nullable"
    }
    user_roles {
        text user_id PK, FK
        text role_id PK, FK
    }
    roles {
        text id PK
        text concurrency_stamp "nullable"
        text name "nullable"
        text normalized_name "nullable"
    }
    role_claims {
        int id PK
        text claim_type "nullable"
        text claim_value "nullable"
        text role_id FK
    }
    roles ||--o{ role_claims : role_id
    users ||--o{ user_claims : user_id
    users ||--o{ user_logins : user_id
    roles ||--o{ user_roles : role_id
    users ||--o{ user_roles : user_id
    users ||--o{ user_tokens : user_id
```

</details>

These tables come from ASP.NET Core Identity. The system adds three columns to `users`: `instructor_id` (connects an account to one instructor), `is_active` and `created_at`. Passwords are stored only as salted hashes. The four roles Administrator, Dean, Instructor and Student are created by a migration. The tables for claims, external logins and tokens belong to the Identity package.

## 7. Removed import items

![Import items removed by the administrator](diagrams/data-6-removed-items.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
erDiagram
    removed_import_items {
        int id PK
        int carried_from_term_id "nullable"
        text code "nullable"
        int course_group_id FK
        int hall_id "nullable"
        int instructor_id "nullable"
        int kind
        timestamptz removed_at
        text removed_by "nullable"
        int term_id "nullable"
        bool ticked_in_form
    }
    course_groups {
        int id PK
        bool is_bootcamp
        bool is_online
        bool is_placeholder
        bool is_timetabled
        text label
        int meeting_slots
        bool needs_computers
        int pearson
        int section_limit
        text title
    }
    course_groups ||--o{ removed_import_items : course_group_id
```

</details>

When the administrator removes an imported item (a course code, a fixed hall, an eligible course or a placeholder offering), this table remembers it. The next import then skips the item instead of adding it again (D-52). Only `course_group_id` is a foreign key; the other ids are plain numbers.

## 8. Meaning of the saved numbers

| Column | Values |
|---|---|
| `terms.kind` | 1 Fall, 2 Spring, 3 Summer |
| `program` | 1 CS, 2 CYS, 3 DSAI |
| `plan` | 2022, 2026 |
| `course_groups.pearson` | 0 none, 1 HNC, 2 HND |
| `rank` | 1 Professor, 2 Associate Professor, 3 Assistant Professor, 4 Professor of Practice, 5 Lecturer, 6 Instructor, 7 Assistant Instructor |
| `instructor_preferences.priority` | 1 time, 2 course |
| `eligibilities.source` | 1 ticked, 2 taught before, 3 allowed by the administrator |
| `instructors.summer_availability_source` | 1 from the Summer workbook, 2 set by the administrator |
| `timetable_versions.status`, `from_status`, `to_status` | 1 Draft, 2 Under review, 3 Approved, 4 Published, 5 Superseded |
| `timetable_versions.origin` | 1 import, 2 manual, 3 CP-SAT, 4 GA |
| `runs.engine` | 1 CP-SAT, 2 GA |
| `runs.status` | 1 Queued, 2 Running, 3 Completed, 4 Failed, 5 Cancelled |
| `removed_import_items.kind` | 1 course code, 2 fixed hall, 3 eligible course, 4 placeholder offering |
| `day_patterns.days`, `session_day` | sum of Sat 1, Sun 2, Mon 4, Tue 8, Wed 16, Thu 32 |

## 9. Rules kept by the database

| Rule | How |
|---|---|
| No double entries | Unique indexes, e.g. term name, hall code, course group per term, section number per offering, section per version |
| One published version per term | Unique index with the condition "status is Published" |
| Valid values | Checks: capacity and section limit above 0, slots 1 to 6, extra seats 0 to 2, time limit 1 to 600 seconds |
| Agreed time is complete | A placeholder has both a day pattern and a start slot, or neither |
| Deleting | Parts are deleted with their parent (e.g. assignments with their version). If a run, template or source version is deleted, the reference becomes empty. |

## 10. Differences from the specification

- §9.2 and §18.2 of the specification propose one row per weekly **meeting**. The code saves one row per **section**, with a day pattern that covers all its days. This is simpler, because a section has the same slot and hall on all its days.
- The specification also names tables for programs, teaching assistants, hall closures, input snapshots and violations. They were not built. Programs are fixed values in the code.
- FR-046 and NFR-010 ask for the input of a run to be kept. The database keeps the settings of the run (solver, time limit, seed, template), but not a copy of the input data or of the weights at that time. The benchmark command writes weights and a fingerprint of the data into its own report.
- The origin of a row (DATA-003) is saved for two tables only, not for every imported row.
