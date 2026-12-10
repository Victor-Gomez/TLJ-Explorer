using TLJExplorer.Core.FileSystem;

namespace TLJExplorer.Services;

/// <summary>
/// Pure matching helpers for the VFS tree's type filter + search box (including full-text search
/// over dialogue subtitles stored in <see cref="FsNode.ExtendedInfo"/>).
/// </summary>
public static class TreeSearchFilter
{
    public static bool Matches(FsNode node, ResourceTypeFilter typeFilter, string searchText, bool hideLocalized)
    {
        if (hideLocalized && node.IsLocalized)
            return false;

        if (!typeFilter.Matches(node))
            return false;

        return searchText.Length == 0 || MatchesSearch(node, searchText);
    }

    public static bool MatchesSearch(FsNode node, string searchText)
    {
        if (node.DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase))
            return true;

        if (node.ExtendedInfo is { Length: > 0 } lines)
        {
            foreach (string line in lines)
            {
                if (!string.IsNullOrEmpty(line) && line.Contains(searchText, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public static string? ExtractSubtitleMatch(FsNode node, string searchText)
    {
        if (searchText.Length == 0 || node.ExtendedInfo is not { Length: > 0 } lines)
            return null;

        if (node.DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (string line in lines)
        {
            if (string.IsNullOrEmpty(line) || line.StartsWith('['))
                continue;
            if (line.Contains(searchText, StringComparison.OrdinalIgnoreCase))
                return line;
        }

        return null;
    }
}
