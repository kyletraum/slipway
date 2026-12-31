using System.Text.RegularExpressions;

namespace Slipway.Architecture;

/// <summary>
/// The threat model names the test that proves each defense. A renamed or deleted test would leave it
/// claiming a proof that is gone, so the names are looked up.
/// </summary>
public partial class ThreatModelTests
{
    [Fact]
    public void Each_defense_names_a_proof_that_exists()
    {
        var defenses = Defenses(File.ReadAllText(Path.Combine(Repository.Root, "docs", "threat-model.md")));
        Assert.True(defenses.Count >= 20, $"only {defenses.Count} defenses found");

        Assert.Empty(defenses.SelectMany(Problems));
    }

    [Theory]
    [InlineData("Nothing gets in.", "no proof")]
    [InlineData("Nothing gets in. `localhost`", "no proof")]
    [InlineData("Nothing gets in. `ThreatModelTests.Nobody_wrote_this_one`", "not found")]
    [InlineData("Nothing gets in. `AppNamesTests.Each_defense_names_a_proof_that_exists`", "not found")] // another class's
    [InlineData("Nothing gets in. `test_security.Judge.test_nobody_wrote_this_one`", "not found")]
    [InlineData("Nothing gets in. `no_such_script.py`", "not found")]
    [InlineData("Nothing gets in. `ThreatModelTests.Each_defense_names_a_proof_that_exists`", null)]
    [InlineData("Nothing gets in. `test_security.Images.test_every_scanner_is_pinned_by_its_digest`", null)]
    public void A_missing_proof_is_seen(string defense, string? problem)
    {
        var found = Problems(defense).ToList();
        if (problem is null)
            Assert.Empty(found);
        else
            Assert.Contains(problem, Assert.Single(found));
    }

    /// <summary>Each item under the heading "Defenses", with its lines joined.</summary>
    static List<string> Defenses(string document)
    {
        var section = document.ReplaceLineEndings("\n").Split("\n## ").Single(s => s.StartsWith("Defenses\n", StringComparison.Ordinal));
        return [.. Item().Matches(section).Select(m => m.Value.ReplaceLineEndings(" "))];
    }

    static IEnumerable<string> Problems(string defense)
    {
        var proofs = Proof().Matches(defense).Select(m => m.Groups[1].Value).ToList();
        if (proofs.Count == 0)
            return [$"no proof: {defense}"];
        return proofs.Where(p => !Exists(p)).Select(p => $"not found: {p}");
    }

    static bool Exists(string proof)
    {
        if (proof.EndsWith(".py", StringComparison.Ordinal))
            return File.Exists(Path.Combine(Repository.Root, "scripts", proof));
        var parts = proof.Split('.');
        if (parts.Length == 3)
            return Repository.Files("scripts", parts[0] + ".py").Select(File.ReadAllText)
                .Any(text => text.Contains($"class {parts[1]}(") && text.Contains($"def {parts[2]}("));
        return Repository.Files("tests", "*.cs").Select(File.ReadAllText)
            .Any(text => Regex.IsMatch(text, $@"\bclass {parts[0]}\b") && Regex.IsMatch(text, $@"public (async Task|Task|void) {parts[1]}\("));
    }

    [GeneratedRegex(@"^- .+(\n  .+)*", RegexOptions.Multiline)]
    private static partial Regex Item();

    /// <summary>`Class.Test`, `test_module.Class.test_name`, or a script that checks for itself.</summary>
    [GeneratedRegex(@"`(\w+Tests\.\w+|test_\w+\.\w+\.test_\w+|\w+\.py)`")]
    private static partial Regex Proof();
}
