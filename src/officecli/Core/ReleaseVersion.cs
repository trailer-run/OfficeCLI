// Copyright 2025 OfficeCLI (officecli.ai)
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace OfficeCli.Core;

internal readonly record struct ReleaseVersion(int Major, int Minor, int Patch, int HangulPatch)
    : IComparable<ReleaseVersion>
{
    private static readonly Regex Pattern = new(
        @"^v?(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-hangul\.(?<hangul>\d+))?(?:[+\s].*)?$",
        RegexOptions.CultureInvariant);

    public int CompareTo(ReleaseVersion other)
    {
        var upstream = Major.CompareTo(other.Major);
        if (upstream != 0) return upstream;
        upstream = Minor.CompareTo(other.Minor);
        if (upstream != 0) return upstream;
        upstream = Patch.CompareTo(other.Patch);
        if (upstream != 0) return upstream;
        return HangulPatch.CompareTo(other.HangulPatch);
    }

    public static bool TryParse(string value, out ReleaseVersion version)
    {
        var match = Pattern.Match(value.Trim());
        if (!match.Success)
        {
            version = default;
            return false;
        }

        version = new ReleaseVersion(
            int.Parse(match.Groups["major"].Value),
            int.Parse(match.Groups["minor"].Value),
            int.Parse(match.Groups["patch"].Value),
            match.Groups["hangul"].Success ? int.Parse(match.Groups["hangul"].Value) : 0);
        return true;
    }
}
