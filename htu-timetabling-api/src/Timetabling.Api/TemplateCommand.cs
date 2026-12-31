using Microsoft.EntityFrameworkCore;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api;

/// <summary>
/// Command-line template copy (FR-054, D-26: weights are edited in named templates; the default stays as it is):
/// <c>dotnet run --project src/Timetabling.Api -- template "&lt;new name&gt;" SC-002=200 [RULE=WEIGHT …]</c>.
/// Copies the default template under a new name (or updates that template if it exists) with the given weights.
/// </summary>
public static class TemplateCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string name, IEnumerable<string> settings)
    {
        var changes = new Dictionary<string, int>();
        foreach (var s in settings)
        {
            var parts = s.Split('=');
            if (parts.Length != 2 || !int.TryParse(parts[1], out var w) || w < 0)
            {
                Console.Error.WriteLine($"Expected RULE=WEIGHT, got '{s}'");
                return 2;
            }
            changes[parts[0].Trim()] = w;
        }

        var factory = services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var source = await db.ConstraintTemplates.Include(t => t.Rules).SingleAsync(t => t.IsDefault);
        var template = await db.ConstraintTemplates.Include(t => t.Rules).SingleOrDefaultAsync(t => t.Name == name);
        if (template is null)
        {
            template = new ConstraintTemplate
            {
                Name = name, IsDefault = false,
                Rules = source.Rules.Select(r => new RuleSetting { RuleId = r.RuleId, Enabled = r.Enabled, Weight = r.Weight }).ToList(),
            };
            db.ConstraintTemplates.Add(template);
        }
        foreach (var (rule, weight) in changes)
        {
            var setting = template.Rules.SingleOrDefault(r => r.RuleId == rule);
            if (setting is null || setting.Weight is null)
            {
                Console.Error.WriteLine($"{rule} is not a weighted soft rule in the template.");
                return 2;
            }
            setting.Weight = weight;
        }
        await db.SaveChangesAsync();
        Console.WriteLine($"Template '{template.Name}' (id {template.Id}): " +
                          string.Join(", ", template.Rules.Where(r => r.Weight is not null).OrderBy(r => r.RuleId).Select(r => $"{r.RuleId}={r.Weight}{(r.Enabled ? "" : " (off)")}")));
        return 0;
    }
}
