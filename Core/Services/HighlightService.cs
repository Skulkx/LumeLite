using System.Text.RegularExpressions;
using LumeLite.Core.Models;

namespace LumeLite.Core.Services;

/// <summary>Result of highlight rule evaluation. Hex colors in WPF ARGB format (#AARRGGBB).</summary>
public record HighlightResult(string ForegroundHex, string BackgroundHex, bool Bold);

public class HighlightService
{
    private sealed class CompiledRule
    {
        public required HighlightRule Rule { get; init; }
        public Regex? Regex { get; init; }
        public bool TimedOut { get; set; }
    }

    private readonly List<CompiledRule> _compiled = new();

    public void SetRules(IEnumerable<HighlightRule> rules)
    {
        _compiled.Clear();
        // Sorted ascending by Priority so that higher-Priority rules are evaluated last and
        // overwrite earlier matches — giving higher Priority numbers final say (last-wins semantics).
        foreach (var r in rules.Where(r => r.IsEnabled && !string.IsNullOrWhiteSpace(r.Pattern))
                               .OrderBy(r => r.Priority))
        {
            Regex? rx = null;
            if (r.MatchMode == TriggerMatchMode.Regex)
            {
                try { rx = new Regex(r.Pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout.Default); }
                catch { continue; }
            }
            _compiled.Add(new CompiledRule { Rule = r, Regex = rx });
        }
    }

    public HighlightResult? Evaluate(LogEntry entry)
    {
        HighlightResult? result = null;
        foreach (var compiled in _compiled)
        {
            if (compiled.TimedOut) continue;
            var rule = compiled.Rule;
            bool matches;
            try
            {
                matches = rule.MatchMode switch
                {
                    TriggerMatchMode.Regex => compiled.Regex?.IsMatch(entry.Message) ?? false,
                    TriggerMatchMode.Exact => string.Equals(entry.Message.Trim(), rule.Pattern.Trim(), StringComparison.OrdinalIgnoreCase),
                    _ => entry.Message.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase)
                      || entry.RawLine.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase)
                };
            }
            catch (RegexMatchTimeoutException)
            {
                // Skip this rule for the rest of the rule set instead of paying the timeout
                // on every visible row; other rules keep working.
                compiled.TimedOut = true;
                continue;
            }
            if (matches)
                result = new HighlightResult(rule.ForegroundColorHex, rule.BackgroundColorHex, rule.Bold);
        }
        return result;
    }
}
