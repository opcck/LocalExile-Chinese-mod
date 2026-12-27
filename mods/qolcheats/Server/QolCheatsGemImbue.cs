using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Feature 1: Repeatable Skill Coin Gem Imbuing (Coin of Power / Skill / Knowledge).
/// Hooks C→S 0x0071 (UseItemOn) and 0x0072 (Shift-repeat UseItemTypeOn) before Messages.cs so behaviour is
/// deterministic regardless of mod load or hot-reload order with the official Mirage mod, and also registers a
/// GameEvents.CurrencyUse handler for Hinekora's Lock previews / standalone setups.
/// </summary>
internal sealed class QolCheatsGemImbue(
    string modId,
    Func<QolCheatsMod.GemImbueSettings> getSettings,
    Func<bool> useChinese,
    Action<string> log)
{
    internal const string CoinOfPower = "Metadata/Items/Currency/CurrencyWishSupportGemRed";
    internal const string CoinOfSkill = "Metadata/Items/Currency/CurrencyWishSupportGemGreen";
    internal const string CoinOfKnowledge = "Metadata/Items/Currency/CurrencyWishSupportGemBlue";

    // ClientStrings rows + 1 (exact client item errors).
    const ushort ItemErrorUnusable = 1203;
    const ushort ItemErrorNotSkillGem = 1221;
    const ushort ItemErrorTargetVestigial = 4561;
    const ushort ItemErrorGemNotMaxLevel = 5209;
    const ushort ItemErrorNotActiveSkillGem = 7079;

    // Hybrid supports that grant an active skill (never imbued in 3.28; ignored by Game.AddImbuedSupport) + CWDT.
    static readonly HashSet<string> ExcludedSupports = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Items/Gems/SupportGemFlamewood",
        "Metadata/Items/Gems/SupportGemShockwave",
        "Metadata/Items/Gems/SupportGemImpendingDoom",
        "Metadata/Items/Gems/SupportGemImpendingDoomRoyale",
        "Metadata/Items/Gems/SupportGemKineticInstability",
        "Metadata/Items/Gems/SupportGemLivingLightning",
        "Metadata/Items/Gems/SupportGemDeathmark",
        "Metadata/Items/Gems/SupportGemPrismaticBurst",
        "Metadata/Items/Gems/SupportGemSacredWisps",
        "Metadata/Items/Gems/SupportGemWindburst",
        "Metadata/Items/Gems/SupportGemCastOnDamageTaken",
    };

    public void Register()
    {
        GameEvents.Packet(InstanceItems.UseItemOnId).Add(modId, HandleUseItemOn);
        GameEvents.Packet(InstanceItems.UseItemTypeOnId).Add(modId, HandleUseItemTypeOn);
        GameEvents.CurrencyUse.Add(modId, HandleCurrencyUse);
    }

    internal static bool TryGetCoinSpec(string? baseId, out int colour, out string coinName)
    {
        switch (baseId)
        {
            case CoinOfPower:
                colour = 1;
                coinName = "Coin of Power";
                return true;
            case CoinOfSkill:
                colour = 2;
                coinName = "Coin of Skill";
                return true;
            case CoinOfKnowledge:
                colour = 3;
                coinName = "Coin of Knowledge";
                return true;
            default:
                colour = 0;
                coinName = "";
                return false;
        }
    }

    // ── C→S 0x0071 (Right-click currency → Left-click target item) ────────────────────────────────────────────

    async Task<bool> HandleUseItemOn(Player player, byte[] payload)
    {
        var settings = getSettings();
        if (!settings.Enabled || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return false;

        var use = InstanceItems.ReadUseItemOn(payload);
        var items = Game.ItemsOf(player);
        var stash = Game.StashOf(player);
        var (usedSpot, used) = Game.Locate(items, stash, use.InventoryId, use.ItemId);
        var (targetSpot, target) = Game.Locate(items, stash, use.TargetInventoryId, use.TargetId);
        if (used is null || target is null) return false;

        var catalog = Game.ItemsFor(player);
        var usedType = catalog.ByHash(used.Item.TypeHash);
        if (!TryGetCoinSpec(usedType?.Id, out int colour, out string coinName))
            return false;

        await ApplyCoinAsync(player, items, stash, usedSpot, used, targetSpot, target, usedType!, colour, coinName, settings);
        return true;
    }

    // ── C→S 0x0072 (Shift + Left-click repeat currency by TypeHash) ───────────────────────────────────────────

    async Task<bool> HandleUseItemTypeOn(Player player, byte[] payload)
    {
        var settings = getSettings();
        if (!settings.Enabled || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return false;

        var again = InstanceItems.ReadUseItemTypeOn(payload);
        var catalog = Game.ItemsFor(player);
        var usedType = catalog.ByHash(again.TypeHash);
        if (!TryGetCoinSpec(usedType?.Id, out int colour, out string coinName))
            return false;

        var items = Game.ItemsOf(player);
        var stash = Game.StashOf(player);
        bool stashUsable = Game.StashItemsUsable(player);
        if (!TryResolveSourceStack(player, items, stash, stashUsable, again, out uint sourceInvId, out uint sourceItemId))
        {
            ushort notFound = ClientStringError("ItemErrorNoItemsOfTypeAreFound");
            if (notFound != 0)
            {
                await Program.Send(player, InstanceItems.ItemUsed(again.TypeHash, 0xffffffff, 0xffffffff, result: notFound),
                    $"0x0263 qolcheats {coinName} refused: no source stack (0x{notFound:x4})");
            }
            return true;
        }

        var (usedSpot, used) = Game.Locate(items, stash, sourceInvId, sourceItemId);
        var (targetSpot, target) = Game.Locate(items, stash, again.TargetInventoryId, again.TargetId);
        if (used is null || target is null) return true;

        await ApplyCoinAsync(player, items, stash, usedSpot, used, targetSpot, target, usedType!, colour, coinName, settings);
        return true;
    }

    // ── GameEvents.CurrencyUse (Hinekora's Lock preview & non-packet callers) ─────────────────────────────────

    Task HandleCurrencyUse(CurrencyUseContext context)
    {
        var settings = getSettings();
        if (!settings.Enabled) return Task.CompletedTask;

        var catalog = Game.ItemsFor(context.Player);
        var usedType = catalog.ByHash(context.Currency.TypeHash);
        if (!TryGetCoinSpec(usedType?.Id, out int colour, out string coinName))
            return Task.CompletedTask;

        var (result, refusal, errorCode, _) = EvaluateImbue(
            context.Player, context.Target, colour, coinName, settings, context.Random);
        if (result is not null)
        {
            context.Result = result;
        }
        else
        {
            context.Refusal = refusal ?? $"{coinName} refused";
            context.ErrorCode = errorCode;
        }
        return Task.CompletedTask;
    }

    // ── Core Application & Validation ─────────────────────────────────────────────────────────────────────────

    async Task ApplyCoinAsync(
        Player player,
        PlayerInventories items,
        AccountStash stash,
        ItemMoves.Spot usedSpot,
        InventoryItem used,
        ItemMoves.Spot targetSpot,
        InventoryItem target,
        ItemCatalog.BaseType usedType,
        int colour,
        string coinName,
        QolCheatsMod.GemImbueSettings settings)
    {
        // Guard container / trade / stash / lock invariants identical to Items.UseItemOn.
        if ((usedSpot.Tab is not null || targetSpot.Tab is not null) && !Game.StashItemsUsable(player))
            return;
        if ((usedSpot.Tab is int ut && !Game.HasTabSent(player, stash, ut))
            || (targetSpot.Tab is int tt && !Game.HasTabSent(player, stash, tt)))
            return;
        if (usedSpot.Tab is int pubTab && stash.IsPublic(pubTab))
            return;
        if (target.Item.Stolen || used.Item.Stolen)
            return;
        if (target.Item.MercenaryLocked || (targetSpot.Tab is null && targetSpot.Row == PlayerInventories.MercenaryTemporary))
            return;
        if (targetSpot.Tab is null && GameEvents.HoldsItems(player, targetSpot.Row))
            return;
        if (usedSpot.Tab is null && GameEvents.HoldsItems(player, usedSpot.Row))
            return;
        if (targetSpot.Tab is null
            && targetSpot.Row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory))
        {
            await SendItemError(player, usedType.Hash, SourceInventoryId(stash, usedSpot), usedSpot.Id,
                InstanceItems.ItemErrorItemEquipped);
            return;
        }
        if (GameEvents.FirstCurrencyRefusal(player, target.Item, used.Item.TypeHash) is not null)
            return;

        bool foreseeing = target.Item.Foreseeing;
        var rng = foreseeing ? ItemRolls.ForeseeRandom(target.Item, used.Item.TypeHash) : Game.AreaRng(player);

        var (next, refusal, errorCode, pickedName) = EvaluateImbue(player, target.Item, colour, coinName, settings, rng);
        if (next is null)
        {
            if (errorCode is ushort code)
                await SendItemError(player, usedType.Hash, SourceInventoryId(stash, usedSpot), usedSpot.Id, code);
            log($"{Program.CharacterName(player)}: {refusal ?? $"{coinName} refused"}");
            return;
        }

        var applied = ItemMoves.Use(items, stash, usedSpot, targetSpot, next, held: null);
        if (applied is not var (left, changed, _) || changed is null)
            return;

        List<InventoryItem> usedNow = left is { } l ? [l] : [];
        string spent = $"{coinName} used" + (left is null ? ", stack gone" : $", {left.Item.StackSize} left");
        if (usedSpot.Tab == targetSpot.Tab && (usedSpot.Tab is not null || usedSpot.Row == targetSpot.Row))
        {
            await SendItemPlace(player, items, stash, targetSpot, [usedSpot.Id, targetSpot.Id],
                [.. usedNow, changed], $"item {targetSpot.Id} imbued, {spent}");
        }
        else
        {
            await SendItemPlace(player, items, stash, usedSpot, [usedSpot.Id], usedNow, spent);
            await SendItemPlace(player, items, stash, targetSpot, [targetSpot.Id], [changed], $"item {targetSpot.Id} imbued");
        }

        uint srcInvId = SourceInventoryId(stash, usedSpot);
        uint targetInvId = SourceInventoryId(stash, targetSpot);
        await Program.Send(player, InstanceItems.ItemUsed(usedType.Hash, srcInvId, usedSpot.Id),
            $"0x0263 qolcheats {coinName} used");

        var shape = Game.ShapeOf(changed.Item);
        uint w = (uint)Math.Max(1, (int)(shape?.Width ?? 1));
        uint h = (uint)Math.Max(1, (int)(shape?.Height ?? 1));
        await Program.Send(player, InstanceItems.CurrencyUseEffect(
                changed.X, changed.Y, changed.X + w, changed.Y + h, usedType.Hash, targetInvId),
            $"0x0225 qolcheats {coinName} effect on item {changed.Id}");

        string gemName = Game.ItemsFor(player).ByHash(target.Item.TypeHash)?.Name ?? $"0x{target.Item.TypeHash:x8}";
        log($"{Program.CharacterName(player)} imbues {gemName} with {pickedName} ({coinName}, corrupted={next.Corrupted})");
    }

    internal static (Item? Result, string? Refusal, ushort? ErrorCode, string? SupportName) EvaluateImbue(
        Player player,
        Item target,
        int colour,
        string coinName,
        QolCheatsMod.GemImbueSettings settings,
        Random rng)
    {
        var items = Game.ItemsFor(player);
        if (items.ByHash(target.TypeHash) is not { } type || items.Gem(type) is not { } gem)
            return (null, $"{coinName} needs a skill gem", ItemErrorNotSkillGem, null);
        if (gem.IsSupport)
            return (null, $"{coinName} needs an active skill gem", ItemErrorNotActiveSkillGem, null);
        if (target.Mirrored)
            return (null, $"{coinName} cannot change a mirrored gem", InstanceItems.ItemErrorItemMirrored, null);
        if (target.Vestigial)
            return (null, $"{coinName} cannot change a vestigial item", ItemErrorTargetVestigial, null);

        int minLevel = Math.Clamp(settings.MinGemLevel, 1, 21);
        int gemLevel = items.GemLevel(target);
        if (gemLevel < minLevel)
            return (null, $"{coinName} needs gem level >= {minLevel} (was {gemLevel})", ItemErrorGemNotMaxLevel, null);

        var pool = BuildCompatiblePool(player, colour, gem.Variant(target.GemVariant).Effect);
        if (pool.Count == 0)
            return (null, $"{coinName}: no compatible support of colour {colour} for {type.Name}", ItemErrorUnusable, null);

        var (pickedIndex, pickedName) = pool[rng.Next(pool.Count)];
        bool nextCorrupted = !settings.KeepUncorrupted || target.Corrupted;
        var result = target with
        {
            Corrupted = nextCorrupted,
            SupportGemIndex = (ushort)pickedIndex,
            Foreseeing = false,
        };
        return (result, null, null, pickedName);
    }

    static List<(int Index, string Name)> BuildCompatiblePool(Player player, int colour, int activeEffect)
    {
        var items = Game.ItemsFor(player);
        var skills = Game.SkillsFor(player);
        var rules = Program.LeagueFor(player).Rules;
        var pool = new List<(int, string)>();

        foreach (var (id, index) in GemSources.ImbuedSupports(items))
        {
            if (items.ById(id) is not { } type
                || items.Gem(type) is not { IsSupport: true, IsVaalOrAwakened: false } gem
                || gem.Colour != colour
                || ExcludedSupports.Contains(type.Id)
                || !rules.AllowsGemBase(type.Id))
                continue;

            var effects = Game.Supports.RandomSupportEffects(index);
            if (effects.Count == 0
                || effects.Any(e => Game.Supports.Of(e) is not { Support: true }
                    || !rules.AllowsGemEffect(skills.EffectId(e))))
                continue;

            if (Game.Supports.Resolve(activeEffect,
                    effects.Select(e => new GemSupports.Candidate(e, 1, 0, 0)), skills).Count > 0)
            {
                pool.Add((index, type.Name));
            }
        }
        return pool;
    }

    // ── /qolcheats reroll [red|green|blue] (supports corrupted & level 21 gems on cursor) ─────────────────────

    internal static bool TryParseCoinColourArg(string? raw, out int colour)
    {
        colour = 0;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "red" or "r" or "str" or "strength" or "power" or "红" or "力量":
                colour = 1;
                return true;
            case "green" or "g" or "dex" or "dexterity" or "skill" or "绿" or "技能" or "技巧":
                colour = 2;
                return true;
            case "blue" or "b" or "int" or "intelligence" or "knowledge" or "蓝" or "知识":
                colour = 3;
                return true;
            default:
                return false;
        }
    }

    public async Task HandleCursorRerollCommandAsync(Player player, string? colourArg)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !player.Connection.PlayerSent)
            return;

        var settings = getSettings();
        if (!settings.Enabled)
        {
            await Tell(player,
                "[体验优化作弊版] 技能硬币重复刷新当前已关闭，请先开启后再使用。",
                "[QoL Cheats] Repeatable Skill Coin imbuing is currently disabled.");
            return;
        }

        if (!TryParseCoinColourArg(colourArg, out int wantedColour))
        {
            await Tell(player,
                "[体验优化作弊版] 用法：鼠标拿起技能石后输入 /qolcheats reroll [红|绿|蓝]（或 red/green/blue，省略自动匹配硬币）。",
                "[QoL Cheats] Usage: hold a skill gem on your cursor and run /qolcheats reroll [red|green|blue].");
            return;
        }

        var items = Game.ItemsOf(player);
        var cursorItems = items.Items(PlayerInventories.Cursor);
        if (cursorItems.Count != 1)
        {
            await Tell(player,
                "[体验优化作弊版] 请先用鼠标拿起要重滚词条的技能石（含已腐化/21级技能石），再输入 /qolcheats reroll。",
                "[QoL Cheats] Pick up the target skill gem onto your cursor first (works on corrupted/level 21 gems), then run /qolcheats reroll.");
            return;
        }

        var target = cursorItems[0];
        var stash = Game.StashOf(player);
        if (!TryFindAvailableCoin(player, items, stash, wantedColour,
                out var coinSpot, out var coinItem, out var coinType, out int resolvedColour, out string coinName))
        {
            string needZh = wantedColour switch { 1 => "力量硬币", 2 => "技能硬币", 3 => "知识硬币", _ => "任意技能硬币（力量/技能/知识）" };
            string needEn = wantedColour switch { 1 => "Coin of Power", 2 => "Coin of Skill", 3 => "Coin of Knowledge", _ => "any Skill Coin (Power/Skill/Knowledge)" };
            await Tell(player,
                $"[体验优化作弊版] 背包或当前已打开仓库中未找到可用的{needZh}。",
                $"[QoL Cheats] No usable {needEn} found in your inventory or open stash.");
            return;
        }

        if (GameEvents.FirstCurrencyRefusal(player, target.Item, coinItem.Item.TypeHash) is not null)
            return;

        bool foreseeing = target.Item.Foreseeing;
        var rng = foreseeing ? ItemRolls.ForeseeRandom(target.Item, coinItem.Item.TypeHash) : Game.AreaRng(player);
        var (next, refusal, _, pickedName) = EvaluateImbue(player, target.Item, resolvedColour, coinName, settings, rng);
        if (next is null)
        {
            await Tell(player,
                $"[体验优化作弊版] 重滚失败：{refusal}",
                $"[QoL Cheats] Reroll failed: {refusal}");
            return;
        }

        var cursorSpot = new ItemMoves.Spot(null, PlayerInventories.Cursor, target.Id);
        var applied = ItemMoves.Use(items, stash, coinSpot, cursorSpot, next, held: null);
        if (applied is not var (left, changed, _) || changed is null)
            return;

        List<InventoryItem> usedNow = left is { } l ? [l] : [];
        string spent = $"{coinName} used" + (left is null ? ", stack gone" : $", {left.Item.StackSize} left");
        await SendItemPlace(player, items, stash, coinSpot, [coinSpot.Id], usedNow, spent);
        await SendItemPlace(player, items, stash, cursorSpot, [cursorSpot.Id], [changed], $"cursor gem {cursorSpot.Id} rerolled");
        await Program.Send(player, InstanceItems.ItemUsed(coinType.Hash, SourceInventoryId(stash, coinSpot), coinSpot.Id),
            $"0x0263 qolcheats {coinName} used via /qolcheats reroll");

        string gemName = Game.ItemsFor(player).ByHash(target.Item.TypeHash)?.Name ?? "Gem";
        log($"{Program.CharacterName(player)} rerolls cursor {gemName} -> {pickedName} ({coinName}, corrupted={next.Corrupted})");
        await Tell(player,
            $"[体验优化作弊版] 已消耗 1 枚{CoinNameZh(resolvedColour)}，{gemName} 灌注词条已刷新为：{pickedName}",
            $"[QoL Cheats] Spent 1 {coinName}: {gemName} imbued with {pickedName}.");
    }

    static bool TryFindAvailableCoin(
        Player player,
        PlayerInventories items,
        AccountStash stash,
        int wantedColour,
        out ItemMoves.Spot coinSpot,
        out InventoryItem coinItem,
        out ItemCatalog.BaseType coinType,
        out int colour,
        out string coinName)
    {
        coinSpot = default;
        coinItem = null!;
        coinType = null!;
        colour = 0;
        coinName = "";

        var catalog = Game.ItemsFor(player);
        bool Matches(InventoryItem candidate, out ItemCatalog.BaseType matchedType, out int c, out string name)
        {
            matchedType = catalog.ByHash(candidate.Item.TypeHash)!;
            if (matchedType is not null
                && TryGetCoinSpec(matchedType.Id, out c, out name)
                && (wantedColour == 0 || c == wantedColour))
                return true;
            c = 0;
            name = "";
            return false;
        }

        byte[] rows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory];
        foreach (byte row in rows)
        {
            foreach (var entry in items.Items(row))
            {
                if (items.IsOffered(entry.Id) || entry.Item.Stolen || entry.Item.Reservation is not null)
                    continue;
                if (Matches(entry, out var t, out int c, out string name))
                {
                    coinSpot = new ItemMoves.Spot(null, row, entry.Id);
                    coinItem = entry;
                    coinType = t;
                    colour = c;
                    coinName = name;
                    return true;
                }
            }
        }

        if (Game.StashItemsUsable(player))
        {
            for (int tab = 0; tab < stash.Count; tab++)
            {
                if (!stash.IsShownTab(tab) || !Game.HasTabSent(player, stash, tab)
                    || stash.IsPublic(tab) || stash.TabType(tab) is StashRules.Trade or StashRules.Folder)
                    continue;
                foreach (var entry in stash.Inventory(tab).Items)
                {
                    if (entry.Item.Stolen || entry.Item.Reservation is not null)
                        continue;
                    if (Matches(entry, out var t, out int c, out string name))
                    {
                        coinSpot = new ItemMoves.Spot(tab, 0, entry.Id);
                        coinItem = entry;
                        coinType = t;
                        colour = c;
                        coinName = name;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    static string CoinNameZh(int colour) => colour switch
    {
        1 => "力量硬币",
        2 => "技能硬币",
        3 => "知识硬币",
        _ => "技能硬币",
    };

    Task Tell(Player player, string zh, string en) =>
        Program.PlayerOf(player).Tell(useChinese() ? zh : en);

    // ── Helpers for 0x0072 source lookup & packets ────────────────────────────────────────────────────────────

    static bool TryResolveSourceStack(
        Player player,
        PlayerInventories items,
        AccountStash stash,
        bool stashUsable,
        InstanceItems.UseItemTypeOn again,
        out uint sourceInventory,
        out uint sourceItemId)
    {
        sourceInventory = again.SourceInventoryId;
        sourceItemId = 0;
        bool sourceSpecified = again.SourceInventoryId != 0;
        bool altSwap = again.SourceCellX == ushort.MaxValue && again.SourceCellY == ushort.MaxValue;

        if (sourceSpecified && !altSwap)
        {
            if (TryFindInSourceCell(player, items, stash, stashUsable, again, out sourceInventory, out sourceItemId))
                return true;
        }

        if (!sourceSpecified || altSwap)
        {
            if (stashUsable && stash.TabOf(again.TargetInventoryId) is int targetTab
                && stash.IsShownTab(targetTab) && Game.HasTabSent(player, stash, targetTab) && !stash.IsPublic(targetTab)
                && stash.TabType(targetTab) is not (StashRules.Trade or StashRules.Folder)
                && stash.Inventory(targetTab).Items.FirstOrDefault(i => i.Item.TypeHash == again.TypeHash
                    && !i.Item.Stolen && i.Item.Reservation is null && i.Id != again.TargetId) is { } sameTabFound)
            {
                sourceInventory = stash.InventoryOf(targetTab);
                sourceItemId = sameTabFound.Id;
                return true;
            }

            byte[] rows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory];
            foreach (byte row in rows)
            {
                if (items.Items(row).LastOrDefault(i => i.Item.TypeHash == again.TypeHash
                    && !items.IsOffered(i.Id) && !i.Item.Stolen && i.Item.Reservation is null
                    && (PlayerInventories.InventoryId(row) != again.TargetInventoryId || i.Id != again.TargetId)) is { } found)
                {
                    sourceInventory = PlayerInventories.InventoryId(row);
                    sourceItemId = found.Id;
                    return true;
                }
            }

            if (stashUsable)
            {
                for (int t = 0; t < stash.Count; t++)
                {
                    if (stash.IsShownTab(t) && Game.HasTabSent(player, stash, t) && !stash.IsPublic(t)
                        && stash.TabType(t) is not (StashRules.Trade or StashRules.Folder)
                        && stash.Inventory(t).Items.FirstOrDefault(i => i.Item.TypeHash == again.TypeHash
                            && !i.Item.Stolen && i.Item.Reservation is null
                            && (stash.InventoryOf(t) != again.TargetInventoryId || i.Id != again.TargetId)) is { } found)
                    {
                        sourceInventory = stash.InventoryOf(t);
                        sourceItemId = found.Id;
                        return true;
                    }
                }
            }
        }
        return false;
    }

    static bool TryFindInSourceCell(
        Player player,
        PlayerInventories items,
        AccountStash stash,
        bool stashUsable,
        InstanceItems.UseItemTypeOn again,
        out uint inventoryId,
        out uint itemId)
    {
        inventoryId = again.SourceInventoryId;
        itemId = 0;

        if (stash.TabOf(again.SourceInventoryId) is int tab)
        {
            if (!stashUsable || !stash.IsShownTab(tab) || !Game.HasTabSent(player, stash, tab)
                || stash.IsPublic(tab) || stash.TabType(tab) is StashRules.Trade or StashRules.Folder)
                return false;
            var hit = stash.Inventory(tab).Items.FirstOrDefault(i =>
                i.Item.TypeHash == again.TypeHash
                && i.X == again.SourceCellX && i.Y == again.SourceCellY
                && !i.Item.Stolen && i.Item.Reservation is null
                && (again.SourceInventoryId != again.TargetInventoryId || i.Id != again.TargetId));
            if (hit is null) return false;
            itemId = hit.Id;
            return true;
        }

        if (PlayerInventories.Row(again.SourceInventoryId) is byte row
            && row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)
        {
            var hit = items.Items(row).FirstOrDefault(i =>
                i.Item.TypeHash == again.TypeHash
                && i.X == again.SourceCellX && i.Y == again.SourceCellY
                && !items.IsOffered(i.Id) && !i.Item.Stolen && i.Item.Reservation is null
                && (again.SourceInventoryId != again.TargetInventoryId || i.Id != again.TargetId));
            if (hit is null) return false;
            itemId = hit.Id;
            return true;
        }

        return false;
    }

    static uint SourceInventoryId(AccountStash stash, ItemMoves.Spot spot) =>
        spot.Tab is int tab ? stash.InventoryOf(tab) : PlayerInventories.InventoryId(spot.Row);

    static Task SendItemPlace(Player player, PlayerInventories items, AccountStash stash, ItemMoves.Spot spot,
        List<uint> gone, List<InventoryItem> now, string what)
    {
        if (spot.Tab is int tab)
            return Game.SendTabChange(player, stash, tab, gone, now, $"0x00bf stash tab {tab}: {what}");
        return Program.Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(spot.Row), items.NextRevision(spot.Row), gone, now),
            $"0x00bf inventory {PlayerInventories.InventoryId(spot.Row)}: {what}");
    }

    static async Task SendItemError(Player player, uint currencyTypeHash, uint inventoryId, uint itemId, ushort error)
    {
        string reason = ClientTables.TableOrNull("ClientStrings")?.Row(error - 1)?.TextOrNull("Text") is { Length: > 0 } known
            ? known : $"error 0x{error:x4}";
        await Program.Send(player, InstanceProtocol.FailedToApplyCurrencyMessage(error),
            $"0x0018 qolcheats Failed to apply item: {reason}");
        await Program.Send(player, InstanceItems.ItemUsed(currencyTypeHash, inventoryId, itemId, result: error),
            $"0x0263 qolcheats item {itemId} refused (0x{error:x4})");
    }

    static ushort ClientStringError(string id)
    {
        var table = ClientTables.TableOrNull("ClientStrings");
        if (table is null) return 0;
        for (int i = 0; i < table.Count; i++)
        {
            if (string.Equals(table.Row(i)?.TextOrNull("Id"), id, StringComparison.Ordinal))
                return checked((ushort)(i + 1));
        }
        return 0;
    }
}
