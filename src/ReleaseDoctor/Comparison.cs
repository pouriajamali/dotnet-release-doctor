using System.Text.Json;

namespace ReleaseDoctor;

internal sealed record PackageChange(string Category, string Name, string Code, string? Before, string? After);

internal sealed record ComparisonReport
{
    public string Schema { get; init; } = "release-doctor-comparison-v1";
    public string ToolVersion { get; init; } = Contract.ToolVersion;
    public bool Complete { get; init; }
    public string Outcome { get; init; } = "incomplete";
    public int ExitCode { get; init; } = 1;
    public string Reason { get; init; } = "NOT_COMPLETED";
    public string? Input { get; init; }
    public List<PackageChange> Changes { get; init; } = [];
    public string InputProvenance => "UNVERIFIED";
    public string InstalledRuntime => "NOT_CHECKED";
    public string Startup => "NOT_EXECUTED";
    public string DependencyResolution => "NOT_PROVEN";
    public string Safety => "NOT_ASSESSED";
}

internal static class Comparison
{
    private sealed record Package(Snapshot Snapshot, List<FrameworkRequirement> Frameworks,
        string Target, Dictionary<string, string> Dependencies);

    internal static ComparisonReport Run(string baseline, string current, string destination, string entry, string rid)
    {
        string output = "", token = Guid.NewGuid().ToString("N");
        string? input = null;
        bool owned = false;
        ComparisonReport result;
        try
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                throw new Problem("HOST_UNSUPPORTED");
            if (rid is not ("win-x64" or "linux-x64"))
                throw new Problem("RID_UNSUPPORTED");
            Contract.Relative(entry);
            if (!entry.EndsWith(".dll", StringComparison.Ordinal))
                throw new Problem("ENTRY_UNSUPPORTED");

            input = "baseline";
            string beforeRoot = Snapshot.Normalize(baseline);
            input = "current";
            string afterRoot = Snapshot.Normalize(current);
            input = null;
            output = Snapshot.Normalize(destination);
            if (Overlap(beforeRoot, afterRoot))
                throw new Problem("COMPARISON_INPUT_COLLISION");
            if (Overlap(output, beforeRoot) || Overlap(output, afterRoot))
                throw new Problem("INPUT_REPORT_COLLISION");
            if (Directory.Exists(output) || File.Exists(output))
                throw new Problem("OUTPUT_EXISTS");
            Directory.CreateDirectory(output);
            Snapshot.NoLinks(output);
            using (var marker = new FileStream(Path.Combine(output, ".doctor-owned"), FileMode.CreateNew, FileAccess.Write))
                marker.Write(Contract.Utf8(token));
            owned = true;

            input = "baseline";
            Package before = ReadPackage(beforeRoot, entry, rid);
            input = "current";
            Package after = ReadPackage(afterRoot, entry, rid);

            List<PackageChange> changes = [];
            AddChanges(changes, "framework", "FRAMEWORK", "FRAMEWORK_VERSION_CHANGED",
                FrameworkValues(before, f => f.DeclaredVersion), FrameworkValues(after, f => f.DeclaredVersion));
            var beforePolicies = FrameworkValues(before, f => f.RollForward);
            var afterPolicies = FrameworkValues(after, f => f.RollForward);
            foreach (var name in beforePolicies.Keys.Intersect(afterPolicies.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
                if (beforePolicies[name] != afterPolicies[name])
                    changes.Add(new("framework", name, "FRAMEWORK_POLICY_CHANGED", beforePolicies[name], afterPolicies[name]));
            if (before.Target != after.Target)
                changes.Add(new("dependency", "runtimeTarget", "DEPS_TARGET_CHANGED", before.Target, after.Target));
            AddChanges(changes, "dependency", "DEPENDENCY", "DEPENDENCY_VERSION_CHANGED", before.Dependencies, after.Dependencies);
            AddChanges(changes, "file", "FILE", "FILE_CONTENT_CHANGED", FileHashes(before), FileHashes(after));

            input = "baseline";
            before.Snapshot.Recheck();
            input = "current";
            after.Snapshot.Recheck();
            input = null;
            result = new()
            {
                Complete = true,
                Outcome = changes.Count == 0 ? "identical" : "changed",
                ExitCode = 0,
                Reason = changes.Count == 0 ? "NO_PACKAGE_CHANGES" : "PACKAGE_CHANGES_FOUND",
                Changes = changes
            };
        }
        catch (Problem problem)
        {
            result = new() { Reason = problem.Code, Input = input };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            result = new() { Reason = "IO_OR_CONFIGURATION_FAILURE", Input = input };
        }

        if (owned)
        {
            try
            {
                Snapshot.NoLinks(output);
                string marker = Path.Combine(output, ".doctor-owned");
                Snapshot.NoLinks(marker);
                if (File.ReadAllText(marker) != token)
                    throw new Problem("OUTPUT_OWNERSHIP_CHANGED");
                string header = ".NET Release Doctor — static package comparison\n" +
                    $"{result.Outcome}: {result.Reason}\n" +
                    (result.Input is null ? "" : $"Input: {result.Input}\n") +
                    "Input provenance: UNVERIFIED; installed runtime: NOT_CHECKED; startup: NOT_EXECUTED; dependency resolution: NOT_PROVEN; safety: NOT_ASSESSED\n";
                var lines = result.Changes.Select(change =>
                    $"{change.Code} {change.Name}: {change.Before ?? "(absent)"} -> {change.After ?? "(absent)"}\n");
                ReportFiles.Write(output, header + string.Concat(lines), JsonSerializer.Serialize(result, Contract.Json) + "\n");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Problem)
            {
                result = new() { Reason = "REPORT_WRITE_FAILED" };
            }
        }
        return result;
    }

    private static bool Overlap(string first, string second) =>
        Snapshot.Nested(first, second) || Snapshot.Nested(second, first);

    private static Package ReadPackage(string root, string entry, string rid)
    {
        Snapshot snapshot = Snapshot.Capture(root);
        if (!snapshot.Files.ContainsKey(entry))
            throw new Problem("ENTRY_UNAVAILABLE");
        var frameworks = StaticChecks.Runtime(snapshot.ReadSmall(Path.ChangeExtension(entry, "runtimeconfig.json")));
        using var deps = Contract.ParseJson(snapshot.ReadSmall(Path.ChangeExtension(entry, "deps.json")));
        var (targetName, target) = StaticChecks.DepsTarget(deps.RootElement, entry, rid);
        Dictionary<string, string> dependencies = new(StringComparer.Ordinal);
        foreach (var library in target.EnumerateObject())
        {
            string[] identity = library.Name.Split('/');
            if (identity.Length != 2 || !ValidIdentityPart(identity[0], "._-") || !ValidIdentityPart(identity[1], ".+-"))
                throw new Problem("DEPENDENCY_IDENTITY_UNSUPPORTED");
            if (!dependencies.TryAdd(identity[0], identity[1]))
                throw new Problem("AMBIGUOUS_DEPENDENCY", true);
        }
        return new(snapshot, frameworks, targetName, dependencies);
    }

    private static bool ValidIdentityPart(string value, string punctuation) =>
        value.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || punctuation.Contains(c));

    private static Dictionary<string, string> FrameworkValues(Package package, Func<FrameworkRequirement, string> select) =>
        package.Frameworks.ToDictionary(f => f.Name, select, StringComparer.Ordinal);

    private static Dictionary<string, string> FileHashes(Package package) =>
        package.Snapshot.Files.ToDictionary(file => file.Key, file => file.Value.Sha256, StringComparer.Ordinal);

    private static void AddChanges(List<PackageChange> changes, string category, string reasonPrefix, string changedReason,
        IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        foreach (string name in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            string? oldValue = before.GetValueOrDefault(name), newValue = after.GetValueOrDefault(name);
            if (oldValue == newValue)
                continue;
            string reason = oldValue is null ? reasonPrefix + "_ADDED" :
                newValue is null ? reasonPrefix + "_REMOVED" : changedReason;
            changes.Add(new(category, name, reason, oldValue, newValue));
        }
    }
}
