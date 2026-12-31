"""Architecture, process, solver, testing and time-line pictures."""
from draw import Flow, Sequence


def diagrams():
    return [architecture(), backend(), frontend(), imports(), run(), run_states(), move(), workflow(),
            solvers(), evaluator(), cpsat(), ga(), testing(), stages()]


def architecture():
    f = Flow("architecture-overview", "Components of the system", 880, 730)
    f.group("User's browser", 15, 10, 850, 105, ["react"])
    f.node("react", 240, 38, 400, 62, "React app (TypeScript, Vite)\npages, timetable grid, typed API client")
    f.group("Server: one ASP.NET process", 15, 180, 850, 375, ["ctrl", "worker", "solver", "infra"])
    f.node("ctrl", 40, 225, 260, 80, "Controllers\nJSON endpoints under /api, login, role checks, error answers", "green")
    f.node("worker", 580, 225, 260, 80, "Run queue and worker\none optimisation at a time, in the background", "green")
    f.node("solver", 320, 345, 240, 80, "Solver library\nCP-SAT, genetic algorithm, shared evaluator", "amber")
    f.node("infra", 40, 465, 800, 70, "Infrastructure\nEF Core data access, Excel import, Excel export, problem snapshot for the solvers", "green")
    f.node("src", 40, 630, 230, 80, "SourceData files\nuniversity workbooks, form answers, portal extract", "grey")
    f.node("db", 325, 622, 230, 92, "PostgreSQL 18\nall data of the system", "violet", "db")
    f.node("xlsx", 610, 630, 230, 80, "Timetable .xlsx\ndownloaded in the browser", "grey")
    f.edge("react", "ctrl", "JSON over HTTP, login cookie", oa=.13, both=True, lw=120)
    f.edge("ctrl", "worker", "start or cancel a run", sa="r", sb="l")
    f.edge("ctrl", "solver", "check a timetable", sa="b", sb="l", oa=.85, lw=90, at=(261, 345))
    f.edge("worker", "solver", "snapshot in, timetable out", sa="b", sb="r", oa=.15, both=True, lw=100, at=(619, 345))
    f.edge("ctrl", "infra", "read and save", oa=.2, both=True, lw=70)
    f.edge("worker", "infra", "progress, new version", oa=.8, both=True, lw=80)
    f.edge("infra", "db", "EF Core + Npgsql", both=True, dy=12)
    f.edge("src", "infra", "import command, read only", sa="t", sb="b", lw=110, dy=12)
    f.edge("infra", "xlsx", "export", dy=12)
    return f


def backend():
    f = Flow("architecture-backend-layers", "Backend projects and their references", 880, 560)
    f.group("Application", 180, 10, 420, 540, ["api", "infra", "solver", "domain"])

    def n(id, y, t, fill):
        f.node(id, 200, y, 380, 96, t, fill)
    n("api", 40, "Timetabling.Api\ncontrollers, login and roles, run queue and worker, command-line modes", "green")
    n("infra", 172, "Timetabling.Infrastructure\nEF Core context and migrations, import, export, accounts, ProblemInstanceBuilder", "green")
    n("solver", 304, "Timetabling.Solver\nproblem snapshot, domains, shared evaluator, CP-SAT, GA, benchmark runner", "amber")
    n("domain", 436, "Timetabling.Domain\nentities, enums, clash-group selection; no references", "blue")
    f.group("Tests", 650, 10, 215, 540, ["tapi", "tsol", "tdom"])
    f.node("tapi", 665, 106, 185, 96, "Timetabling.Api.Tests\nendpoints, import, export, database", "grey", size=13)
    f.node("tsol", 665, 304, 185, 96, "Timetabling.Solver.Tests\nrules and solvers", "grey", size=13)
    f.node("tdom", 665, 446, 185, 76, "Timetabling.Domain.Tests\nclash groups", "grey", size=13)
    f.edge("api", "infra").edge("infra", "solver").edge("solver", "domain")
    f.edge("api", "solver", pts=[(200, 88), (130, 88), (130, 334), (200, 334)])
    f.edge("api", "domain", pts=[(200, 62), (60, 62), (60, 506), (200, 506)])
    f.edge("infra", "domain", pts=[(200, 220), (95, 220), (95, 480), (200, 480)])
    f.edge("tapi", "api", sa="l", sb="r", dash=True, oa=.15)
    f.edge("tapi", "infra", sa="l", sb="r", dash=True, oa=.85)
    f.edge("tsol", "solver", sa="l", sb="r", dash=True)
    f.edge("tsol", "domain", sa="l", sb="r", dash=True, oa=.85, ob=.2, mid=630)
    f.edge("tdom", "domain", sa="l", sb="r", dash=True, oa=.7)
    return f


def frontend():
    f = Flow("architecture-frontend", "Parts of the React app", 860, 500)
    f.group("React app", 15, 10, 830, 375, ["ui", "domain", "service", "fixture", "client"])
    f.node("ui", 40, 45, 360, 82, "components/\npages, forms, timetable grid; shows only the pages of the user's role")
    f.node("domain", 480, 45, 340, 82, "domain/\npure TypeScript logic without React: filters, reports, texts, API types", "amber")
    f.node("service", 40, 180, 360, 82, "services/\nhtuService, manage/*, auth, workflow: one function per task of a page", "green")
    f.node("fixture", 480, 190, 340, 62, "services/sample + fixtures\nSample data for work without a server", "grey")
    f.node("client", 40, 305, 360, 62, "services/api\nfetch client: cookie, XSRF header, errors", "green")
    f.node("api", 40, 425, 360, 60, "Timetabling API\n/api on the same origin or through the Vite proxy", "grey")
    f.edge("ui", "domain", "uses", sa="r", sb="l").edge("ui", "service", "calls")
    f.edge("service", "fixture", "sample mode", sa="r", sb="l", lw=55).edge("service", "client", "API mode")
    f.edge("client", "api", "JSON", both=True, dy=8)
    return f


def imports():
    f = Flow("process-import", "Import of the university files", 860, 985)
    f.node("start", 283, 10, 24, 24, "", shape="start")

    def n(id, y, t, fill="blue"):
        f.node(id, 95, y, 400, 62, t, fill)
    n("cmd", 60, "Command: import, with the SourceData folder\nupdates the database structure first (migrations)", "grey")
    n("ref", 150, "1  Reference data\ncourse groups, codes, fixed halls, study plans, clash groups")
    f.node("q", 145, 242, 300, 104, "Planned term already saved?", "amber", "diamond")
    n("plan", 382, "2  Workbook of the planned term\ninstructors and ranks, offering, sections, manual draft as a version")
    n("form", 474, "3  Instructor form\npreferred slots, Saturday, ticked courses")
    n("hist", 566, "4  Workbooks of two past terms\nwho taught what; no new instructors are created")
    n("elig", 658, "5  Eligibility\ntaught before, and courses allowed by the administrator")
    n("summer", 750, "6  Summer availability\nset from the last Summer term where it is still unknown")
    n("report", 842, "Report on the console\ncounts and the list of issues", "grey")
    f.node("finish", 283, 940, 24, 24, "", shape="end")
    f.node("keep", 570, 258, 270, 72, "Keep the saved term\nits offering and versions are not changed (D-52)", "green")
    f.node("issues", 610, 505, 230, 130, "Issue list\nunknown label, name or cell: written down with sheet and cell, never guessed", "red", "dashed")
    f.edge("start", "cmd").edge("cmd", "ref").edge("ref", "q").edge("q", "plan", "no")
    f.edge("q", "keep", "yes", sa="r", sb="l")
    f.edge("keep", "form", pts=[(705, 330), (705, 459), (440, 459), (440, 474)])
    f.edge("plan", "form", oa=.4).edge("form", "hist").edge("hist", "elig").edge("elig", "summer").edge("summer", "report").edge("report", "finish")
    f.edge("form", "issues", sa="r", sb="l", dash=True, oa=.75)
    f.edge("hist", "issues", sa="r", sb="l", dash=True)
    f.edge("plan", "issues", dash=True, pts=[(495, 413), (800, 413), (800, 505)])
    f.edge("issues", "report", dash=True, pts=[(725, 635), (725, 873), (495, 873)])
    return f


def run():
    s = Sequence("process-run", "One optimisation run", [("B", "Browser"), ("A", "API controller"), ("D", "Database"), ("W", "Run worker"), ("S", "Solver library")], w=900, margin=88)
    return s.add(
        ("msg", "B", "A", "POST /api/runs: term, solver, template, time limit, seed"),
        ("msg", "A", "A", "check settings"),
        ("msg", "A", "D", "save run, status Queued"),
        ("msg", "A", "W", "run id into the queue"),
        ("back", "A", "B", "202 Accepted with the run id"),
        ("note", "W", "W", "one run at a time"),
        ("msg", "W", "D", "status Running"),
        ("back", "D", "W", "term data, weights, starting version with its locks"),
        ("msg", "W", "S", "problem snapshot, time limit, seed, hint"),
        ("loop", "until the solver stops"),
        ("back", "S", "W", "progress: best value, time left"),
        ("msg", "W", "D", "save progress every 2 s"),
        ("msg", "B", "A", "GET /api/runs/{id} every 2 s"),
        ("back", "A", "B", "status and progress"),
        ("end",),
        ("opt", "the administrator cancels"),
        ("msg", "B", "A", "POST /api/runs/{id}/cancel"),
        ("msg", "A", "W", "stop signal"),
        ("msg", "W", "S", "stop, keep the best timetable so far"),
        ("end",),
        ("back", "S", "W", "timetable and solver status"),
        ("alt", "a timetable was found"),
        ("msg", "W", "D", "new version (Draft) with locks, run Completed or Cancelled"),
        ("else", "no timetable, or an error"),
        ("msg", "W", "D", "run Failed with a message, no version"),
        ("end",))


def run_states():
    f = Flow("process-run-states", "Status of a run", 860, 300, "state", "LR")
    f.node("s", 20, 108, 24, 24, "", shape="start")
    f.node("Queued", 120, 92, 130, 56, "Queued", "grey", "round")
    f.node("Running", 390, 92, 130, 56, "Running", "blue", "round")
    f.node("Completed", 690, 20, 150, 56, "Completed", "green", "round")
    f.node("Failed", 690, 110, 150, 56, "Failed", "red", "round")
    f.node("Cancelled", 690, 215, 150, 56, "Cancelled", "amber", "round")
    f.edge("s", "Queued", "new", sa="r", sb="l")
    f.edge("Queued", "Running", "worker is free", sa="r", sb="l", lw=100)
    f.edge("Running", "Completed", "timetable saved", lw=110, pts=[(520, 105), (560, 105), (560, 48), (690, 48)])
    f.edge("Running", "Failed", "error or no result", lw=120, pts=[(520, 138), (690, 138)])
    f.edge("Running", "Cancelled", "cancelled: best so far is saved", pts=[(470, 148), (470, 232), (690, 232)], lw=110, at=(580, 232))
    f.edge("Queued", "Cancelled", "cancelled before the start", pts=[(185, 148), (185, 258), (690, 258)], lw=200, at=(320, 258))
    return f


def move():
    s = Sequence("process-move", "A manual move with validation", [("B", "Browser"), ("A", "API controller"), ("D", "Database"), ("S", "Domains and evaluator")], w=860, margin=95)
    return s.add(
        ("note", "B", "B", "edit form or drag and drop"),
        ("msg", "B", "A", "POST .../assignments/{section}/validate: new time, hall, instructor"),
        ("msg", "A", "D", "read version, section and term data"),
        ("alt", "the version is not a Draft, or it is the imported draft"),
        ("back", "A", "B", "409: cannot be edited, make a copy first"),
        ("else", "a value is never allowed for this section"),
        ("msg", "A", "S", "is the value in the section's domain?"),
        ("back", "A", "B", "422 with the rule ID, e.g. HC-004 hall too small"),
        ("else", "the value is possible"),
        ("msg", "A", "S", "evaluate the timetable before and after the move"),
        ("back", "S", "A", "new and solved clashes, change of the penalty"),
        ("back", "A", "B", "verdict; nothing is saved"),
        ("end",),
        ("opt", "the administrator presses Save"),
        ("msg", "B", "A", "PUT .../assignments/{section}, same data"),
        ("msg", "A", "S", "the same checks again"),
        ("msg", "A", "D", "save in one transaction, version row locked"),
        ("back", "A", "B", "saved assignment and verdict"),
        ("end",))


def workflow():
    f = Flow("process-approval", "Approval workflow of a timetable version", 880, 320, "state", "LR")
    f.node("s", 15, 78, 24, 24, "", shape="start")
    f.node("Draft", 110, 60, 130, 60, "Draft", "grey", "round")
    f.node("UnderReview", 400, 60, 140, 60, "Under review", "blue", "round")
    f.node("Approved", 700, 60, 140, 60, "Approved", "green", "round")
    f.node("Published", 700, 235, 140, 60, "Published", "violet", "round")
    f.node("Superseded", 400, 235, 140, 60, "Superseded", "amber", "round")
    f.edge("s", "Draft", "", sa="r", sb="l")
    f.edge("Draft", "UnderReview", "Administrator submits, no hard violation", sa="r", sb="l", lw=135)
    f.edge("UnderReview", "Draft", "Dean returns it with a comment", sa="b", sb="b", mid=165, lw=220)
    f.edge("UnderReview", "Approved", "Dean approves", sa="r", sb="l", lw=100)
    f.edge("Approved", "Published", "Administrator publishes, hard rules checked again", lw=170)
    f.edge("Published", "Superseded", "a newer version is published", sa="l", sb="r", lw=105)
    f.node("e", 290, 253, 24, 24, "", shape="end")
    f.edge("Superseded", "e", "", sa="l", sb="r")
    return f


def solvers():
    f = Flow("solver-overview", "How the two solvers and the evaluator fit together", 880, 560)
    f.node("db", 20, 20, 200, 84, "Database\nterm, offering, rules", "violet", "db")
    f.node("inst", 310, 20, 260, 84, "ProblemInstance\na fixed snapshot of one term with weights and locks")
    f.node("dom", 660, 20, 200, 84, "Domains\nallowed times, halls and instructors per section")
    f.node("cp", 80, 190, 300, 90, "CP-SAT solver\nexact search with constraints; gives a lower bound", "amber")
    f.node("ga", 500, 190, 300, 90, "Genetic algorithm\nimproves many timetables step by step", "amber")
    f.node("tt", 310, 345, 260, 62, "Timetable\none time, hall and instructor per section")
    f.node("ev", 310, 460, 260, 82, "Shared evaluator\nhard violations, soft penalty, unassigned sections", "green")
    f.node("man", 20, 345, 220, 62, "Manual or imported timetable\nmoves, SourceData", "grey")
    f.node("out", 660, 452, 200, 98, "Used by\nrun result, manual check, review, reports, export, benchmark", "grey")
    f.edge("db", "inst", sa="r", sb="l").edge("inst", "dom", sa="r", sb="l")
    f.edge("dom", "cp", oa=.3, ob=.7, mid=128).edge("dom", "ga", oa=.5, ob=.8, mid=150)
    f.edge("cp", "tt", oa=.5, ob=.2, mid=312).edge("ga", "tt", oa=.2, ob=.8, mid=312)
    f.edge("tt", "ev").edge("man", "ev", sa="b", sb="l")
    f.edge("ev", "out", "one verdict", sa="r", sb="l", lw=55)
    f.edge("ga", "ev", "fitness of every timetable", pts=[(770, 280), (770, 430), (520, 430), (520, 460)], lw=110, at=(770, 350), both=True)
    return f


def evaluator():
    f = Flow("solver-evaluator", "The shared evaluator", 860, 380, direction="LR")
    f.node("in", 20, 150, 170, 80, "Input\nsnapshot and one timetable")
    f.node("ev", 250, 150, 160, 80, "Evaluator\nruns all 27 rule classes", "amber")
    f.node("hard", 480, 20, 360, 80, "16 classes for hard rules (HC)\nalways checked, every violation is listed with the sections it touches", "red")
    f.node("soft", 480, 150, 360, 80, "12 classes for soft goals (SC)\npenalty = units x weight, if the goal is switched on in the template", "green")
    f.node("un", 480, 280, 360, 80, "Unassigned sections\nno time, hall or instructor found; listed, not hidden (FR-058)", "grey")
    f.edge("in", "ev", sa="r", sb="l")
    f.edge("ev", "soft", sa="r", sb="l")
    f.edge("ev", "hard", pts=[(410, 170), (445, 170), (445, 60), (480, 60)])
    f.edge("ev", "un", pts=[(410, 210), (445, 210), (445, 320), (480, 320)])
    return f


def cpsat():
    f = Flow("solver-cpsat", "The CP-SAT solver", 860, 625)

    def n(id, y, t, h=76, fill="blue"):
        f.node(id, 60, y, 440, h, t, fill)
    n("a", 20, "1  Allowed values\nfor each section, take only the times, halls and instructors in its domain")
    n("b", 130, "2  Yes/no variables\none per section and time, section and hall, section and instructor; exactly one of each is chosen")
    n("c", 240, "3  Hard rules as constraints\nno double booking, student clashes, section and subject limits")
    n("d", 350, "4  Cost to keep small\nsoft penalties with the template's weights, and a very high cost per unassigned section")
    n("e", 460, "5  Search\nstarts from the hint, uses several threads, stops at the time limit or when the best is proven", fill="amber")
    n("g", 570, "Timetable, its cost and a lower bound", 40, "green")
    f.node("x", 580, 20, 250, 76, "Empty domain\nresult: not feasible, with a message", "red")
    f.node("h", 580, 350, 250, 76, "Hint\nthe imported draft or the chosen version", "grey")
    f.node("p", 580, 460, 250, 76, "Progress\nbest cost, bound, time left", "grey")
    for a, b in ["ab", "bc", "cd", "de", "eg"]:
        f.edge(a, b)
    f.edge("a", "x", sa="r", sb="l", dash=True)
    f.edge("h", "e", pts=[(580, 388), (540, 388), (540, 480), (500, 480)], dash=True)
    f.edge("e", "p", sa="r", sb="l", dash=True, oa=.7)
    return f


def ga():
    f = Flow("solver-ga", "The genetic algorithm", 860, 800)

    def n(id, y, t, fill="blue"):
        f.node(id, 60, y, 440, 76, t, fill)
    n("a", 20, "1  First population: 120 timetables\nthe starting timetable, and others built one section at a time")
    n("b", 130, "2  Fitness from the shared evaluator\nhard violations count most, then unassigned sections, then soft penalties", "green")
    f.node("q", 130, 240, 300, 100, "Limit reached, or stopped?", "amber", "diamond")
    n("c", 375, "3  Choose parents\nthe best of three random timetables, twice")
    n("d", 485, "4  Cross\neach course takes its whole plan from one of the two parents")
    n("e", 595, "5  Change\none to three moves; half of them at places with a violation")
    n("g", 705, "6  Local search on the best\n200 small tries; a try stays if it is not worse")
    f.node("r", 610, 252, 230, 76, "Best timetable found\nonly valid with 0 hard violations", "green")
    f.node("w", 610, 485, 230, 110, "No progress for 150 generations?\nthe worse half is built again", "grey")
    f.edge("a", "b").edge("b", "q").edge("q", "c", "no").edge("c", "d").edge("d", "e").edge("e", "g")
    f.edge("q", "r", "yes", sa="r", sb="l")
    f.edge("g", "b", pts=[(60, 743), (28, 743), (28, 168), (60, 168)])
    f.edge("g", "w", sa="r", sb="b", dash=True)
    f.edge("w", "b", pts=[(725, 485), (725, 360), (555, 360), (555, 168), (500, 168)], dash=True)
    return f


def testing():
    f = Flow("testing-levels", "Levels of testing", 860, 510, direction="BT")
    rows = [("e", "Acceptance: benchmark on real data\nA1-A6 for both solvers, supporting checks B1-B5", "amber", "benchmark command\nresults in Solvers.md"),
            ("d", "Independent check\nPython script that counts the rules again from an exported file", "amber", "Python unittest\n9 tests of the script itself"),
            ("c", "Integration: API + database\nimport, export, endpoints, roles, runs, workflow", "green", "xUnit + PostgreSQL\n175 cases"),
            ("b", "Component: evaluator and solvers\nthe rules one by one, both solvers on small random problems, recorded timetables", "green", "xUnit\n135 cases"),
            ("a", "Unit: logic without a server\nclash groups in C#, page logic in TypeScript", "blue", "xUnit 7 cases\nNode test runner 106 tests")]
    for i, (id, t, fill, how) in enumerate(rows):
        f.node(id, 20, 15 + i * 100, 520, 76, t, fill)
        f.node(id + "2", 600, 15 + i * 100, 240, 76, how, "grey")
        f.edge(id, id + "2", sa="r", sb="l", dash=True)
    for x, y in ["ab", "bc", "cd", "de"]:
        f.edge(x, y, sa="t", sb="b")
    return f


def stages():
    f = Flow("stages", "Stages of the implementation", 880, 440)

    def n(id, x, y, t, fill="green", shape="box"):
        f.node(id, x, y, 260, 100, t, fill, shape)
    n("s1", 20, 20, "1  Specification\n29-11 to 14-12-2026: drafts 0.1 and 0.2, version 1.0 approved")
    n("s2", 310, 20, "2  Data model and import\n14-12: entities, database, import of the workbooks")
    n("s3", 600, 20, "3  Evaluator and solvers\n14-12: shared evaluator, CP-SAT, genetic algorithm")
    n("s4", 600, 170, "4  Runs, export, moves, login\n14-12: queue, Excel file, locks, management endpoints, accounts")
    n("s5", 310, 170, "5  Workflow and screens\n15-12: approval, new terms, management and report pages")
    n("s6", 20, 170, "6  Change requests\n15-12: small changes after publication, placeholders, Bootcamp")
    n("s7", 20, 320, "7  Checks and benchmark\n15 and 16-12: demo, independent check, benchmark, corrections", "amber")
    n("s8", 310, 320, "8  Integration and report\nplanned to 26-12: results, rehearsal", "grey", "dashed")
    n("s9", 600, 320, "9  Submission\n27-12-2026", "grey", "dashed")
    f.edge("s1", "s2", sa="r", sb="l").edge("s2", "s3", sa="r", sb="l").edge("s3", "s4")
    f.edge("s4", "s5", sa="l", sb="r").edge("s5", "s6", sa="l", sb="r").edge("s6", "s7")
    f.edge("s7", "s8", sa="r", sb="l", dash=True).edge("s8", "s9", sa="r", sb="l", dash=True)
    return f
