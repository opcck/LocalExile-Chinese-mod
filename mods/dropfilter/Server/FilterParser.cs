using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace DropFilter;

internal enum BlockKind : byte { Show, Hide, Minimal }

internal enum CompareOp : byte { Eq, ExactEq, NotEq, Gt, Ge, Lt, Le }

internal enum NumericField : byte
{
    Rarity,
    ItemLevel,
    DropLevel,
    AreaLevel,
    Quality,
    StackSize,
    MapTier,
    LinkedSockets,
    GemLevel,
    Width,
    Height,
    MemoryStrands,
    BaseArmour,
    BaseEvasion,
    BaseEnergyShield,
    BaseWard,
    BaseDefencePercentile,
    CorruptedMods,
    HasSearingExarchImplicit,
    HasEaterOfWorldsImplicit,
    EnchantmentPassiveNum,
}

internal enum BoolField : byte
{
    Corrupted,
    Identified,
    Mirrored,
    SynthesisedItem,
    FracturedItem,
    ShaperItem,
    ElderItem,
    AnyEnchantment,
    BlightedMap,
    UberBlightedMap,
    TransfiguredGem,
    Foulborn,
    Vestigial,
    Replica,
    Split,
    HasImplicitMod,
    Scourged,
    ZanaMemory,
}

internal readonly record struct NumericCond(NumericField Field, CompareOp Op, int Value);

internal readonly record struct BoolCond(BoolField Field, bool Expected);

internal readonly record struct StringListCond(
    string[] Values,
    bool Exact,
    bool Negated,
    bool HasUnmappedLocalized);

internal readonly record struct SocketSpec(
    CompareOp Op,
    int Count,
    byte R,
    byte G,
    byte B,
    byte W,
    byte A,
    byte D,
    bool HasColours);

internal readonly record struct RarityCond(bool IsMask, byte Mask, CompareOp Op, int SingleValue);

internal readonly record struct SocketCond(SocketSpec[] Alternatives);

internal readonly record struct InfluenceCond(
    bool MatchNone,
    ItemInfluence Mask,
    bool ExactAll);

internal readonly record struct ExplicitModCond(
    CompareOp CountOp,
    int CountValue,
    string[] ModNames,
    bool Exact,
    bool HasUnmappedLocalized);

internal sealed class FilterBlock
{
    public int LineNumber;
    public BlockKind Kind;
    public bool Continue;

    // Pre-resolved class filter (null = matches every item class).
    public bool HasClassCond;
    public HashSet<int>? AllowedClassRows;
    public bool ClassHasUnmappedLocalized;

    public List<StringListCond>? BaseTypes;
    public List<StringListCond>? TransfiguredGemNames;
    public List<RarityCond>? Rarities;
    public List<NumericCond>? Numerics;
    public List<BoolCond>? Bools;
    public List<SocketCond>? Sockets;
    public List<SocketCond>? SocketGroups;
    public List<InfluenceCond>? Influences;
    public List<ExplicitModCond>? ExplicitMods;
    public List<StringListCond>? EnchantmentPassiveNodes;

    // Fail-open metadata.
    public bool HasUnknownCondition;
    public bool HideDisabled;
    public bool ShowConservativeAllow;
    public List<string>? UnknownKeywords;

    public bool NeedsSockets => Sockets is { Count: > 0 } || SocketGroups is { Count: > 0 }
        || (Numerics is not null && Numerics.Any(n => n.Field == NumericField.LinkedSockets));
}

internal sealed class CompiledFilter
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required DateTime LoadedUtc { get; init; }
    public required FilterBlock[] AllBlocks { get; init; }
    public required FilterBlock[][] BucketsByClassRow { get; init; }
    public required FilterBlock[] FallbackBucket { get; init; }
    public required int MaxClassRow { get; init; }
    public required int ShowCount { get; init; }
    public required int HideCount { get; init; }
    public required int MinimalCount { get; init; }
    public required int DisabledHideCount { get; init; }
    public required int ExtractedBilingualBaseCount { get; init; }
    public required string[] UnknownKeywords { get; init; }

    public FilterBlock[] BucketFor(int classRow) =>
        classRow >= 0 && classRow <= MaxClassRow ? BucketsByClassRow[classRow] : FallbackBucket;
}

internal sealed class ItemClassTable
{
    public sealed record Entry(int Row, string Id, string Name);

    public readonly Entry[] Entries;
    public readonly int MaxRow;
    public readonly int QuestClassRow = -1;
    public readonly int GoldClassRow = -1;
    public readonly int AtlasUpgradeClassRow = -1;
    public readonly int StackableCurrencyClassRow = -1;
    public readonly int CurrencyClassRow = -1;

    public ItemClassTable()
    {
        var list = new List<Entry>();
        int maxRow = 0;
        if (ClientTables.Has("ItemClasses"))
        {
            var table = ClientTables.Table("ItemClasses");
            for (int row = 0; row < table.Count; row++)
            {
                var r = table[row];
                string id = r.TextOrNull("Id") ?? "";
                string name = r.TextOrNull("Name") ?? "";
                list.Add(new(row, id, name));
                if (row > maxRow) maxRow = row;
                if (id.Equals("QuestItem", StringComparison.OrdinalIgnoreCase)) QuestClassRow = row;
                else if (id.Equals("Gold", StringComparison.OrdinalIgnoreCase)) GoldClassRow = row;
                else if (id.Equals("AtlasUpgradeItem", StringComparison.OrdinalIgnoreCase)) AtlasUpgradeClassRow = row;
                else if (id.Equals("StackableCurrency", StringComparison.OrdinalIgnoreCase)) StackableCurrencyClassRow = row;
                else if (id.Equals("Currency", StringComparison.OrdinalIgnoreCase)) CurrencyClassRow = row;
            }
        }
        Entries = [.. list];
        MaxRow = maxRow;
    }

    public HashSet<int> ResolveClassRows(string[] patterns, bool exact, bool negated)
    {
        var matched = new HashSet<int>();
        for (int i = 0; i < Entries.Length; i++)
        {
            var e = Entries[i];
            bool hit = false;
            for (int p = 0; p < patterns.Length; p++)
            {
                string pat = patterns[p];
                if (pat.Length == 0) continue;
                if (exact)
                {
                    if (e.Name.Equals(pat, StringComparison.OrdinalIgnoreCase)
                        || e.Id.Equals(pat, StringComparison.OrdinalIgnoreCase))
                    {
                        hit = true;
                        break;
                    }
                }
                else
                {
                    if (e.Name.Contains(pat, StringComparison.OrdinalIgnoreCase)
                        || e.Id.Contains(pat, StringComparison.OrdinalIgnoreCase))
                    {
                        hit = true;
                        break;
                    }
                }
            }
            if (negated ? !hit : hit)
                matched.Add(e.Row);
        }
        return matched;
    }
}

internal static class FilterParser
{
    static readonly HashSet<string> ActionKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SetFontSize",
        "SetTextColor",
        "SetBorderColor",
        "SetBackgroundColor",
        "PlayAlertSound",
        "PlayAlertSoundPositional",
        "CustomAlertSound",
        "CustomAlertSoundOptional",
        "DisableDropSound",
        "DisableDropSoundIfAlertSound",
        "EnableDropSound",
        "EnableDropSoundIfAlertSound",
        "MinimapIcon",
        "PlayEffect",
    };

    public static CompiledFilter ParseFile(string filePath, ItemClassTable classTable)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        string text = reader.ReadToEnd();
        return ParseText(filePath, text, classTable);
    }

    public static CompiledFilter ParseText(string filePath, string text, ItemClassTable classTable)
    {
        var blocks = new List<FilterBlock>(256);
        var unknownSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int bilingualExtracted = 0;

        FilterBlock? current = null;
        int lineNumber = 0;

        using var sr = new StringReader(text);
        string? rawLine;
        while ((rawLine = sr.ReadLine()) is not null)
        {
            lineNumber++;
            var tokens = TokenizeLine(rawLine);
            if (tokens.Count == 0) continue;

            string first = tokens[0];
            if (first.Equals("Show", StringComparison.OrdinalIgnoreCase))
            {
                current = new FilterBlock { LineNumber = lineNumber, Kind = BlockKind.Show };
                blocks.Add(current);
                continue;
            }
            if (first.Equals("Hide", StringComparison.OrdinalIgnoreCase))
            {
                current = new FilterBlock { LineNumber = lineNumber, Kind = BlockKind.Hide };
                blocks.Add(current);
                continue;
            }
            if (first.Equals("Minimal", StringComparison.OrdinalIgnoreCase))
            {
                current = new FilterBlock { LineNumber = lineNumber, Kind = BlockKind.Minimal };
                blocks.Add(current);
                continue;
            }

            if (current is null) continue;

            if (first.Equals("Continue", StringComparison.OrdinalIgnoreCase))
            {
                current.Continue = true;
                continue;
            }

            if (ActionKeywords.Contains(first))
                continue;

            ParseCondition(current, first, tokens, classTable, unknownSet, ref bilingualExtracted);
        }

        // Finalize fail-open flags and build per-ClassRow pre-compiled buckets.
        int showCount = 0, hideCount = 0, minimalCount = 0, disabledHideCount = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (b.Kind == BlockKind.Show) showCount++;
            else if (b.Kind == BlockKind.Hide) hideCount++;
            else minimalCount++;

            bool hasUnmapped = b.ClassHasUnmappedLocalized
                || (b.BaseTypes is not null && b.BaseTypes.Any(x => x.HasUnmappedLocalized))
                || (b.TransfiguredGemNames is not null && b.TransfiguredGemNames.Any(x => x.HasUnmappedLocalized))
                || (b.ExplicitMods is not null && b.ExplicitMods.Any(x => x.HasUnmappedLocalized))
                || (b.EnchantmentPassiveNodes is not null && b.EnchantmentPassiveNodes.Any(x => x.HasUnmappedLocalized));

            if (b.Kind == BlockKind.Hide)
            {
                if (b.HasUnknownCondition || hasUnmapped)
                {
                    b.HideDisabled = true;
                    disabledHideCount++;
                }
            }
            else if (hasUnmapped)
            {
                // A Show/Minimal block carrying an unmappable localized string conservatively allows when all other conditions match.
                b.ShowConservativeAllow = true;
            }
        }

        int maxRow = classTable.MaxRow;
        var bucketLists = new List<FilterBlock>[maxRow + 1];
        for (int r = 0; r <= maxRow; r++) bucketLists[r] = [];
        var fallback = new List<FilterBlock>();

        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (b.Kind == BlockKind.Hide && b.HideDisabled)
                continue;

            if (!b.HasClassCond || b.ClassHasUnmappedLocalized || b.AllowedClassRows is null)
            {
                for (int r = 0; r <= maxRow; r++) bucketLists[r].Add(b);
                fallback.Add(b);
            }
            else
            {
                foreach (int r in b.AllowedClassRows)
                {
                    if (r >= 0 && r <= maxRow)
                        bucketLists[r].Add(b);
                }
            }
        }

        var buckets = new FilterBlock[maxRow + 1][];
        for (int r = 0; r <= maxRow; r++) buckets[r] = [.. bucketLists[r]];

        return new CompiledFilter
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            LoadedUtc = DateTime.UtcNow,
            AllBlocks = [.. blocks],
            BucketsByClassRow = buckets,
            FallbackBucket = [.. fallback],
            MaxClassRow = maxRow,
            ShowCount = showCount,
            HideCount = hideCount,
            MinimalCount = minimalCount,
            DisabledHideCount = disabledHideCount,
            ExtractedBilingualBaseCount = bilingualExtracted,
            UnknownKeywords = [.. unknownSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)],
        };
    }

    static void ParseCondition(
        FilterBlock block,
        string keyword,
        List<string> tokens,
        ItemClassTable classTable,
        HashSet<string> unknownSet,
        ref int bilingualExtracted)
    {
        if (tokens.Count < 2)
        {
            MarkUnknown(block, keyword, unknownSet);
            return;
        }

        switch (keyword.ToLowerInvariant())
        {
            case "class":
            {
                var cond = ParseStringList(tokens, 1, extractBilingual: true, ref bilingualExtracted);
                var rows = classTable.ResolveClassRows(cond.Values, cond.Exact, cond.Negated);
                if (!block.HasClassCond)
                {
                    block.HasClassCond = true;
                    block.AllowedClassRows = rows;
                }
                else if (block.AllowedClassRows is not null)
                {
                    block.AllowedClassRows.IntersectWith(rows);
                }
                if (cond.HasUnmappedLocalized)
                    block.ClassHasUnmappedLocalized = true;
                return;
            }
            case "basetype":
            {
                var cond = ParseStringList(tokens, 1, extractBilingual: true, ref bilingualExtracted);
                (block.BaseTypes ??= []).Add(cond);
                return;
            }
            case "enchantmentpassivenode":
            {
                var cond = ParseStringList(tokens, 1, extractBilingual: true, ref bilingualExtracted);
                (block.EnchantmentPassiveNodes ??= []).Add(cond);
                return;
            }
            case "rarity":
            {
                if (TryParseRarityCond(tokens, 1, out var cond))
                    (block.Rarities ??= []).Add(cond);
                else
                    MarkUnknown(block, keyword, unknownSet);
                return;
            }
            case "itemlevel": AddNumeric(block, NumericField.ItemLevel, tokens, keyword, unknownSet); return;
            case "droplevel": AddNumeric(block, NumericField.DropLevel, tokens, keyword, unknownSet); return;
            case "arealevel": AddNumeric(block, NumericField.AreaLevel, tokens, keyword, unknownSet); return;
            case "quality": AddNumeric(block, NumericField.Quality, tokens, keyword, unknownSet); return;
            case "stacksize": AddNumeric(block, NumericField.StackSize, tokens, keyword, unknownSet); return;
            case "maptier": AddNumeric(block, NumericField.MapTier, tokens, keyword, unknownSet); return;
            case "linkedsockets": AddNumeric(block, NumericField.LinkedSockets, tokens, keyword, unknownSet); return;
            case "gemlevel": AddNumeric(block, NumericField.GemLevel, tokens, keyword, unknownSet); return;
            case "width": AddNumeric(block, NumericField.Width, tokens, keyword, unknownSet); return;
            case "height": AddNumeric(block, NumericField.Height, tokens, keyword, unknownSet); return;
            case "memorystrands": AddNumeric(block, NumericField.MemoryStrands, tokens, keyword, unknownSet); return;
            case "basearmour": AddNumeric(block, NumericField.BaseArmour, tokens, keyword, unknownSet); return;
            case "baseevasion": AddNumeric(block, NumericField.BaseEvasion, tokens, keyword, unknownSet); return;
            case "baseenergyshield": AddNumeric(block, NumericField.BaseEnergyShield, tokens, keyword, unknownSet); return;
            case "baseward": AddNumeric(block, NumericField.BaseWard, tokens, keyword, unknownSet); return;
            case "basedefencepercentile": AddNumeric(block, NumericField.BaseDefencePercentile, tokens, keyword, unknownSet); return;
            case "corruptedmods": AddNumeric(block, NumericField.CorruptedMods, tokens, keyword, unknownSet); return;
            case "hassearingexarchimplicit": AddNumeric(block, NumericField.HasSearingExarchImplicit, tokens, keyword, unknownSet); return;
            case "haseaterofworldsimplicit": AddNumeric(block, NumericField.HasEaterOfWorldsImplicit, tokens, keyword, unknownSet); return;
            case "enchantmentpassivenum": AddNumeric(block, NumericField.EnchantmentPassiveNum, tokens, keyword, unknownSet); return;

            case "corrupted": AddBool(block, BoolField.Corrupted, tokens, keyword, unknownSet); return;
            case "identified": AddBool(block, BoolField.Identified, tokens, keyword, unknownSet); return;
            case "mirrored": AddBool(block, BoolField.Mirrored, tokens, keyword, unknownSet); return;
            case "synthesiseditem": AddBool(block, BoolField.SynthesisedItem, tokens, keyword, unknownSet); return;
            case "fractureditem": AddBool(block, BoolField.FracturedItem, tokens, keyword, unknownSet); return;
            case "shaperitem": AddBool(block, BoolField.ShaperItem, tokens, keyword, unknownSet); return;
            case "elderitem": AddBool(block, BoolField.ElderItem, tokens, keyword, unknownSet); return;
            case "anyenchantment": AddBool(block, BoolField.AnyEnchantment, tokens, keyword, unknownSet); return;
            case "blightedmap": AddBool(block, BoolField.BlightedMap, tokens, keyword, unknownSet); return;
            case "uberblightedmap": AddBool(block, BoolField.UberBlightedMap, tokens, keyword, unknownSet); return;
            case "transfiguredgem":
            {
                // Supports both boolean (`TransfiguredGem True|False`) and name list (`TransfiguredGem "Gem A" "Gem B"`).
                int idx = 1;
                if (idx < tokens.Count && (tokens[idx] is "=" or "==")) idx++;
                if (idx == tokens.Count - 1 && (tokens[idx].Equals("True", StringComparison.OrdinalIgnoreCase)
                    || tokens[idx].Equals("False", StringComparison.OrdinalIgnoreCase)))
                {
                    AddBool(block, BoolField.TransfiguredGem, tokens, keyword, unknownSet);
                }
                else
                {
                    var cond = ParseStringList(tokens, 1, extractBilingual: true, ref bilingualExtracted);
                    if (cond.Values.Length > 0)
                    {
                        (block.Bools ??= []).Add(new(BoolField.TransfiguredGem, true));
                        (block.TransfiguredGemNames ??= []).Add(cond);
                    }
                    else
                    {
                        MarkUnknown(block, keyword, unknownSet);
                    }
                }
                return;
            }
            case "foulborn": AddBool(block, BoolField.Foulborn, tokens, keyword, unknownSet); return;
            case "vestigial": AddBool(block, BoolField.Vestigial, tokens, keyword, unknownSet); return;
            case "replica": AddBool(block, BoolField.Replica, tokens, keyword, unknownSet); return;
            case "split": AddBool(block, BoolField.Split, tokens, keyword, unknownSet); return;
            case "hasimplicitmod": AddBool(block, BoolField.HasImplicitMod, tokens, keyword, unknownSet); return;
            case "scourged": AddBool(block, BoolField.Scourged, tokens, keyword, unknownSet); return;
            case "zanamemory": AddBool(block, BoolField.ZanaMemory, tokens, keyword, unknownSet); return;

            case "sockets":
            {
                if (TryParseSocketCond(tokens, 1, out var spec))
                    (block.Sockets ??= []).Add(spec);
                else
                    MarkUnknown(block, keyword, unknownSet);
                return;
            }
            case "socketgroup":
            {
                if (TryParseSocketCond(tokens, 1, out var spec))
                    (block.SocketGroups ??= []).Add(spec);
                else
                    MarkUnknown(block, keyword, unknownSet);
                return;
            }
            case "hasinfluence":
            {
                if (TryParseInfluence(tokens, 1, out var cond))
                    (block.Influences ??= []).Add(cond);
                else
                    MarkUnknown(block, keyword, unknownSet);
                return;
            }
            case "hasexplicitmod":
            {
                if (TryParseExplicitMod(tokens, 1, out var cond))
                    (block.ExplicitMods ??= []).Add(cond);
                else
                    MarkUnknown(block, keyword, unknownSet);
                return;
            }
            default:
                MarkUnknown(block, keyword, unknownSet);
                return;
        }
    }

    static void MarkUnknown(FilterBlock block, string keyword, HashSet<string> unknownSet)
    {
        block.HasUnknownCondition = true;
        (block.UnknownKeywords ??= []).Add(keyword);
        unknownSet.Add(keyword);
    }

    static void AddNumeric(FilterBlock block, NumericField field, List<string> tokens, string keyword, HashSet<string> unknownSet)
    {
        int idx = 1;
        CompareOp op = CompareOp.Eq;
        if (TryConsumeOp(tokens, ref idx, out var parsedOp, out string? attachedValue))
        {
            op = parsedOp;
            if (attachedValue is not null)
            {
                if (int.TryParse(attachedValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                {
                    (block.Numerics ??= []).Add(new(field, op, v));
                    return;
                }
                MarkUnknown(block, keyword, unknownSet);
                return;
            }
        }
        if (idx < tokens.Count && int.TryParse(tokens[idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
        {
            (block.Numerics ??= []).Add(new(field, op, val));
            return;
        }
        MarkUnknown(block, keyword, unknownSet);
    }

    static void AddBool(FilterBlock block, BoolField field, List<string> tokens, string keyword, HashSet<string> unknownSet)
    {
        int idx = 1;
        if (idx < tokens.Count && (tokens[idx] is "=" or "==")) idx++;
        if (idx < tokens.Count)
        {
            if (tokens[idx].Equals("True", StringComparison.OrdinalIgnoreCase))
            {
                (block.Bools ??= []).Add(new(field, true));
                return;
            }
            if (tokens[idx].Equals("False", StringComparison.OrdinalIgnoreCase))
            {
                (block.Bools ??= []).Add(new(field, false));
                return;
            }
        }
        MarkUnknown(block, keyword, unknownSet);
    }

    static bool TryParseRarityCond(List<string> tokens, int idx, out RarityCond cond)
    {
        cond = default;
        CompareOp op = CompareOp.Eq;
        string? attached = null;
        bool hasOp = TryConsumeOp(tokens, ref idx, out var parsedOp, out attached);
        if (hasOp) op = parsedOp;

        static int ParseRarityName(string raw) => raw.ToLowerInvariant() switch
        {
            "normal" => (int)ItemRarity.Normal,
            "magic" => (int)ItemRarity.Magic,
            "rare" => (int)ItemRarity.Rare,
            "unique" => (int)ItemRarity.Unique,
            _ => -1,
        };

        if (attached is not null)
        {
            int r = ParseRarityName(attached);
            if (r < 0) return false;
            cond = new(IsMask: false, Mask: 0, Op: op, SingleValue: r);
            return true;
        }

        if (idx >= tokens.Count) return false;

        // Multi-value list (e.g. `Rarity Normal Magic` or `Rarity Normal Magic Rare`) or equality set.
        if (tokens.Count - idx > 1)
        {
            if (hasOp && op is not (CompareOp.Eq or CompareOp.ExactEq or CompareOp.NotEq))
                return false;
            byte mask = 0;
            for (int i = idx; i < tokens.Count; i++)
            {
                int r = ParseRarityName(tokens[i]);
                if (r < 0) return false;
                mask |= (byte)(1 << r);
            }
            if (hasOp && op == CompareOp.NotEq)
                mask = (byte)(0x0F & ~mask);
            cond = new(IsMask: true, Mask: mask, Op: op, SingleValue: 0);
            return true;
        }

        int single = ParseRarityName(tokens[idx]);
        if (single < 0) return false;
        cond = new(IsMask: false, Mask: 0, Op: op, SingleValue: single);
        return true;
    }

    static StringListCond ParseStringList(List<string> tokens, int idx, bool extractBilingual, ref int bilingualExtracted)
    {
        bool exact = false;
        bool negated = false;
        if (idx < tokens.Count)
        {
            switch (tokens[idx])
            {
                case "==": exact = true; idx++; break;
                case "=": idx++; break;
                case "!=": negated = true; idx++; break;
                case "!==": exact = true; negated = true; idx++; break;
            }
        }

        var values = new List<string>(Math.Max(1, tokens.Count - idx));
        bool hasUnmappedLocalized = false;

        for (int i = idx; i < tokens.Count; i++)
        {
            string raw = tokens[i];
            if (raw.Length == 0) continue;
            if (!ContainsLocalizedScript(raw))
            {
                values.Add(raw);
            }
            else if (extractBilingual && TryExtractParenthesizedBase(raw, out string english))
            {
                values.Add(english);
                bilingualExtracted++;
            }
            else
            {
                values.Add(raw);
                hasUnmappedLocalized = true;
            }
        }

        return new([.. values], exact, negated, hasUnmappedLocalized);
    }

    static bool TryParseSocketCond(List<string> tokens, int idx, out SocketCond cond)
    {
        cond = default;
        bool explicitOp = TryConsumeOp(tokens, ref idx, out var parsedOp, out string? attached);

        var specs = new List<SocketSpec>(Math.Max(1, tokens.Count - idx + (attached is not null ? 1 : 0)));
        if (attached is not null)
        {
            if (!TryParseSingleSocketToken(attached, explicitOp, parsedOp, out var s)) return false;
            specs.Add(s);
        }
        for (int i = idx; i < tokens.Count; i++)
        {
            if (!TryParseSingleSocketToken(tokens[i], explicitOp, parsedOp, out var s)) return false;
            specs.Add(s);
        }
        if (specs.Count == 0) return false;
        cond = new([.. specs]);
        return true;
    }

    static bool TryParseSingleSocketToken(string raw, bool explicitOp, CompareOp parsedOp, out SocketSpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        int pos = 0;
        int count = -1;
        while (pos < raw.Length && char.IsAsciiDigit(raw[pos])) pos++;
        if (pos > 0)
        {
            if (!int.TryParse(raw.AsSpan(0, pos), NumberStyles.Integer, CultureInfo.InvariantCulture, out count))
                return false;
        }

        byte r = 0, g = 0, b = 0, w = 0, a = 0, d = 0;
        bool hasColours = false;
        for (int i = pos; i < raw.Length; i++)
        {
            hasColours = true;
            switch (char.ToUpperInvariant(raw[i]))
            {
                case 'R': r++; break;
                case 'G': g++; break;
                case 'B': b++; break;
                case 'W': w++; break;
                case 'A': a++; break;
                case 'D': d++; break;
                default: return false;
            }
        }

        if (count < 0 && !hasColours) return false;
        CompareOp op = explicitOp ? parsedOp : (hasColours ? CompareOp.Ge : CompareOp.Eq);

        spec = new(op, count, r, g, b, w, a, d, hasColours);
        return true;
    }

    static bool TryParseInfluence(List<string> tokens, int idx, out InfluenceCond cond)
    {
        cond = default;
        bool exactAll = false;
        if (idx < tokens.Count)
        {
            if (tokens[idx] == "==") { exactAll = true; idx++; }
            else if (tokens[idx] == "=") { idx++; }
        }
        if (idx >= tokens.Count) return false;

        if (tokens.Count - idx == 1 && tokens[idx].Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            cond = new(true, ItemInfluence.None, exactAll);
            return true;
        }

        ItemInfluence mask = ItemInfluence.None;
        for (int i = idx; i < tokens.Count; i++)
        {
            switch (tokens[i].ToLowerInvariant())
            {
                case "shaper": mask |= ItemInfluence.Shaper; break;
                case "elder": mask |= ItemInfluence.Elder; break;
                case "crusader": mask |= ItemInfluence.Crusader; break;
                case "redeemer": mask |= ItemInfluence.Redeemer; break;
                case "hunter": mask |= ItemInfluence.Hunter; break;
                case "warlord": mask |= ItemInfluence.Warlord; break;
                default: return false;
            }
        }
        cond = new(false, mask, exactAll);
        return mask != ItemInfluence.None;
    }

    static bool TryParseExplicitMod(List<string> tokens, int idx, out ExplicitModCond cond)
    {
        cond = default;
        CompareOp op = CompareOp.Ge;
        int countValue = 1;
        bool exact = false;

        // Supports: HasExplicitMod >=2 "A" "B", HasExplicitMod =1 "A", HasExplicitMod >= 2 "A", HasExplicitMod == "A", HasExplicitMod "A".
        if (idx < tokens.Count)
        {
            string t = tokens[idx];
            if (t == "==")
            {
                exact = true;
                idx++;
            }
            else if (TryParseOpPrefixWithInt(t, out var pOp, out int pVal))
            {
                op = pOp;
                countValue = pVal;
                idx++;
            }
            else if (TryParseBareOp(t, out var bareOp) && idx + 1 < tokens.Count
                && int.TryParse(tokens[idx + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int nextVal))
            {
                op = bareOp;
                countValue = nextVal;
                idx += 2;
            }
            else if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bareInt))
            {
                op = CompareOp.Ge;
                countValue = bareInt;
                idx++;
            }
        }

        if (idx >= tokens.Count) return false;
        var names = new List<string>(tokens.Count - idx);
        bool unmapped = false;
        for (int i = idx; i < tokens.Count; i++)
        {
            string s = tokens[i];
            if (s.Length == 0) continue;
            if (!ContainsLocalizedScript(s))
                names.Add(s);
            else if (TryExtractParenthesizedBase(s, out string eng))
                names.Add(eng);
            else
            {
                names.Add(s);
                unmapped = true;
            }
        }
        if (names.Count == 0) return false;
        cond = new(op, countValue, [.. names], exact, unmapped);
        return true;
    }

    static bool TryConsumeOp(List<string> tokens, ref int idx, out CompareOp op, out string? attachedValue)
    {
        op = CompareOp.Eq;
        attachedValue = null;
        if (idx >= tokens.Count) return false;
        string t = tokens[idx];

        if (TryParseBareOp(t, out op))
        {
            idx++;
            return true;
        }

        // Handle attached operator like ">=2", "<=10", "==1", "=1", ">5", "<3", "!=0".
        if (t.Length > 2 && (t.StartsWith(">=", StringComparison.Ordinal) || t.StartsWith("<=", StringComparison.Ordinal)
            || t.StartsWith("==", StringComparison.Ordinal) || t.StartsWith("!=", StringComparison.Ordinal)))
        {
            TryParseBareOp(t[..2], out op);
            attachedValue = t[2..];
            idx++;
            return true;
        }
        if (t.Length > 1 && (t[0] is '>' or '<' or '='))
        {
            TryParseBareOp(t[..1], out op);
            attachedValue = t[1..];
            idx++;
            return true;
        }
        return false;
    }

    static bool TryParseBareOp(string token, out CompareOp op)
    {
        switch (token)
        {
            case "=": op = CompareOp.Eq; return true;
            case "==": op = CompareOp.ExactEq; return true;
            case "!=": op = CompareOp.NotEq; return true;
            case ">": op = CompareOp.Gt; return true;
            case ">=": op = CompareOp.Ge; return true;
            case "<": op = CompareOp.Lt; return true;
            case "<=": op = CompareOp.Le; return true;
            default: op = default; return false;
        }
    }

    static bool TryParseOpPrefixWithInt(string token, out CompareOp op, out int value)
    {
        op = default;
        value = 0;
        if (token.Length > 2 && TryParseBareOp(token[..2], out op)
            && int.TryParse(token.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        if (token.Length > 1 && TryParseBareOp(token[..1], out op)
            && int.TryParse(token.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    /// <summary>
    /// Returns true for non-Latin localized scripts (CJK, Cyrillic, Korean, Thai, etc.) while treating official
    /// English base names with Latin diacritics (such as <c>Maelström Staff</c>) as native English strings.
    /// </summary>
    internal static bool ContainsLocalizedScript(string s)
    {
        for (int i = 0; i < s.Length; i++)
            if (s[i] > 0x024F) return true;
        return false;
    }

    /// <summary>
    /// Extracts the trailing parenthesized English name from localized filter entries such as
    /// <c>明镜(House of Mirrors)</c> or <c>高阶释出（辅）(Greater Unleash Support)</c>.
    /// </summary>
    internal static bool TryExtractParenthesizedBase(string raw, out string english)
    {
        english = "";
        int close = raw.LastIndexOf(')');
        if (close <= 0) return false;
        int depth = 0;
        int open = -1;
        for (int i = close; i >= 0; i--)
        {
            if (raw[i] == ')') depth++;
            else if (raw[i] == '(')
            {
                depth--;
                if (depth == 0) { open = i; break; }
            }
        }
        if (open < 0 || close - open <= 1) return false;
        string candidate = raw.Substring(open + 1, close - open - 1).Trim();
        if (candidate.Length == 0 || ContainsLocalizedScript(candidate)) return false;

        bool hasLetter = false;
        for (int i = 0; i < candidate.Length; i++)
            if (char.IsLetter(candidate[i])) { hasLetter = true; break; }
        if (!hasLetter) return false;

        english = candidate;
        return true;
    }

    static List<string> TokenizeLine(string line)
    {
        var result = new List<string>(8);
        int i = 0;
        int len = line.Length;
        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(line[i])) i++;
            if (i >= len || line[i] == '#') break;

            if (line[i] == '"')
            {
                i++;
                int start = i;
                while (i < len && line[i] != '"') i++;
                result.Add(line.Substring(start, i - start));
                if (i < len && line[i] == '"') i++;
            }
            else
            {
                int start = i;
                while (i < len && !char.IsWhiteSpace(line[i]) && line[i] != '#' && line[i] != '"') i++;
                result.Add(line.Substring(start, i - start));
            }
        }
        return result;
    }
}
