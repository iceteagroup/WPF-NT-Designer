// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Text.RegularExpressions;

namespace WpfNT.Designer.ProjectSystem;

/// <summary>Which of a project's target frameworks the designer loads.</summary>
public static partial class TargetFrameworks
{
    /// <summary>
    /// The target framework of a project with several that the designer loads: the first of .NET 10 or later without a
    /// platform or for Windows (<c>net10.0</c>, <c>net10.0-windows</c>; WPF NT targets .NET 10 and the designer cannot
    /// load an Android or iOS build), else the first .NET Framework one (<c>net48</c>: WPF NT also targets .NET Framework
    /// 4.8, and the designer loads such a build on its own .NET), else the first of .NET 10 or later, else the first one.
    /// </summary>
    /// <param name="targets">The project's target frameworks, in its order.</param>
    /// <returns>The one to design.</returns>
    public static string Choose(IReadOnlyList<string> targets)
    {
        ArgumentOutOfRangeException.ThrowIfZero(targets.Count);
        string? netFramework = null;
        string? anyPlatform = null;
        foreach (string target in targets)
        {
            if (IsNetFramework(target))
            {
                netFramework ??= target;
                continue;
            }

            Match match = DotNetMoniker().Match(target);
            if (match.Success && int.Parse(match.Groups["major"].Value, CultureInfo.InvariantCulture) >= 10)
            {
                string platform = match.Groups["platform"].Value;
                if (platform.Length == 0 || platform.Equals("windows", StringComparison.OrdinalIgnoreCase))
                {
                    return target;
                }

                anyPlatform ??= target;
            }
        }

        return netFramework ?? anyPlatform ?? targets[0];
    }

    /// <summary>Whether a target framework moniker is a .NET Framework one: <c>net48</c>, <c>net472</c>, <c>net4.8</c>.</summary>
    /// <param name="target">The moniker.</param>
    /// <returns>Whether it names .NET Framework.</returns>
    public static bool IsNetFramework(string target) => NetFrameworkMoniker().IsMatch(target);

    [GeneratedRegex(@"^net(?<major>\d+)\.\d+(?:-(?<platform>[A-Za-z]+))?", RegexOptions.CultureInvariant)]
    private static partial Regex DotNetMoniker();

    [GeneratedRegex(@"^net(?:[1-4]\d{1,2}|[1-4]\.\d(?:\.\d)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NetFrameworkMoniker();
}
