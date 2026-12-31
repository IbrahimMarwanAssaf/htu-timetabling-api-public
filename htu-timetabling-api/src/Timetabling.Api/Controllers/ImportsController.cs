using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Api.Controllers.Management;
using Timetabling.Api.Imports;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Upload;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Excel upload with preview and confirmation (FR-020, FR-061, D-31, D-52, D-83; contract part C). The preview runs the real
/// import and rolls it back; the confirmation imports exactly the previewed file.
/// </summary>
[Authorize(Policy = Policies.Admin)]
[ApiController]
[Route("api/imports")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
public class ImportsController(TimetablingDbContext db, PreviewStore previews, ImportGate gate, ILogger<ImportsController> log) : ControllerBase
{
    public sealed record ImportCountDto(string Label, int Count);
    public sealed record ImportIssueDto(IssueSeverity Severity, string Message, string? Source);

    /// <summary><c>CanImport</c> is false when an issue is an Error; the file can then not be confirmed.</summary>
    public sealed record ImportPreviewDto(Guid PreviewId, string FileName, ImportKind Kind, int TermId, string TermName, DateTimeOffset ExpiresAt,
        List<ImportCountDto> Summary, List<ImportIssueDto> Issues, bool CanImport);

    public sealed record ImportResultDto(List<ImportCountDto> Summary, List<ImportIssueDto> Issues);

    /// <summary>
    /// Reads an <c>.xlsx</c> of at most 10 MB and says what an import into the term would do. Saves nothing. 400 when the file is
    /// refused (type, size, macros, unknown layout); 409 while another import or an optimisation run is busy.
    /// </summary>
    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<ImportPreviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
    public async Task<ActionResult<ImportPreviewDto>> Preview([Required] IFormFile file, [FromForm, Required] ImportKind? kind, [FromForm, Required] int? termId, CancellationToken ct)
    {
        if (!Enum.IsDefined(kind!.Value)) return Refused(nameof(kind), "Choose 'Timetable' or 'FormResponses'.");
        if (await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == termId, ct) is not { } term)
            return Refused(nameof(termId), $"Term {termId} does not exist.");
        if (file.Length > ExcelFileCheck.MaxBytes) return Refused(nameof(file), "The file is larger than 10 MB.");
        using var turn = gate.TryEnter();
        if (turn is null) return AnotherImport();

        var name = ExcelFileCheck.DisplayName(file.FileName);
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var content = buffer.ToArray();
        UploadResult result;
        try
        {
            ExcelFileCheck.Check(name, content);
            result = await new UploadImporter(db).RunAsync(term.Id, kind.Value, name, content, expectedFingerprint: null, ct);
        }
        catch (ImportFileException e)
        {
            log.LogInformation(e.InnerException, "Upload refused: {Reason}", e.Message);
            return Refused(nameof(file), e.Message);
        }
        if (Problem(result.Outcome) is { } problem) return problem;

        var preview = await previews.AddAsync(name, kind.Value, term.Id, UserKey, result.DataFingerprint!, result.Outcome == UploadOutcome.Done, content);
        return new ImportPreviewDto(preview.Id, name, kind.Value, term.Id, term.Name, preview.ExpiresAt, Summary(result), Issues(result), preview.CanImport);
    }

    /// <summary>
    /// Imports the previewed file in one transaction and deletes it. 404 when the preview expired, was already imported or was made
    /// by someone else; 409 when it has errors, when the data changed since the preview, or while another import or a run is busy.
    /// </summary>
    [HttpPost("{previewId:guid}/confirm")]
    [ProducesResponseType<ImportResultDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ImportResultDto>> Confirm(Guid previewId, CancellationToken ct)
    {
        using var turn = gate.TryEnter();
        if (turn is null) return AnotherImport();
        if (previews.Find(previewId, UserKey) is not { } preview) return Expired();
        if (!preview.CanImport)
            return Problem(statusCode: 409, title: "This file can't be imported.", detail: "The preview has errors. Upload another file, or choose another term.");
        if (await PreviewStore.ReadAsync(preview, ct) is not { } content)
        {
            previews.Remove(previewId);
            return Expired();
        }

        var result = await new UploadImporter(db).RunAsync(preview.TermId, preview.Kind, preview.FileName, content, preview.DataFingerprint, ct);
        if (result.Outcome is not (UploadOutcome.RunActive or UploadOutcome.Busy)) previews.Remove(previewId);   // after those two it can be confirmed again
        if (result.Outcome == UploadOutcome.Blocked) result = new(UploadOutcome.DataChanged);   // the same data gave no errors in the preview
        if (Problem(result.Outcome) is { } problem) return problem;
        log.LogInformation("{User} imported a {Kind} file into term {TermId}", UserKey, preview.Kind, preview.TermId);
        return new ImportResultDto(Summary(result), Issues(result));
    }

    private string UserKey => User.Identity?.Name ?? "";

    private static List<ImportCountDto> Summary(UploadResult r) => r.Summary!.Select(s => new ImportCountDto(s.Key, s.Value)).ToList();
    private static List<ImportIssueDto> Issues(UploadResult r) => r.Issues!.Select(i => new ImportIssueDto(i.Severity, i.Message, i.Source)).ToList();

    private ActionResult Refused(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return ValidationProblem(detail: message, modelStateDictionary: ModelState);
    }

    private ObjectResult AnotherImport() =>
        Problem(statusCode: 409, title: "Another import is running.", detail: "Only one file is imported at a time. Try again in a moment.");

    private ObjectResult Expired() =>
        Problem(statusCode: 404, title: "Preview not found", detail: "The preview has expired or was already imported. Upload the file again.");

    private ObjectResult? Problem(UploadOutcome outcome) => outcome switch
    {
        UploadOutcome.RunActive => Problem(statusCode: 409, title: "An optimisation run is active.",
            detail: "Files can't be imported while a run is queued or running. Wait until it has finished, or cancel it."),
        UploadOutcome.DataChanged => Problem(statusCode: 409, title: "The data changed since the preview.",
            detail: "Nothing was imported. Upload the file again to see what it does now."),
        UploadOutcome.Busy => Problem(statusCode: 409, title: "Someone else is saving the same data.", detail: "Nothing was imported. Try again in a moment."),
        UploadOutcome.TermMissing => Problem(statusCode: 404, title: "Term not found"),
        _ => null,
    };
}
