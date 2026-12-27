using System.Globalization;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Pure matching, tab hierarchy resolution, item clone hygiene, and bulk-cap helpers for Stash Copy Withdraw (infinitestash).
/// Kept side-effect free so every edge case can be verified deterministically.
/// </summary>
public static class InfiniteStashMatcher
{
    public enum MatchReason
    {
        None = 0,
        TabNameMarker,
        FolderNameMarker,
        TabTypeRule,
        ManualCommand,
    }

    public readonly record struct ResolvedTab(
        int Index,
        string Name,
        byte Type,
        int? FolderIndex,
        string? FolderName);

    static readonly char[] MarkerSeparators = [',', ';', '|', '，', '；'];

    static readonly Dictionary<string, byte> TabTypeByKey = new(StringComparer.OrdinalIgnoreCase)
    {
        ["normal"] = 0,
        ["premium"] = 1,
        ["currency"] = StashRules.Currency,
        ["unique"] = StashRules.Unique,
        ["map"] = StashRules.Map,
        ["divination"] = StashRules.Divination,
        ["quad"] = 7,
        ["essence"] = StashRules.Essence,
        ["fragment"] = StashRules.Fragment,
        ["delve"] = StashRules.Delve,
        ["blight"] = StashRules.Blight,
        ["ultimatum"] = StashRules.Ultimatum,
        ["delirium"] = StashRules.Delirium,
        ["flask"] = StashRules.Flask,
        ["gem"] = StashRules.Gem,
        ["breach"] = StashRules.Breach,
    };

    /// <summary>Parses comma/semicolon/pipe-separated name markers, trimming whitespace and dropping empty tokens so an
    /// empty or trailing-comma setting can never accidentally match every stash tab.</summary>
    public static IReadOnlyList<string> ParseMarkers(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (string part in raw.Split(MarkerSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = part.Trim();
            if (token.Length == 0) continue;
            if (seen.Add(token)) list.Add(token);
        }
        return list;
    }

    public static HashSet<byte> ParseTabTypes(IEnumerable<string>? keys)
    {
        var set = new HashSet<byte>();
        if (keys is null) return set;
        foreach (string key in keys)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (TabTypeByKey.TryGetValue(key.Trim(), out byte tabType))
                set.Add(tabType);
        }
        return set;
    }

    public static HashSet<int> ParseManualTabIds(string? raw)
    {
        var set = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(raw)) return set;
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id >= 0)
                set.Add(id);
        }
        return set;
    }

    public static string? SerializeManualTabIds(IEnumerable<int> tabIds)
    {
        int[] sorted = [.. tabIds.Where(i => i >= 0).Distinct().Order()];
        return sorted.Length == 0 ? null : string.Join(',', sorted);
    }

    /// <summary>Walks from any tab (including hidden Map/Unique/Breach child pages) up to its visible top-level tab
    /// and optional parent folder. Guarded against out-of-range indices and cycles; rejects hidden, folder, and trade
    /// tabs.</summary>
    public static ResolvedTab? ResolveTabHierarchy(IReadOnlyList<InstanceStash.Tab> records, int tab)
    {
        if (tab < 0 || tab >= records.Count) return null;

        int cur = tab;
        int hops = 0;
        const int maxHops = 4;
        while (records[cur].HiddenKey != 0)
        {
            if (++hops > maxHops) return null;
            ushort parent = records[cur].Parent;
            if (parent == ushort.MaxValue || parent >= records.Count || parent == cur) return null;
            cur = parent;
        }

        var top = records[cur];
        if (top.Hidden || top.Type is StashRules.Folder or StashRules.Trade)
            return null;

        int? folderIndex = null;
        string? folderName = null;
        if (top.Parent != ushort.MaxValue && top.Parent < records.Count && top.Parent != cur)
        {
            var folder = records[top.Parent];
            if (!folder.Hidden && folder.Type == StashRules.Folder)
            {
                folderIndex = top.Parent;
                folderName = folder.Name;
            }
        }

        return new ResolvedTab(cur, top.Name, top.Type, folderIndex, folderName);
    }

    public static bool MatchesAnyMarker(string? text, IReadOnlyList<string> markers)
    {
        if (string.IsNullOrEmpty(text) || markers.Count == 0) return false;
        for (int i = 0; i < markers.Count; i++)
        {
            if (text.Contains(markers[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static MatchReason EvaluateMatch(
        ResolvedTab resolved,
        IReadOnlyList<string> markers,
        bool matchFolderMarker,
        IReadOnlySet<byte> infiniteTabTypes,
        IReadOnlySet<int> manualTabs)
    {
        if (MatchesAnyMarker(resolved.Name, markers))
            return MatchReason.TabNameMarker;
        if (matchFolderMarker && resolved.FolderName is not null && MatchesAnyMarker(resolved.FolderName, markers))
            return MatchReason.FolderNameMarker;
        if (infiniteTabTypes.Contains(resolved.Type))
            return MatchReason.TabTypeRule;
        if (manualTabs.Contains(resolved.Index))
            return MatchReason.ManualCommand;
        return MatchReason.None;
    }

    /// <summary>Returns true for Currency/Essence CraftingSlot, Blight CraftingItem, and Blight anoint input slots so
    /// finished gear or placed anoint oils can always be removed cleanly. Currency bottom overflow slots and Delve /
    /// Ultimatum storage slots are intentionally NOT excluded.</summary>
    public static bool IsExcludedCraftingSlot(StashRules rules, byte tabType, int x, int y)
    {
        if (tabType is StashRules.Currency or StashRules.Essence or StashRules.Blight && rules.TakesAnything(tabType, x, y))
            return true;
        if (tabType == StashRules.Blight && rules.IsInputSlot(tabType, x, y))
            return true;
        return false;
    }

    /// <summary>Computes a bounded withdrawal amount for Ctrl + Right-Click bulk requests, preventing infinite loops
    /// while respecting the source stack size and ushort protocol limits.</summary>
    public static ushort CalculateBulkQuantity(ushort sourceStack, int stackLimit, string? mode, int maxStacks)
    {
        if (sourceStack == 0) return 0;
        int perStack = Math.Max(stackLimit, 1);
        string normalized = string.IsNullOrWhiteSpace(mode) ? "capped" : mode.Trim().ToLowerInvariant();
        return normalized switch
        {
            "onestack" => (ushort)Math.Min(sourceStack, perStack),
            "fillinventory" => sourceStack,
            _ => (ushort)Math.Min(sourceStack, Math.Min((long)Math.Clamp(maxStacks, 1, 60) * perStack, ushort.MaxValue)),
        };
    }

    /// <summary>Sanitizes an item snapshot for an independent withdrawn copy: clears SkillBarGemId (including on
    /// socketed gems) and strips transient TradeLockedHeaderFlag while preserving all persistent mods, quality,
    /// corruption, sockets, links, and stolen state.</summary>
    public static Item CloneForWithdraw(Item src, ushort? stackSizeOverride = null)
    {
        bool clearSkillBar = src.SkillBarGemId is not null;
        ushort cleanedFlags = (ushort)(src.HeaderFlags & ~Item.TradeLockedHeaderFlag);
        bool changeFlags = cleanedFlags != src.HeaderFlags;
        bool changeStack = stackSizeOverride is ushort qty && qty != src.StackSize;

        List<ItemSocket>? cleanedSockets = null;
        if (src.Sockets.Count > 0)
        {
            for (int i = 0; i < src.Sockets.Count; i++)
            {
                var sock = src.Sockets[i];
                if (sock.Gem is null) continue;
                var nextGem = CloneForWithdraw(sock.Gem);
                if (!ReferenceEquals(nextGem, sock.Gem))
                {
                    cleanedSockets ??= [.. src.Sockets];
                    cleanedSockets[i] = sock with { Gem = nextGem };
                }
            }
        }

        if (!clearSkillBar && !changeFlags && !changeStack && cleanedSockets is null)
            return src;

        return src with
        {
            SkillBarGemId = null,
            HeaderFlags = cleanedFlags,
            StackSize = stackSizeOverride ?? src.StackSize,
            Sockets = cleanedSockets ?? src.Sockets,
        };
    }
}
