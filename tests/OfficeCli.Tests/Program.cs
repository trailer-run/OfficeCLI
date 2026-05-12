using OfficeCli.Core;

var cases = new (string Latest, string Current, bool Expected)[]
{
    ("1.0.88-hangul.1", "1.0.88", true),
    ("1.0.88-hangul.2", "1.0.88-hangul.1", true),
    ("1.0.89", "1.0.88-hangul.2", true),
    ("1.0.88", "1.0.88-hangul.1", false),
    ("v1.0.88-hangul.1", "v1.0.88", true),
    ("1.0.88-hangul.1+abc123", "1.0.88", true),
};

var failures = new List<string>();
foreach (var (latest, current, expected) in cases)
{
    var actual = IsNewer(latest, current);
    if (actual != expected)
        failures.Add($"{latest} > {current}: expected {expected}, got {actual}");
}

if (failures.Count > 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
    return 1;
}

Console.WriteLine("UpdateChecker version ordering tests passed.");
return 0;

static bool IsNewer(string latest, string current)
{
    if (!ReleaseVersion.TryParse(latest, out var latestVersion)) return false;
    if (!ReleaseVersion.TryParse(current, out var currentVersion)) return false;
    return latestVersion.CompareTo(currentVersion) > 0;
}
