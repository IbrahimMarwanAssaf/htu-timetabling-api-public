# HTU SCI Timetabling: backend

Graduation project: a course timetabling and resource optimization system for the School of Computing and Informatics, Al Hussein Technical University.

The system imports the term's courses, halls and instructor preferences, builds a timetable with one of two solvers, and takes it through review, approval and publication. Both solvers, OR-Tools CP-SAT and a genetic algorithm, are scored by the same evaluator.

| Part | Where |
|---|---|
| Backend: ASP.NET Core Web API (.NET 10), EF Core and PostgreSQL | [htu-timetabling-api/](htu-timetabling-api) |
| Technical documentation and diagrams | [Documentation/](Documentation) |
| Benchmark results: 10 CP-SAT and 10 GA runs | [Benchmark/Results/Equal_10x10/](Benchmark/Results/Equal_10x10) |
| Independent check of the results, in Python | [Benchmark/independent_check/](Benchmark/independent_check) |
| Deployment with Docker | [deploy/](deploy) |
| Frontend: React and TypeScript | separate repository |

## Not in this repository
University files, instructor names and preferences, exported timetables, database copies, the specification and other internal project documents are private. IDs in the code such as `HC-010` or `D-37` refer to that specification.

- **The build works without them.** It uses `import-reference.sample.json`, which has the course list but no names.
- **Some API tests don't.** Those that import the university workbooks need the private `SourceData/` folder and fail without it. The domain and solver tests need no private files.

## Build and test
From `htu-timetabling-api/`:

```
dotnet tool restore
dotnet build
dotnet test tests/Timetabling.Domain.Tests
dotnet test tests/Timetabling.Solver.Tests
```

[deploy/README.md](deploy/README.md) explains how to run the whole system with Docker.
