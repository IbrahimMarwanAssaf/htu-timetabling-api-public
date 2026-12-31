# Architecture

How the finished system is built and how its parts talk to each other. Everything here was read from the code on `main` on 15-12-2026 (specification v1.18). IDs such as D-36 or FR-047 refer to `PROJECT_SPECIFICATION.md`.

## 1. Components

The system has three running parts: a React app in the browser, one ASP.NET Core process and one PostgreSQL database (D-36). The solvers are not a separate service. They are a C# library inside the API process.

![Components of the system](diagrams/architecture-overview.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    subgraph g0["User's browser"]
        react["React app (TypeScript, Vite)<br/>pages, timetable grid, typed API client"]
    end
    subgraph g1["Server: one ASP.NET process"]
        ctrl["Controllers<br/>JSON endpoints under /api, login, role checks, error answers"]
        worker["Run queue and worker<br/>one optimisation at a time, in the background"]
        solver["Solver library<br/>CP-SAT, genetic algorithm, shared evaluator"]
        infra["Infrastructure<br/>EF Core data access, Excel import, Excel export, problem snapshot for the solvers"]
    end
    src["SourceData files<br/>university workbooks, form answers, portal extract"]
    db[("PostgreSQL 18<br/>all data of the system")]
    xlsx["Timetable .xlsx<br/>downloaded in the browser"]
    react <-->|"JSON over HTTP, login cookie"| ctrl
    ctrl -->|"start or cancel a run"| worker
    ctrl -->|"check a timetable"| solver
    worker <-->|"snapshot in, timetable out"| solver
    ctrl <-->|"read and save"| infra
    worker <-->|"progress, new version"| infra
    infra <-->|"EF Core + Npgsql"| db
    src -->|"import command, read only"| infra
    infra -->|"export"| xlsx
```

</details>

| Component | Technology | Task |
|---|---|---|
| React app | React 19, TypeScript, Vite, CSS Modules | Shows the timetable and the management, run, review and report pages |
| API | ASP.NET Core Web API, .NET 10, controllers | Checks login and role, checks input, reads and saves data, answers in JSON |
| Run queue and worker | Background service inside the API process | Executes one optimisation after the other and saves progress |
| Solver library | C#, Google OR-Tools 9.15 | CP-SAT solver, genetic algorithm (GA) and the shared evaluator |
| Infrastructure | EF Core 10 with Npgsql, ClosedXML, ASP.NET Core Identity | Database access, Excel import and export, accounts |
| Database | PostgreSQL 18 | Stores all data: 35 tables, see [Data_Model.md](Data_Model.md) |

### How the parts talk

| From → to | How | Notes |
|---|---|---|
| Browser → API | JSON over HTTP, paths under `/api` | 74 operations on 62 paths in the OpenAPI file `htu-timetabling-api/docs/openapi.v1.json`. Outside development the API redirects to HTTPS. |
| API → run worker | Queue in memory; the run itself is a row in the database | The browser asks for the run's status every 2 seconds. There is no push connection. |
| API and worker → solver library | Method calls with a fixed snapshot of the term | The solver library never reads the database. |
| API → database | EF Core | Table and column names use `snake_case`. |
| University files → system | Command `import` on the server | Reads the copies in `SourceData/`. There is no upload page (FR-061, future work). |
| System → Excel | `GET /api/versions/{id}/export.xlsx` | For Administrator and Dean only (D-57). |

The frontend and the API live in two Git repositories. The OpenAPI file connects them: the frontend generates its TypeScript types from it (`pnpm gen:api`).

## 2. Layers of the backend

The backend is one solution with four projects and three test projects. An arrow means "has a reference to". References go in one direction only, so `Domain` knows nothing about the others.

![Backend projects and their references](diagrams/architecture-backend-layers.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    subgraph g0["Application"]
        api["Timetabling.Api<br/>controllers, login and roles, run queue and worker, command-line modes"]
        infra["Timetabling.Infrastructure<br/>EF Core context and migrations, import, export, accounts, ProblemInstanceBuilder"]
        solver["Timetabling.Solver<br/>problem snapshot, domains, shared evaluator, CP-SAT, GA, benchmark runner"]
        domain["Timetabling.Domain<br/>entities, enums, clash-group selection; no references"]
    end
    subgraph g1["Tests"]
        tapi["Timetabling.Api.Tests<br/>endpoints, import, export, database"]
        tsol["Timetabling.Solver.Tests<br/>rules and solvers"]
        tdom["Timetabling.Domain.Tests<br/>clash groups"]
    end
    api --> infra
    infra --> solver
    solver --> domain
    api --> solver
    api --> domain
    infra --> domain
    tapi -.-> api
    tapi -.-> infra
    tsol -.-> solver
    tsol -.-> domain
    tdom -.-> domain
```

</details>

| Project | Contains | Depends on |
|---|---|---|
| `Timetabling.Domain` | Entities, enums, choice of clash groups | nothing |
| `Timetabling.Solver` | Problem snapshot, domains (allowed values), shared evaluator, CP-SAT, GA, benchmark runner | Domain, OR-Tools |
| `Timetabling.Infrastructure` | `TimetablingDbContext`, migrations, import, export, accounts, `ProblemInstanceBuilder` | Domain, Solver, EF Core, Npgsql, Identity, ClosedXML |
| `Timetabling.Api` | Controllers, login and roles, run queue and worker, command-line modes | all three |

Why the solver is separate from the database: both solvers, the manual check and the benchmark get the same input object, and the solver tests run without a database. `ProblemInstanceBuilder` in Infrastructure makes the bridge: it reads a term and builds the snapshot.

All projects use .NET 10. Warnings are treated as errors (`Directory.Build.props`).

### Groups of endpoints

| Group | Examples of tasks |
|---|---|
| Login and accounts | log in and out, own account, change password, manage accounts |
| Reference data | halls, course groups, instructors, clash groups, time grid |
| Terms and offering | create a term, copy last year's offering, courses, sections |
| Constraint templates | switch goals on or off, set weights |
| Runs | start, list, progress, cancel |
| Versions | list, evaluation, acceptance measures, copy, export |
| Assignments | check a move, save a move, set locks |
| Workflow | submit, return, approve, publish, history |
| Views per term | published timetable and the instructor's own timetable |

### Errors

Errors use the standard ProblemDetails format. The status code tells the reason:

| Code | Meaning |
|---|---|
| 400 | The input is not correct, e.g. a field is missing |
| 401 / 403 | Not logged in / role not allowed |
| 404 | Not found, or the user may not see it |
| 409 | Conflict with saved data, e.g. the version is not a draft |
| 422 | A rule of the specification forbids the value; the answer names the rule ID |

### Commands on the server

The same program also has command-line modes, for tasks that need no page: `import`, `solve`, `benchmark`, `template`, `placeholders` and `create-admin`.

## 3. Parts of the React app

![Parts of the React app](diagrams/architecture-frontend.svg)

<details>
<summary>The same diagram as Mermaid text</summary>

```mermaid
flowchart TB
    subgraph g0["React app"]
        ui["components/<br/>pages, forms, timetable grid; shows only the pages of the user's role"]
        domain["domain/<br/>pure TypeScript logic without React: filters, reports, texts, API types"]
        service["services/<br/>htuService, manage/*, auth, workflow: one function per task of a page"]
        fixture["services/sample + fixtures<br/>Sample data for work without a server"]
        client["services/api<br/>fetch client: cookie, XSRF header, errors"]
    end
    api["Timetabling API<br/>/api on the same origin or through the Vite proxy"]
    ui -->|"uses"| domain
    ui -->|"calls"| service
    service -->|"sample mode"| fixture
    service -->|"API mode"| client
    client <-->|"JSON"| api
```

</details>

- `components/` holds the pages. The app has twelve page addresses: timetable, runs, reference data, instructors, offering, templates, accounts, versions, reports, my schedule, published timetable and change my password.
- `domain/` holds logic that needs no React and no server, e.g. filters, reports and workflow texts. This part is easy to test.
- `services/` is the only place that gets data. A page does not know whether the data comes from the server or from a file.
- The setting `VITE_DATA_SOURCE` chooses between `api` and `sample`. In API mode the app never falls back to Sample data, so a server error stays visible.
- During development the Vite server passes `/api` on to the API, so browser and cookie see one address.

## 4. Login and security

| Topic | Solution in the code |
|---|---|
| Accounts | Local accounts (ASP.NET Core Identity), passwords only as salted hashes; no Microsoft sign-in |
| Roles | Administrator, Dean, Instructor, Student |
| Session | Login cookie, not readable by scripts (`HttpOnly`) and not sent from other sites (`SameSite=Strict`) |
| Changing requests | Need an extra token in a header (protection against cross-site requests) |
| Default | An endpoint without its own rule is open to the Administrator only |
| Versions | Dean sees versions from "Under review" on; Instructor and Student see only the published version |
| Secrets | The database connection comes from user secrets or an environment variable, not from a file in the repository |

The server decides about access. The frontend only hides pages that a role cannot use:

| Role | Pages |
|---|---|
| Administrator | all except "My schedule" |
| Dean | timetable, comparison of runs, versions, reports, published timetable |
| Instructor | my schedule, published timetable |
| Student | published timetable |

## 5. Differences from the specification

- §1.5, §17.3 and §17.6 of the specification still describe the backend as not built. That text is old; the backend exists as shown here.
- Not built, agreed as future work (D-43): PDF export, upload page for Excel files. In progress as optional parts (D-70): Power BI, AI assistant, Arabic interface.
- Rank limits, time slots and day patterns are filled in by the database migrations. There is no page to change them. Clash groups come from the import and can only be read. Halls and course groups can be edited, but not added or deleted on a page.
- The spec asks for data-quality checks with a confirmation before saving (§18.1). The import writes directly and prints a report instead; see [Processes.md](Processes.md).
