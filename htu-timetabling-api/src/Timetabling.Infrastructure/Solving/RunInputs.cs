using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Timetabling.Domain.Entities;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Infrastructure.Solving;

/// <summary>
/// What a run was solved with (FR-046, NFR-010): its rules and weights, and a fingerprint of its data. Stored with the
/// run, because the template and the data can be edited afterwards.
/// </summary>
public static class RunInputs
{
    /// <summary>Every rule of the snapshot, the cost per change of a re-optimisation (SC-013) included.</summary>
    public static List<RunRule> Rules(ProblemInstance instance) =>
        instance.Rules.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new RunRule(r.Key, r.Value.Enabled, r.Value.Weight)).ToList();

    /// <summary>
    /// Equal = the same sections, courses, halls, instructors, answers, clash groups and locks, and the same starting
    /// timetable. The weights are left out: they are stored beside it, so two runs that differ only in their weights
    /// can be recognised.
    /// </summary>
    public static string DataFingerprint(ProblemInstance instance, Timetable? start) =>
        Fingerprint(new { instance = instance with { Rules = new Dictionary<string, RuleConfig>() }, start });

    /// <summary>
    /// Short hash of any data. Lists are sorted first, because the database may return the same rows in another order.
    /// The benchmark's file names depend on it (D-58): a change here would orphan the saved results.
    /// </summary>
    public static string Fingerprint(object data)
    {
        static string Canonical(JsonNode? node) => node switch
        {
            JsonObject o => $"{{{string.Join(',', o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}:{Canonical(p.Value)}"))}}}",
            JsonArray a => $"[{string.Join(',', a.Select(Canonical).Order(StringComparer.Ordinal))}]",
            null => "null",
            _ => node.ToJsonString(),
        };
        var text = Canonical(JsonSerializer.SerializeToNode(data, new JsonSerializerOptions { IncludeFields = true }));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
