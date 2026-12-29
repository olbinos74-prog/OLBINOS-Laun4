using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OLBINOS.Laun4.Services
{
    public enum ModDependencyIssue
    {
        MissingRequired,
        VersionMismatch,
        MissingRecommended,
        RecommendedVersionMismatch,
        ConflictPresent,
        BreaksPresent,
        IncompatiblePresent,
        DiscouragedPresent,
        UnknownVersionRequirement
    }

    public sealed class ModDependencyFinding
    {
        public string OwnerModId { get; init; } = "";
        public string TargetModId { get; init; } = "";
        public ModDependencyKind Kind { get; init; }
        public ModDependencyIssue Issue { get; init; }
        public string Details { get; init; } = "";
    }

    public sealed class ModDependencyReport
    {
        public IReadOnlyList<ModDependencyFinding> Findings { get; init; } =
            Array.Empty<ModDependencyFinding>();

        public int MissingRequiredCount =>
            Findings.Count(item => item.Issue == ModDependencyIssue.MissingRequired);

        public int VersionMismatchCount =>
            Findings.Count(item => item.Issue == ModDependencyIssue.VersionMismatch);

        public int BlockingIssueCount =>
            Findings.Count(item =>
                item.Issue == ModDependencyIssue.MissingRequired ||
                item.Issue == ModDependencyIssue.VersionMismatch ||
                item.Issue == ModDependencyIssue.BreaksPresent ||
                item.Issue == ModDependencyIssue.IncompatiblePresent);

        public int WarningCount =>
            Findings.Count(item =>
                item.Issue == ModDependencyIssue.MissingRecommended ||
                item.Issue == ModDependencyIssue.RecommendedVersionMismatch ||
                item.Issue == ModDependencyIssue.ConflictPresent ||
                item.Issue == ModDependencyIssue.DiscouragedPresent ||
                item.Issue == ModDependencyIssue.UnknownVersionRequirement);
    }

    /// <summary>
    /// Resolves declared mod relationships against metadata already installed in an instance.
    /// Unsupported version syntax is reported as unknown rather than guessed.
    /// </summary>
    public static class ModDependencyResolver
    {
        public static ModDependencyReport Resolve(
            IEnumerable<ModJarMetadata> installedMods,
            IReadOnlyDictionary<string, string>? providedComponents = null,
            string targetSide = "CLIENT")
        {
            if (installedMods == null)
                throw new ArgumentNullException(nameof(installedMods));

            // Materialize once: callers may pass a one-shot or deferred enumerable.
            List<ModJarMetadata> jars = installedMods.Where(jar => jar != null).ToList();

            Dictionary<string, List<string>> installed = new Dictionary<string, List<string>>(
                StringComparer.OrdinalIgnoreCase);

            foreach (ModJarMetadata jar in jars)
            {
                foreach (ModDeclarationMetadata declaration in jar.Mods)
                {
                    if (declaration == null || string.IsNullOrWhiteSpace(declaration.ModId))
                        continue;

                    AddVersion(installed, declaration.ModId, declaration.ModVersion);
                }
            }

            if (providedComponents != null)
            {
                foreach (KeyValuePair<string, string> component in providedComponents)
                {
                    if (!string.IsNullOrWhiteSpace(component.Key))
                        AddVersion(installed, component.Key, component.Value);
                }
            }

            List<ModDependencyFinding> findings = new List<ModDependencyFinding>();

            foreach (ModJarMetadata jar in jars)
            {
                foreach (ModDeclarationMetadata declaration in jar.Mods)
                {
                    if (declaration == null)
                        continue;

                    foreach (ModDependencyMetadata dependency in declaration.Dependencies)
                    {
                        // This preflight scan targets a specific physical runtime side.
                        // A dependency declared exclusively for the opposite side does
                        // not need to be installed in this instance.
                        if (IsDependencyForTargetSide(dependency.Side, targetSide))
                            EvaluateDependency(dependency, installed, findings);
                    }
                }
            }

            return new ModDependencyReport { Findings = findings };
        }

        private static bool IsDependencyForTargetSide(string dependencySide, string targetSide)
        {
            string dependency = (dependencySide ?? "").Trim();
            string target = (targetSide ?? "").Trim();

            // Empty metadata side is used by formats without side-specific declarations.
            if (dependency.Length == 0 ||
                dependency.Equals("BOTH", StringComparison.OrdinalIgnoreCase))
                return true;

            if (target.Length == 0 ||
                target.Equals("BOTH", StringComparison.OrdinalIgnoreCase))
                return true;

            if (dependency.Equals("CLIENT", StringComparison.OrdinalIgnoreCase))
                return !target.Equals("SERVER", StringComparison.OrdinalIgnoreCase);

            if (dependency.Equals("SERVER", StringComparison.OrdinalIgnoreCase))
                return !target.Equals("CLIENT", StringComparison.OrdinalIgnoreCase);

            // Unknown side values are not silently discarded.
            return true;
        }

        private static void AddVersion(
            Dictionary<string, List<string>> installed,
            string modId,
            string version)
        {
            if (!installed.TryGetValue(modId, out List<string>? versions))
            {
                versions = new List<string>();
                installed.Add(modId, versions);
            }

            versions.Add(version ?? "");
        }

        private static void EvaluateDependency(
            ModDependencyMetadata dependency,
            Dictionary<string, List<string>> installed,
            List<ModDependencyFinding> findings)
        {
            if (dependency == null || string.IsNullOrWhiteSpace(dependency.ModId))
                return;

            bool present = installed.TryGetValue(dependency.ModId, out List<string>? versions);

            switch (dependency.Kind)
            {
                case ModDependencyKind.Suggested:
                    // Fabric "suggests" is informational metadata, not dependency resolution.
                    return;

                case ModDependencyKind.Required:
                case ModDependencyKind.Optional:
                case ModDependencyKind.Recommended:
                    if (!present)
                    {
                        if (dependency.Kind == ModDependencyKind.Required && !dependency.IsOptional)
                        {
                            AddFinding(findings, dependency, ModDependencyIssue.MissingRequired,
                                "Required mod '" + dependency.ModId + "' is not installed.");
                        }
                        else if (dependency.Kind == ModDependencyKind.Recommended)
                        {
                            AddFinding(findings, dependency, ModDependencyIssue.MissingRecommended,
                                "Recommended mod '" + dependency.ModId + "' is not installed.");
                        }

                        return;
                    }

                    // Optional means absence is allowed, not that an installed version is ignored.
                    // A recommended mod with an unsupported version is a warning, not a blocker.
                    EvaluateInstalledVersion(
                        dependency,
                        versions!,
                        findings,
                        null,
                        dependency.Kind == ModDependencyKind.Recommended
                            ? ModDependencyIssue.RecommendedVersionMismatch
                            : ModDependencyIssue.VersionMismatch);
                    return;

                case ModDependencyKind.Conflicts:
                    if (present)
                        EvaluateInstalledVersion(dependency, versions!, findings,
                            ModDependencyIssue.ConflictPresent);
                    return;

                case ModDependencyKind.Breaks:
                    if (present)
                        EvaluateInstalledVersion(dependency, versions!, findings,
                            ModDependencyIssue.BreaksPresent);
                    return;

                case ModDependencyKind.Incompatible:
                    if (present)
                        EvaluateInstalledVersion(dependency, versions!, findings,
                            ModDependencyIssue.IncompatiblePresent);
                    return;

                case ModDependencyKind.Discouraged:
                    if (present)
                    {
                        // NeoForge discourages only the versions covered by the declared range.
                        EvaluateInstalledVersion(
                            dependency,
                            versions!,
                            findings,
                            ModDependencyIssue.DiscouragedPresent);
                    }
                    return;
            }
        }

        private static void EvaluateInstalledVersion(
            ModDependencyMetadata dependency,
            List<string> installedVersions,
            List<ModDependencyFinding> findings,
            ModDependencyIssue? presentIssue,
            ModDependencyIssue mismatchIssue = ModDependencyIssue.VersionMismatch)
        {
            if (installedVersions.Count != 1)
            {
                AddFinding(findings, dependency, ModDependencyIssue.UnknownVersionRequirement,
                    "More than one installed declaration exists for '" + dependency.ModId +
                    "'; its dependency version cannot be determined unambiguously.");
                return;
            }

            string installedVersion = installedVersions[0];
            string requirement = dependency.VersionRequirement?.Trim() ?? "";

            if (requirement.Length == 0 || requirement == "*")
            {
                if (presentIssue.HasValue)
                {
                    AddFinding(findings, dependency, presentIssue.Value,
                        "Mod '" + dependency.ModId + "' is present and violates a declared mod relationship.");
                }
                return;
            }

            bool? matches = IsVersionCompatible(installedVersion, requirement);
            if (matches == null)
            {
                AddFinding(findings, dependency, ModDependencyIssue.UnknownVersionRequirement,
                    "The version requirement '" + requirement + "' could not be evaluated safely.");
            }
            else if (presentIssue.HasValue && matches == true)
            {
                AddFinding(findings, dependency, presentIssue.Value,
                    "Installed mod '" + dependency.ModId + "' matches the declared incompatible range.");
            }
            else if (!presentIssue.HasValue && matches == false)
            {
                AddFinding(findings, dependency, mismatchIssue,
                    "Installed mod '" + dependency.ModId + "' does not satisfy '" + requirement + "'.");
            }
        }

        private static bool? IsVersionCompatible(string installedVersion, string requirement)
        {
            if (string.IsNullOrWhiteSpace(installedVersion) ||
                string.IsNullOrWhiteSpace(requirement))
                return null;

            string expression = requirement.Trim();

            // Fabric and Quilt metadata may encode alternative accepted ranges as JSON arrays.
            if (expression.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(expression);
                    if (document.RootElement.ValueKind != JsonValueKind.Array)
                        return IsMavenRangeCompatible(installedVersion, expression);

                    bool sawAlternative = false;
                    bool sawUnknown = false;

                    foreach (JsonElement alternative in document.RootElement.EnumerateArray())
                    {
                        // Numeric JSON arrays are not Fabric/Quilt alternatives; keep Maven ranges
                        // such as [1.0,2.0] on the Maven parser path.
                        if (alternative.ValueKind != JsonValueKind.String)
                            return IsMavenRangeCompatible(installedVersion, expression);

                        sawAlternative = true;
                        bool? result = IsSingleVersionRequirementCompatible(
                            installedVersion, alternative.GetString() ?? "");

                        if (result == true)
                            return true;

                        if (result == null)
                            sawUnknown = true;
                    }

                    if (!sawAlternative || sawUnknown)
                        return null;

                    return false;
                }
                catch (JsonException)
                {
                    // Not a JSON array: it may be a Maven interval such as [1.0,2.0).
                    return IsMavenRangeCompatible(installedVersion, expression);
                }
            }

            return IsSingleVersionRequirementCompatible(installedVersion, expression);
        }

        private static bool? IsSingleVersionRequirementCompatible(
            string installedVersion,
            string requirement)
        {
            string expression = requirement.Trim();

            if (expression.StartsWith("[", StringComparison.Ordinal) ||
                expression.StartsWith("(", StringComparison.Ordinal))
                return IsMavenRangeCompatible(installedVersion, expression);

            Match comparator = Regex.Match(
                expression,
                @"^(>=|>|<=|<|=)\s*(\d+(?:\.\d+){0,3})$");

            if (comparator.Success)
            {
                int? comparison = CompareVersions(installedVersion, comparator.Groups[2].Value);
                if (comparison == null)
                    return null;

                return comparator.Groups[1].Value switch
                {
                    ">=" => comparison >= 0,
                    ">" => comparison > 0,
                    "<=" => comparison <= 0,
                    "<" => comparison < 0,
                    _ => comparison == 0
                };
            }

            if (Regex.IsMatch(expression, @"^\d+(?:\.\d+){0,3}$"))
            {
                int? comparison = CompareVersions(installedVersion, expression);
                return comparison == null ? null : comparison == 0;
            }

            // Fabric/Quilt semantic predicates outside this conservative subset remain unknown.
            return null;
        }

        private static bool? IsMavenRangeCompatible(string installedVersion, string range)
        {
            if (range.Length < 2 ||
                (range[0] != '[' && range[0] != '(') ||
                (range[^1] != ']' && range[^1] != ')'))
                return null;

            string[] bounds = range.Substring(1, range.Length - 2).Split(',');

            if (bounds.Length == 1)
            {
                if (range[0] != '[' || range[^1] != ']')
                    return null;

                int? exact = CompareVersions(installedVersion, bounds[0].Trim());
                return exact == null ? null : exact == 0;
            }

            if (bounds.Length != 2)
                return null;

            int? lowerComparison = null;
            int? upperComparison = null;

            if (!string.IsNullOrWhiteSpace(bounds[0]))
            {
                lowerComparison = CompareVersions(installedVersion, bounds[0].Trim());
                if (lowerComparison == null)
                    return null;
            }

            if (!string.IsNullOrWhiteSpace(bounds[1]))
            {
                upperComparison = CompareVersions(installedVersion, bounds[1].Trim());
                if (upperComparison == null)
                    return null;
            }

            if (lowerComparison.HasValue &&
                (lowerComparison.Value < 0 ||
                 (lowerComparison.Value == 0 && range[0] == '(')))
                return false;

            if (upperComparison.HasValue &&
                (upperComparison.Value > 0 ||
                 (upperComparison.Value == 0 && range[^1] == ')')))
                return false;

            return true;
        }

        private static int? CompareVersions(string left, string right)
        {
            int[]? a = ParseNumericVersion(left);
            int[]? b = ParseNumericVersion(right);
            if (a == null || b == null)
                return null;

            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int av = i < a.Length ? a[i] : 0;
                int bv = i < b.Length ? b[i] : 0;
                if (av != bv)
                    return av.CompareTo(bv);
            }

            return 0;
        }

        private static int[]? ParseNumericVersion(string value)
        {
            // NeoForge mod versions commonly append the Minecraft target as build
            // metadata, for example 1.0.82+mc1.21.1. SemVer build metadata does
            // not change the precedence of the numeric version before '+'.
            int buildMetadataSeparator = value.IndexOf('+');
            if (buildMetadataSeparator >= 0)
            {
                if (buildMetadataSeparator == value.Length - 1)
                    return null;

                value = value.Substring(0, buildMetadataSeparator);
            }

            if (!Regex.IsMatch(value, @"^\d+(?:\.\d+){0,3}$"))
                return null;

            string[] parts = value.Split('.');
            int[] numbers = new int[parts.Length];

            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                    return null;
            }

            return numbers;
        }

        private static void AddFinding(
            List<ModDependencyFinding> findings,
            ModDependencyMetadata dependency,
            ModDependencyIssue issue,
            string details)
        {
            findings.Add(new ModDependencyFinding
            {
                OwnerModId = dependency.OwnerModId,
                TargetModId = dependency.ModId,
                Kind = dependency.Kind,
                Issue = issue,
                Details = details
            });
        }
    }
}