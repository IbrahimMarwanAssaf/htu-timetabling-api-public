using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// Finds the course group of a label in the source files, also when the administrator added the course on a screen first
/// (FR-011, FR-052, D-52, D-83), so the import never adds a course twice. Upper and lower case don't matter. When no group has a
/// label of the reference file, the group with one of its codes is taken; groups that the file names themselves are not,
/// because two of them may share a code (D-14).
/// </summary>
public static class CourseGroupLookup
{
    /// <param name="groups">With their <see cref="CourseGroup.Codes"/> loaded.</param>
    /// <param name="reference">The importer's reference file.</param>
    public static Dictionary<string, CourseGroup> ByLabel(IReadOnlyCollection<CourseGroup> groups, ImportReference reference)
    {
        var map = groups.ToDictionary(g => g.Label, StringComparer.OrdinalIgnoreCase);
        var inFile = reference.CourseGroups.Select(r => r.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = groups.Where(g => !g.IsPlaceholder && !inFile.Contains(g.Label)).OrderBy(g => g.Id).ToList();
        foreach (var r in reference.CourseGroups.Where(r => !map.ContainsKey(r.Label)))
            if (added.FirstOrDefault(g => g.Codes.Any(c => r.Codes.Contains(c.Code, StringComparer.OrdinalIgnoreCase))) is { } g) map[r.Label] = g;
        return map;
    }
}
