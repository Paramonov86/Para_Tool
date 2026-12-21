using System.Text.RegularExpressions;

namespace ParaTool.Core.Artifacts;

/// <summary>
/// A passive has no aura fields of its own: it is an aura when it applies a status that
/// carries an AuraRadius. This finds that status and its radius.
/// </summary>
public static partial class PassiveAura
{
    [GeneratedRegex(@"ApplyStatus\(\s*([A-Za-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ApplyStatusRegex();

    /// <summary>
    /// Radius of the first status applied by the passive's functors that has an AuraRadius,
    /// or null when the passive is not an aura. <paramref name="auraRadiusOf"/> returns a
    /// status's AuraRadius, or null/empty when it has none.
    /// </summary>
    public static string? FindRadius(string? statsFunctors, Func<string, string?> auraRadiusOf)
    {
        if (string.IsNullOrWhiteSpace(statsFunctors)) return null;
        foreach (Match m in ApplyStatusRegex().Matches(statsFunctors))
        {
            var radius = auraRadiusOf(m.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(radius)) return radius.Trim();
        }
        return null;
    }
}
