using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace DropFilter;

internal readonly record struct SafetyOptions(
    bool NeverHideUniques,
    bool NeverHideCurrency,
    bool NeverHideSynthesisedOrFractured,
    bool NeverHideSixLinks);

internal enum EvalOutcome : byte
{
    ShowByRule,
    ShowByDefault,
    ShowBySafety,
    ShowByFailOpen,
    HideByRule,
}

internal readonly record struct EvalResult(EvalOutcome Outcome, int MatchedLine, string? Reason = null)
{
    public bool ShouldHide => Outcome == EvalOutcome.HideByRule;
}

/// <summary>
/// Pre-loaded static game-table caches (Map tiers, Eldritch tiers) so hot-path drop evaluation performs zero table
/// scans and zero heap allocations.
/// </summary>
internal sealed class GameLookupCache
{
    public readonly ItemClassTable Classes;
    public readonly Dictionary<uint, int> MapTierByBaseHash;

    public GameLookupCache()
    {
        Classes = new ItemClassTable();
        MapTierByBaseHash = LoadMapTiers();
    }

    static Dictionary<uint, int> LoadMapTiers()
    {
        var tiers = new Dictionary<uint, int>(512);
        var baseTypes = ClientTables.TableOrNull("BaseItemTypes");
        if (baseTypes is null) return tiers;

        uint HashForBaseRow(int row)
        {
            if (row < 0 || row >= baseTypes.Count) return 0;
            var r = baseTypes[row];
            uint h = r.UIntOrNull("HASH32") ?? 0;
            if (h == 0 && r.TextOrNull("Id") is { Length: > 0 } id)
                h = ItemCatalog.ComputeHash32(id);
            return h;
        }

        foreach (var row in ClientTables.TableOrEmpty("MapKeys"))
        {
            if (row.IntOrNull("BaseItemType") is int baseRow
                && row.IntOrNull("MapTier") is int tier && tier is >= 1 and <= 17)
            {
                uint h = HashForBaseRow(baseRow);
                if (h != 0) tiers.TryAdd(h, tier);
            }
        }

        foreach (var row in ClientTables.TableOrEmpty("Maps"))
        {
            if (row.IntOrNull("BaseItemTypesKey") is int baseRow
                && row.IntOrNull("Tier") is int tier && tier is >= 1 and <= 17)
            {
                uint h = HashForBaseRow(baseRow);
                if (h != 0) tiers.TryAdd(h, tier);
            }
        }

        return tiers;
    }
}

/// <summary>
/// Zero-allocation stack evaluator for a single dropped item against a <see cref="CompiledFilter"/>.
/// </summary>
internal static class FilterEvaluator
{
    public static EvalResult Evaluate(
        CompiledFilter filter,
        GameLookupCache cache,
        ItemCatalog catalog,
        UniqueCatalog uniques,
        Item item,
        ItemCatalog.BaseType baseType,
        int areaLevel,
        SafetyOptions safety,
        bool isPlayerDropped = false)
    {
        // Mandatory hard safety whitelist (never suppress regardless of settings or filter rules).
        if (isPlayerDropped)
            return new(EvalOutcome.ShowBySafety, 0, "PlayerDropped");
        if (baseType.Quest is not null || baseType.ClassRow == cache.Classes.QuestClassRow
            || ContainsComponent(item.Components, "Quest"))
            return new(EvalOutcome.ShowBySafety, 0, "QuestItem");
        if (baseType.ClassRow == cache.Classes.GoldClassRow
            || baseType.Class.Equals(ItemDrops.GoldClass, StringComparison.OrdinalIgnoreCase))
            return new(EvalOutcome.ShowBySafety, 0, "Gold");
        if (baseType.ClassRow == cache.Classes.AtlasUpgradeClassRow)
            return new(EvalOutcome.ShowBySafety, 0, "Voidstone");

        // Configurable safety options.
        if (safety.NeverHideUniques && item.Rarity == ItemRarity.Unique)
            return new(EvalOutcome.ShowBySafety, 0, "NeverHideUniques");
        if (safety.NeverHideCurrency && (baseType.ClassRow == cache.Classes.StackableCurrencyClassRow
            || baseType.ClassRow == cache.Classes.CurrencyClassRow))
            return new(EvalOutcome.ShowBySafety, 0, "NeverHideCurrency");
        if (safety.NeverHideSynthesisedOrFractured && (item.Synthesised || item.FracturedCount > 0))
            return new(EvalOutcome.ShowBySafety, 0, "NeverHideSynthesisedOrFractured");

        var snap = new ItemSnapshot(cache, catalog, uniques, item, baseType, areaLevel);

        if (safety.NeverHideSixLinks && snap.GetLinkedSockets() >= 6)
            return new(EvalOutcome.ShowBySafety, 0, "NeverHideSixLinks");

        var bucket = filter.BucketFor(baseType.ClassRow);
        bool decided = false;
        EvalOutcome outcome = EvalOutcome.ShowByDefault;
        int matchedLine = 0;

        for (int i = 0; i < bucket.Length; i++)
        {
            var block = bucket[i];
            if (block.Kind == BlockKind.Hide && block.HideDisabled)
                continue;

            int matchState = MatchesBlock(block, ref snap);
            if (matchState == 0) continue;

            decided = true;
            matchedLine = block.LineNumber;
            if (block.Kind == BlockKind.Hide)
                outcome = EvalOutcome.HideByRule;
            else
                outcome = matchState == 2 ? EvalOutcome.ShowByFailOpen : EvalOutcome.ShowByRule;

            if (!block.Continue)
                return new(outcome, matchedLine);
        }

        return decided
            ? new(outcome, matchedLine)
            : new(EvalOutcome.ShowByDefault, 0);
    }

    // Returns: 0 = no match, 1 = exact match, 2 = conservative Fail-Open match on Show/Minimal.
    static int MatchesBlock(FilterBlock block, ref ItemSnapshot snap)
    {
        bool failOpenHit = false;

        if (block.Rarities is { Count: > 0 } rarities)
        {
            int actualRarity = (int)snap.Item.Rarity;
            for (int i = 0; i < rarities.Count; i++)
            {
                var c = rarities[i];
                bool matched = c.IsMask
                    ? (c.Mask & (1 << actualRarity)) != 0
                    : Compare(actualRarity, c.Op, c.SingleValue);
                if (!matched) return 0;
            }
        }

        if (block.Numerics is { Count: > 0 } numerics)
        {
            for (int i = 0; i < numerics.Count; i++)
            {
                var c = numerics[i];
                int actual = snap.GetNumeric(c.Field);
                if (!Compare(actual, c.Op, c.Value)) return 0;
            }
        }

        if (block.Bools is { Count: > 0 } bools)
        {
            for (int i = 0; i < bools.Count; i++)
            {
                var c = bools[i];
                if (snap.GetBool(c.Field) != c.Expected) return 0;
            }
        }

        if (block.BaseTypes is { Count: > 0 } baseTypes)
        {
            string baseName = snap.BaseName;
            for (int i = 0; i < baseTypes.Count; i++)
            {
                var c = baseTypes[i];
                bool matched = MatchesStringList(baseName, c.Values, c.Exact, c.Negated);
                if (!matched)
                {
                    if (block.ShowConservativeAllow && c.HasUnmappedLocalized && !c.Negated)
                        failOpenHit = true;
                    else
                        return 0;
                }
            }
        }

        if (block.TransfiguredGemNames is { Count: > 0 } transNames)
        {
            string baseName = snap.BaseName;
            for (int i = 0; i < transNames.Count; i++)
            {
                var c = transNames[i];
                bool matched = MatchesStringList(baseName, c.Values, c.Exact, c.Negated);
                if (!matched)
                {
                    if (block.ShowConservativeAllow && c.HasUnmappedLocalized && !c.Negated)
                        failOpenHit = true;
                    else
                        return 0;
                }
            }
        }

        if (block.Influences is { Count: > 0 } influences)
        {
            ItemInfluence actual = snap.Item.Influences;
            for (int i = 0; i < influences.Count; i++)
            {
                var c = influences[i];
                if (c.MatchNone)
                {
                    if (actual != ItemInfluence.None) return 0;
                }
                else if (c.ExactAll)
                {
                    if ((actual & c.Mask) != c.Mask) return 0;
                }
                else
                {
                    if ((actual & c.Mask) == ItemInfluence.None) return 0;
                }
            }
        }

        if (block.Sockets is { Count: > 0 } sockets)
        {
            for (int i = 0; i < sockets.Count; i++)
            {
                var alts = sockets[i].Alternatives;
                bool any = false;
                for (int j = 0; j < alts.Length; j++)
                    if (snap.MatchesSockets(alts[j])) { any = true; break; }
                if (!any) return 0;
            }
        }

        if (block.SocketGroups is { Count: > 0 } groups)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                var alts = groups[i].Alternatives;
                bool any = false;
                for (int j = 0; j < alts.Length; j++)
                    if (snap.MatchesSocketGroup(alts[j])) { any = true; break; }
                if (!any) return 0;
            }
        }

        if (block.ExplicitMods is { Count: > 0 } explicitMods)
        {
            for (int i = 0; i < explicitMods.Count; i++)
            {
                var c = explicitMods[i];
                if (!snap.MatchesExplicitMod(c))
                {
                    if (block.ShowConservativeAllow && c.HasUnmappedLocalized)
                        failOpenHit = true;
                    else
                        return 0;
                }
            }
        }

        if (block.EnchantmentPassiveNodes is { Count: > 0 } passiveNodes)
        {
            string? themeName = snap.GetClusterThemeName();
            for (int i = 0; i < passiveNodes.Count; i++)
            {
                var c = passiveNodes[i];
                bool matched = themeName is not null && MatchesStringList(themeName, c.Values, c.Exact, c.Negated);
                if (!matched)
                {
                    if (block.ShowConservativeAllow && c.HasUnmappedLocalized && !c.Negated && themeName is not null)
                        failOpenHit = true;
                    else
                        return 0;
                }
            }
        }

        if (block.HasUnknownCondition && block.Kind != BlockKind.Hide)
        {
            // Unknown condition inside a Show/Minimal block (e.g. MirageMap True): do not falsely claim a match unless
            // it was specifically a localized-name conservative fallback.
            return 0;
        }

        return failOpenHit ? 2 : 1;
    }

    static bool MatchesStringList(string candidate, string[] patterns, bool exact, bool negated)
    {
        bool hit = false;
        for (int i = 0; i < patterns.Length; i++)
        {
            string p = patterns[i];
            if (p.Length == 0) continue;
            if (exact)
            {
                if (candidate.Equals(p, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
            }
            else
            {
                if (candidate.Contains(p, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
            }
        }
        return negated ? !hit : hit;
    }

    internal static bool Compare(int actual, CompareOp op, int expected) => op switch
    {
        CompareOp.Eq or CompareOp.ExactEq => actual == expected,
        CompareOp.NotEq => actual != expected,
        CompareOp.Gt => actual > expected,
        CompareOp.Ge => actual >= expected,
        CompareOp.Lt => actual < expected,
        CompareOp.Le => actual <= expected,
        _ => false,
    };

    static bool ContainsComponent(IReadOnlyList<string> components, string name)
    {
        for (int i = 0; i < components.Count; i++)
            if (components[i].Equals(name, StringComparison.Ordinal)) return true;
        return false;
    }

    ref struct ItemSnapshot
    {
        readonly GameLookupCache _cache;
        readonly ItemCatalog _catalog;
        readonly UniqueCatalog _uniques;
        public readonly Item Item;
        public readonly ItemCatalog.BaseType BaseType;
        public readonly int AreaLevel;

        string? _baseName;

        // Lazy socket cache.
        bool _socketsComputed;
        int _socketCount;
        int _maxLink;
        byte _r, _g, _b, _w, _a, _d;

        // Lazy defence cache.
        bool _defencesComputed;
        int _armour, _evasion, _es, _ward, _defencePercentile;

        // Lazy mod-derived cache.
        bool _modsScanned;
        int _corruptedMods;
        int _exarchTier;
        int _eaterTier;
        bool _anyEnchant;
        bool _hasImplicit;
        bool _hasScourge;
        bool _blighted;
        bool _uberBlighted;
        bool _zanaMemory;
        int _clusterPassiveCount;
        string? _clusterThemeName;

        // Lazy gem / map / replica cache.
        int _gemLevel; // -1 = uncomputed
        int _mapTier;  // -1 = uncomputed
        sbyte _replica; // -1 = uncomputed, 0 = false, 1 = true

        public ItemSnapshot(GameLookupCache cache, ItemCatalog catalog, UniqueCatalog uniques,
            Item item, ItemCatalog.BaseType baseType, int areaLevel)
        {
            _cache = cache;
            _catalog = catalog;
            _uniques = uniques;
            Item = item;
            BaseType = baseType;
            AreaLevel = areaLevel;
            _gemLevel = -1;
            _mapTier = -1;
            _replica = -1;
        }

        public string BaseName
        {
            get
            {
                if (_baseName is not null) return _baseName;
                // Transfigured / Vaal gem variant display name if applicable.
                if (Item.GemVariant > 0 && _catalog.Gem(BaseType) is { } gem)
                {
                    _baseName = gem.Variant(Item.GemVariant).Name;
                    return _baseName;
                }
                _baseName = BaseType.Name;
                return _baseName;
            }
        }

        public int GetNumeric(NumericField field)
        {
            switch (field)
            {
                case NumericField.Rarity: return (int)Item.Rarity;
                case NumericField.ItemLevel: return Item.ItemLevel;
                case NumericField.DropLevel: return BaseType.DropLevel;
                case NumericField.AreaLevel: return AreaLevel;
                case NumericField.Quality: return Item.Quality;
                case NumericField.StackSize: return Item.StackSize;
                case NumericField.MapTier: return GetMapTier();
                case NumericField.LinkedSockets: return GetLinkedSockets();
                case NumericField.GemLevel: return GetGemLevel();
                case NumericField.Width: return BaseType.Width;
                case NumericField.Height: return BaseType.Height;
                case NumericField.MemoryStrands: return Item.MemoryStrands;
                case NumericField.BaseArmour: EnsureDefences(); return _armour;
                case NumericField.BaseEvasion: EnsureDefences(); return _evasion;
                case NumericField.BaseEnergyShield: EnsureDefences(); return _es;
                case NumericField.BaseWard: EnsureDefences(); return _ward;
                case NumericField.BaseDefencePercentile: EnsureDefences(); return _defencePercentile;
                case NumericField.CorruptedMods: EnsureModsScanned(); return _corruptedMods;
                case NumericField.HasSearingExarchImplicit: EnsureModsScanned(); return _exarchTier;
                case NumericField.HasEaterOfWorldsImplicit: EnsureModsScanned(); return _eaterTier;
                case NumericField.EnchantmentPassiveNum: EnsureModsScanned(); return _clusterPassiveCount;
                default: return 0;
            }
        }

        public bool GetBool(BoolField field)
        {
            switch (field)
            {
                case BoolField.Corrupted: return Item.Corrupted;
                case BoolField.Identified: return Item.Identified;
                case BoolField.Mirrored: return Item.Mirrored;
                case BoolField.SynthesisedItem: return Item.Synthesised;
                case BoolField.FracturedItem: return Item.FracturedCount > 0;
                case BoolField.ShaperItem: return (Item.Influences & ItemInfluence.Shaper) != 0;
                case BoolField.ElderItem: return (Item.Influences & ItemInfluence.Elder) != 0;
                case BoolField.AnyEnchantment: EnsureModsScanned(); return _anyEnchant;
                case BoolField.BlightedMap: EnsureModsScanned(); return _blighted;
                case BoolField.UberBlightedMap: EnsureModsScanned(); return _uberBlighted;
                case BoolField.TransfiguredGem: return Item.GemVariant > 0 && _catalog.Gem(BaseType) is not null;
                case BoolField.Foulborn: return Item.Foulborn;
                case BoolField.Vestigial: return Item.Vestigial;
                case BoolField.Replica: return IsReplica();
                case BoolField.Split: return Item.Split;
                case BoolField.HasImplicitMod: EnsureModsScanned(); return _hasImplicit;
                case BoolField.Scourged: EnsureModsScanned(); return _hasScourge;
                case BoolField.ZanaMemory: EnsureModsScanned(); return _zanaMemory;
                default: return false;
            }
        }

        public int GetLinkedSockets()
        {
            EnsureSockets();
            return _maxLink;
        }

        public string? GetClusterThemeName()
        {
            EnsureModsScanned();
            return _clusterThemeName;
        }

        void EnsureSockets()
        {
            if (_socketsComputed) return;
            _socketsComputed = true;
            var sockets = Item.Sockets;
            _socketCount = sockets.Count;
            if (_socketCount == 0)
            {
                _maxLink = 0;
                return;
            }
            for (int i = 0; i < _socketCount; i++)
            {
                switch (sockets[i].Colour)
                {
                    case SocketColour.Red: _r++; break;
                    case SocketColour.Green: _g++; break;
                    case SocketColour.Blue: _b++; break;
                    case SocketColour.White: _w++; break;
                    case SocketColour.Abyss: _a++; break;
                    case SocketColour.Delve: _d++; break;
                }
            }
            if (Item.Links is { Count: > 0 } links)
            {
                int max = 0;
                for (int i = 0; i < links.Count; i++)
                    if (links[i] > max) max = links[i];
                _maxLink = max;
            }
            else
            {
                _maxLink = 1;
            }
        }

        public bool MatchesSockets(SocketSpec spec)
        {
            EnsureSockets();
            if (spec.Count >= 0 && !Compare(_socketCount, spec.Op, spec.Count))
                return false;
            if (!spec.HasColours)
                return true;
            return MatchColours(_r, _g, _b, _w, _a, _d, spec);
        }

        public bool MatchesSocketGroup(SocketSpec spec)
        {
            EnsureSockets();
            if (_socketCount == 0)
                return spec.Count >= 0 && !spec.HasColours && Compare(0, spec.Op, spec.Count);

            var sockets = Item.Sockets;
            var links = Item.Links;
            if (links is null || links.Count == 0)
            {
                // Every socket is a standalone group of size 1.
                for (int i = 0; i < sockets.Count; i++)
                {
                    if (MatchesSingleGroup(sockets, i, 1, spec))
                        return true;
                }
                return false;
            }

            int offset = 0;
            for (int g = 0; g < links.Count && offset < sockets.Count; g++)
            {
                int size = Math.Min(links[g], sockets.Count - offset);
                if (size > 0 && MatchesSingleGroup(sockets, offset, size, spec))
                    return true;
                offset += size;
            }
            return false;
        }

        static bool MatchesSingleGroup(IReadOnlyList<ItemSocket> sockets, int offset, int size, SocketSpec spec)
        {
            if (spec.Count >= 0 && !Compare(size, spec.Op, spec.Count))
                return false;
            if (!spec.HasColours)
                return true;

            byte r = 0, g = 0, b = 0, w = 0, a = 0, d = 0;
            for (int i = 0; i < size; i++)
            {
                switch (sockets[offset + i].Colour)
                {
                    case SocketColour.Red: r++; break;
                    case SocketColour.Green: g++; break;
                    case SocketColour.Blue: b++; break;
                    case SocketColour.White: w++; break;
                    case SocketColour.Abyss: a++; break;
                    case SocketColour.Delve: d++; break;
                }
            }
            return MatchColours(r, g, b, w, a, d, spec);
        }

        static bool MatchColours(byte r, byte g, byte b, byte w, byte a, byte d, SocketSpec spec)
        {
            if (spec.Op == CompareOp.ExactEq)
                return r == spec.R && g == spec.G && b == spec.B && w == spec.W && a == spec.A && d == spec.D;
            if (spec.Op == CompareOp.NotEq)
                return !(r == spec.R && g == spec.G && b == spec.B && w == spec.W && a == spec.A && d == spec.D);
            return r >= spec.R && g >= spec.G && b >= spec.B && w >= spec.W && a >= spec.A && d >= spec.D;
        }

        void EnsureDefences()
        {
            if (_defencesComputed) return;
            _defencesComputed = true;
            if (_catalog.Defences(BaseType) is { } def)
            {
                var (arm, eva, es) = def.AtRoll(Item.DefenceBaseRoll);
                _armour = arm;
                _evasion = eva;
                _es = es;
                int eff = Item.DefenceBaseRoll == Item.SpecialDefenceBaseRoll ? 0 : Item.DefenceBaseRoll;
                _ward = (int)(def.WardMin + (((long)def.WardMax - def.WardMin) * eff + 15) / 31);
                _defencePercentile = def.HasVariableRange
                    ? (int)Math.Round(eff * 100.0 / Item.MaximumDefenceBaseRoll)
                    : 0;
            }
        }

        void EnsureModsScanned()
        {
            if (_modsScanned) return;
            _modsScanned = true;

            var mods = Item.Mods;
            if (mods.Count == 0) return;
            var modCatalog = _catalog.Mods;

            for (int i = 0; i < mods.Count; i++)
            {
                var im = mods[i];
                if (im.Section == ModSection.Enchant) _anyEnchant = true;
                else if (im.Section == ModSection.Implicit) _hasImplicit = true;
                else if (im.Section == ModSection.Scourge) _hasScourge = true;

                var def = modCatalog.ByHash(im.Hash);
                if (def is null) continue;

                if (im.Section == ModSection.Implicit)
                {
                    if (def.GenerationType == ItemRolls.CorruptedImplicit)
                        _corruptedMods++;
                    else if (def.GenerationType == ItemRolls.ExarchImplicit)
                    {
                        int t = ParseEldritchTier(def.Id);
                        if (t > _exarchTier) _exarchTier = t;
                    }
                    else if (def.GenerationType == ItemRolls.EaterImplicit)
                    {
                        int t = ParseEldritchTier(def.Id);
                        if (t > _eaterTier) _eaterTier = t;
                    }
                }

                if (def.AddedTags.Contains("zana_influenced_map"))
                    _zanaMemory = true;

                if (im.Section == ModSection.Enchant && def.Id.Equals(ClusterJewels.PassivesMod, StringComparison.Ordinal))
                {
                    for (int s = 0; s < def.Stats.Count && s < im.Values.Count; s++)
                    {
                        uint statId = def.Stats[s].Id;
                        if (statId == ClusterJewels.CountStat)
                            _clusterPassiveCount = im.Values[s];
                        else if (statId == ClusterJewels.ThemeStat)
                        {
                            int themeRow = im.Values[s] - 1;
                            if (themeRow >= 0 && themeRow < ClusterJewels.Themes.Count)
                                _clusterThemeName = ClusterJewels.Themes[themeRow].Name;
                        }
                    }
                }

                // Check Blighted / Uber Blighted map implicit/mod stats.
                for (int s = 0; s < def.Stats.Count; s++)
                {
                    if (def.Stats[s].Id == Stat.IsBlightedMap || def.Stats[s].Id == Stat.IsBlighted)
                    {
                        if (def.Id.Contains("Uber", StringComparison.OrdinalIgnoreCase))
                            _uberBlighted = true;
                        else
                            _blighted = true;
                    }
                }
            }
        }

        public bool MatchesExplicitMod(ExplicitModCond cond)
        {
            // Unidentified items do not expose explicit mods to loot filters in PoE.
            int matches = 0;
            if (Item.Identified && Item.Mods.Count > 0)
            {
                var modCatalog = _catalog.Mods;
                for (int i = 0; i < Item.Mods.Count; i++)
                {
                    var im = Item.Mods[i];
                    if (im.Section != ModSection.Explicit) continue;
                    var def = modCatalog.ByHash(im.Hash);
                    if (def is null || string.IsNullOrEmpty(def.Name)) continue;

                    for (int n = 0; n < cond.ModNames.Length; n++)
                    {
                        string pat = cond.ModNames[n];
                        bool hit = cond.Exact
                            ? def.Name.Equals(pat, StringComparison.OrdinalIgnoreCase)
                            : def.Name.Contains(pat, StringComparison.OrdinalIgnoreCase);
                        if (hit)
                        {
                            matches++;
                            break;
                        }
                    }
                }
            }
            return Compare(matches, cond.CountOp, cond.CountValue);
        }

        int GetGemLevel()
        {
            if (_gemLevel >= 0) return _gemLevel;
            if (_catalog.Gem(BaseType) is { } gem)
                _gemLevel = Math.Max(1, gem.Level(Item.GemExperience));
            else
                _gemLevel = 0;
            return _gemLevel;
        }

        int GetMapTier()
        {
            if (_mapTier >= 0) return _mapTier;
            _mapTier = _cache.MapTierByBaseHash.GetValueOrDefault(Item.TypeHash, 0);
            return _mapTier;
        }

        bool IsReplica()
        {
            if (_replica >= 0) return _replica == 1;
            bool isRep = Item.Rarity == ItemRarity.Unique
                && _uniques.NameOf(Item) is { Length: > 0 } uname
                && uname.StartsWith("Replica ", StringComparison.OrdinalIgnoreCase);
            _replica = isRep ? (sbyte)1 : (sbyte)0;
            return isRep;
        }

        static int ParseEldritchTier(string id)
        {
            if (id.Length < 2) return 0;
            char last = id[^1];
            if (last is < '1' or > '6') return 0;
            if (id.EndsWith("EldritchImplicit" + last, StringComparison.Ordinal)
                || id.EndsWith("UniquePresence" + last, StringComparison.Ordinal)
                || id.EndsWith("PinnaclePresence" + last, StringComparison.Ordinal))
                return last - '0';
            return 0;
        }
    }
}
