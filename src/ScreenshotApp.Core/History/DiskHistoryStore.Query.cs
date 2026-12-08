using System.Globalization;

namespace ScreenshotApp.Core.History;

public sealed partial class DiskHistoryStore
{
    private static readonly char[] SearchSplitSeparators = [' ', '\t', '\r', '\n', '\u3000'];

    public IReadOnlyList<HistoryEntry> GetEntries()
    {
        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return [];
            }

            return _entries.Count == 0 ? [] : [.. _entries];
        }
    }

    public HistoryEntry? GetEntryById(string? entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return null;
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return null;
            }

            int index = FindEntryIndexLocked(entryId);
            return index >= 0 ? _entries[index] : null;
        }
    }

    public HistoryStats GetStats()
    {
        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return new HistoryStats(0, 0, 0L);
            }

            int pinnedCount = 0;
            long totalBytes = 0;

            for (int i = 0; i < _entries.Count; i++)
            {
                HistoryEntry entry = _entries[i];
                if (entry.IsPinned)
                {
                    pinnedCount++;
                }

                totalBytes += entry.TotalBytesLength;
            }

            return new HistoryStats(_entries.Count, pinnedCount, totalBytes);
        }
    }

    public IReadOnlyList<HistoryEntry> Query(HistoryQuery? query = null)
    {
        HistoryFilterKind filter = query?.Filter ?? HistoryFilterKind.All;
        string[] tokens = TokenizeSearchText(query?.SearchText);

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked() || _entries.Count == 0)
            {
                return [];
            }

            if (filter == HistoryFilterKind.All && tokens.Length == 0)
            {
                return [.. _entries];
            }

            List<HistoryEntry> matches = [];
            for (int i = 0; i < _entries.Count; i++)
            {
                HistoryEntry entry = _entries[i];
                if (!MatchesFilter(entry, filter))
                {
                    continue;
                }

                if (tokens.Length == 0 || MatchesAllTokens(entry, tokens))
                {
                    matches.Add(entry);
                }
            }

            return matches;
        }
    }

    public void CleanupOrphans()
    {
        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return;
            }

            CleanupOrphanFilesLocked();
        }
    }

    private static bool MatchesFilter(HistoryEntry entry, HistoryFilterKind filter)
    {
        return filter switch
        {
            HistoryFilterKind.All => true,
            HistoryFilterKind.Pinned => entry.IsPinned,
            HistoryFilterKind.Redacted => entry.IsRedacted,
            HistoryFilterKind.HasText => entry.HasOcrText,
            _ => true
        };
    }

    private static bool MatchesAllTokens(HistoryEntry entry, string[] tokens)
    {
        string? dateText = null;

        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (ContainsIgnoreCase(entry.SourceWindowTitle, token) ||
                ContainsIgnoreCase(entry.SourceProcessName, token) ||
                ContainsIgnoreCase(entry.OcrText, token))
            {
                continue;
            }

            dateText ??= FormatSearchableDate(entry.CapturedAtUtc);
            if (dateText.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static string FormatSearchableDate(DateTimeOffset capturedAtUtc)
    {
        DateTimeOffset local = capturedAtUtc.ToLocalTime();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{local:yyyy-MM-dd HH:mm:ss} {local:yyyy/MM/dd} {local:yyyyMMdd} {capturedAtUtc:yyyy-MM-dd}");
    }

    private static string[] TokenizeSearchText(string? searchText)
    {
        string sanitized = HistoryPrivacyFilter.SanitizeWindowTitle(searchText);
        if (string.IsNullOrEmpty(sanitized))
        {
            return [];
        }

        return sanitized.Split(
            SearchSplitSeparators,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool ContainsIgnoreCase(string? source, string token)
    {
        return !string.IsNullOrEmpty(source) &&
               source.Contains(token, StringComparison.OrdinalIgnoreCase);
    }
}
