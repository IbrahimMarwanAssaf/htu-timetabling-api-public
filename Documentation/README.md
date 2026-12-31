# Technical documentation

Facts, diagrams and short explanations about the finished system, as material for the Capstone 2 report. Everything was taken from the code, the specification (v1.19) and the development log on 15-12-2026. Where code and specification differ, each file says so in its own section.

University data, instructor names and the project's internal documents are not in this repository.

## Contents

| File | Content | Useful for (criteria) |
|---|---|---|
| [Architecture.md](Architecture.md) | Components, layers of backend and frontend, login and security | P4, M3 |
| [Data_Model.md](Data_Model.md) | ER diagrams of all 35 tables, meaning of tables and values | P4, M3 |
| [Processes.md](Processes.md) | Import, optimisation run, manual move, approval workflow | P4, M3 |
| [Solvers.md](Solvers.md) | Evaluator, CP-SAT, genetic algorithm | P4, M3, M4 |
| [AI_Assistant.md](AI_Assistant.md) | AI assistant: what is sent and never sent, settings, limits | P4, M3 |
| [Testing.md](Testing.md) | Test levels, commands, validation plan, limits | M5, D2, D3 |
| [Implementation_Stages.md](Implementation_Stages.md) | Stages with dates, changes, problems, next steps | P5, M6 |

Together the files support the documentation portfolio (M7).

## Diagrams

Every diagram exists twice:

- as an SVG picture in `diagrams/`, for Word and print (Word: Insert → Pictures)
- as Mermaid text in the Markdown file, folded under the picture

| Topic | Pictures |
|---|---|
| Architecture | `architecture-overview`, `architecture-backend-layers`, `architecture-frontend` |
| Data model | `data-overview`, `data-1-courses-halls`, `data-2-instructors`, `data-3-terms-offering`, `data-4-versions-runs`, `data-5-accounts`, `data-6-removed-items` |
| Processes | `process-import`, `process-run`, `process-run-states`, `process-move`, `process-approval` |
| Solvers | `solver-overview`, `solver-evaluator`, `solver-cpsat`, `solver-ga` |
| Testing and stages | `testing-levels`, `stages` |

Do not edit the pictures or the Mermaid text by hand. Both come from the scripts in `diagrams/_build/`. After a change there, or after a new database migration, run this in the main folder of the repository:

```powershell
python Documentation/diagrams/_build/build.py
```

The script needs only Python. It reads the tables from the EF Core model and reports texts that do not fit or overlap.

## Short words

| Word | Meaning |
|---|---|
| Hard rule (HC) | A rule that must be met |
| Soft goal (SC) | A wish with a weight; the fewer points, the better |
| Hint | A timetable the solver starts from |
| Version | One saved timetable of a term |
| Clash group | Courses of one program, plan and year |
| Placeholder | A section taught by another school, with an agreed or free time |
| Template | A saved set of switched-on rules and their weights |
