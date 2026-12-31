using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Tests;

/// <summary>
/// The evaluator scores the imported Fall 2026/27 manual draft like the Python baseline (Benchmark Baseline sheet,
/// §19.1 A1–A5): A2 4 instructor double bookings, A5 31 unassigned, A3 108/116 in a preferred slot, A4 7 Saturday
/// cells for 'No', A1: IoT 1, computers 2, FoC 0. Rank and eligibility differ where the spec is stricter (see below).
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ManualDraftBaselineTests(TestDatabase database)
{
    [DbFact]
    public async Task Manual_draft_matches_the_python_baseline()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);

        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
        var version = await db.TimetableVersions.SingleAsync(v => v.TermId == term.Id && v.Origin == VersionOrigin.Import);
        var builder = new ProblemInstanceBuilder(db);
        var instance = await builder.BuildAsync(term.Id);
        var result = Evaluator.Default().Evaluate(instance, await builder.LoadVersionAsync(version.Id));

        int Hard(string id) => result.HardViolations.Count(v => v.RuleId == id);
        int Units(string id) => result.SoftScores.SingleOrDefault(s => s.RuleId == id)?.Units ?? 0;

        Assert.Equal(149, instance.Sections.Count);
        Assert.Equal(0, Hard("HC-008"));
        Assert.Equal(31, result.UnassignedSectionIds.Count);                    // A5
        Assert.Equal(1, Hard("HC-022"));                                        // A1 IoT 2 in IJC-02
        Assert.Equal(0, Hard("HC-021"));                                        // A1 FoC
        Assert.Equal(2, Hard("HC-023"));                                        // A1 EH 1, DB Prog. 3
        // A1 rank limits: 4, not Python's 3. Python left the online CRP out of load; D-21 exempts only Capstone,
        // Apprenticeship and labs, so one more instructor (6 sections, max 5) also counts.
        Assert.Equal(4, Hard("HC-010"));
        // Admin-allowed courses clear every case: D-41 for the respondents, D-48 for the game courses.
        Assert.Equal(0, Hard("HC-009"));
        // HC-024 (not in the Python baseline): 2022-CYS-Y4 has no clash-free choice in the manual draft.
        Assert.Equal("2022-CYS-Y4", Assert.Single(result.HardViolations, v => v.RuleId == "HC-024").Message.Split(':')[0]);
        Assert.Equal(4, Hard("HC-001"));                                        // A2
        Assert.Equal(116 - 108, Units("SC-001"));                               // A3
        Assert.Equal(7, Units("SC-002"));                                       // A4
        Assert.Equal(24370, result.SoftPenalty);                                // unchanged by the editable settings (D-83)
    }
}
