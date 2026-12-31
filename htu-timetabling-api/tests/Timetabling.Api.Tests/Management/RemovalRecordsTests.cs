using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// D-52: what the administrator removes on a screen (course codes, fixed halls, admin-allowed courses) is recorded;
/// re-import skips it and reports "skipped: removed by administrator"; adding it back on a screen deletes the record.
/// </summary>
public partial class ManagementEndpointsTests
{
    private const string RemovedCode = "40303130";   // FoC 2022 code (import-reference.json)

    private async Task<ImportReport> ReimportAsync()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        return await new SourceDataImporter(new TestDatabase().CreateContext).ImportAsync(dir);
    }

    private async Task<(int Foc, int Ijc01, int Ijc02, int Allowed, int SysAdmin)> RemovalIdsAsync()
    {
        var foc = (await CourseGroupAsync("FoC")).GetProperty("id").GetInt32();
        var sysAdmin = (await CourseGroupAsync("Sys Admin")).GetProperty("id").GetInt32();
        var allowedPerson = (await Client.GetFromJsonAsync<JsonElement>("/api/instructors")).EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == PrivateNames.Allowed).GetProperty("id").GetInt32();
        return (foc, (await HallAsync("IJC-01")).GetProperty("id").GetInt32(), (await HallAsync("IJC-02")).GetProperty("id").GetInt32(), allowedPerson, sysAdmin);
    }

    private async Task PutFocAsync(string[] codes, int[] hallIds)
    {
        var foc = await CourseGroupAsync("FoC");
        await OkAsync(await Client.PutAsJsonAsync($"/api/course-groups/{foc.GetProperty("id").GetInt32()}",
            CourseGroupBody(foc, b => { b["codes"] = codes; b["fixedHallIds"] = hallIds; })));
    }

    private async Task RemoveAsync((int Foc, int Ijc01, int Ijc02, int Allowed, int SysAdmin) ids)
    {
        await PutFocAsync(["303131"], [ids.Ijc01]);   // removes code 40303130 and hall IJC-02
        await OkAsync(await Client.DeleteAsync($"/api/instructors/{ids.Allowed}/eligibility?termId={TermId}&courseGroupId={ids.SysAdmin}"));
    }

    private async Task AddBackAsync((int Foc, int Ijc01, int Ijc02, int Allowed, int SysAdmin) ids)
    {
        await PutFocAsync(["303131", RemovedCode], [ids.Ijc01, ids.Ijc02]);
        await OkAsync(await Client.PostAsJsonAsync($"/api/instructors/{ids.Allowed}/eligibility",
            new { termId = TermId, courseGroupId = ids.SysAdmin }), HttpStatusCode.Created);
    }

    private static async Task<(bool Code, bool Hall, bool Allowed, int Records)> StateAsync((int Foc, int Ijc01, int Ijc02, int Allowed, int SysAdmin) ids, int termId)
    {
        await using var db = new TestDatabase().CreateContext();
        var foc = await db.CourseGroups.Include(g => g.Codes).Include(g => g.FixedHalls).SingleAsync(g => g.Id == ids.Foc);
        var allowed = await db.Eligibilities.AnyAsync(e => e.InstructorId == ids.Allowed && e.CourseGroupId == ids.SysAdmin
                                                           && e.TermId == termId && e.Source == Domain.EligibilitySource.AllowedByAdmin);
        // Only the three items of this test: other management tests leave their own (correct) removal records.
        var records = await db.RemovedImportItems.CountAsync(r =>
            (r.Kind == RemovedItemKind.CourseCode && r.CourseGroupId == ids.Foc && r.Code == RemovedCode)
            || (r.Kind == RemovedItemKind.FixedHall && r.CourseGroupId == ids.Foc && r.HallId == ids.Ijc02)
            || (r.Kind == RemovedItemKind.EligibleCourse && r.CourseGroupId == ids.SysAdmin && r.InstructorId == ids.Allowed && r.TermId == termId));
        return (foc.Codes.Any(c => c.Code == RemovedCode), foc.FixedHalls.Any(h => h.Id == ids.Ijc02), allowed, records);
    }

    [DbFact]
    public async Task Removed_items_are_recorded_and_not_added_back_by_reimport()
    {
        var ids = await RemovalIdsAsync();
        await RemoveAsync(ids);
        try
        {
            Assert.Equal(3, (await StateAsync(ids, TermId)).Records);
            await using (var db = new TestDatabase().CreateContext())
            {
                var records = await db.RemovedImportItems.ToListAsync();
                Assert.Contains(records, r => r.Kind == RemovedItemKind.CourseCode && r.CourseGroupId == ids.Foc && r.Code == RemovedCode);
                Assert.Contains(records, r => r.Kind == RemovedItemKind.FixedHall && r.CourseGroupId == ids.Foc && r.HallId == ids.Ijc02);
                Assert.Contains(records, r => r.Kind == RemovedItemKind.EligibleCourse && r.InstructorId == ids.Allowed && r.TermId == TermId);
                Assert.All(records, r => Assert.True(r.RemovedAt > DateTimeOffset.UtcNow.AddMinutes(-10)));
            }

            var report = await ReimportAsync();

            var state = await StateAsync(ids, TermId);
            Assert.False(state.Code);      // not re-added
            Assert.False(state.Hall);
            Assert.False(state.Allowed);
            var skipped = report.Issues.Where(i => i.Kind == RemovalRecords.SkippedKind).Select(i => i.Item).ToList();
            Assert.Contains(skipped, s => s.StartsWith($"FoC: code {RemovedCode} skipped: removed"));
            Assert.Contains(skipped, s => s.StartsWith("FoC: fixed hall IJC-02 skipped: removed"));
            Assert.Contains(skipped, s => s.StartsWith($"{PrivateNames.Allowed}: allowed 'Sys Admin'"));
        }
        finally
        {
            await AddBackAsync(ids);   // leaves the imported state for the other tests
        }
    }

    [DbFact]
    public async Task Adding_back_on_a_screen_deletes_the_removal_record()
    {
        var ids = await RemovalIdsAsync();
        await RemoveAsync(ids);
        await AddBackAsync(ids);

        Assert.Equal(0, (await StateAsync(ids, TermId)).Records);

        var report = await ReimportAsync();
        var state = await StateAsync(ids, TermId);
        Assert.True(state.Code && state.Hall && state.Allowed);
        Assert.DoesNotContain(report.Issues, i => i.Kind == RemovalRecords.SkippedKind);
    }
}
