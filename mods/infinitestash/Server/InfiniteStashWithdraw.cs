using GameServer.Core.Protocol.Instance;

public sealed partial class InfiniteStashMod
{
    AccountStash? ResolveAccessibleStash(Player player, byte? expectedKind)
    {
        if (!_choices.Enabled || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return null;

        if (expectedKind is byte kind)
        {
            if (kind == InstanceStash.Personal)
                return player.StashOpen ? Game.PersonalStashOf(player) : null;
            if (kind == InstanceStash.Guild)
                return _choices.Behavior.AllowGuildStash
                    && !player.Character.Ssf
                    && player.GuildStashOpen
                    && GameEvents.CanManageGuildStash(player)
                    ? Game.GuildStashOf(player)
                    : null;
            return null; // Never allow Trade or unknown stash kinds.
        }

        if (player.TradeStashOpen)
            return null;
        if (player.GuildStashOpen)
        {
            return _choices.Behavior.AllowGuildStash
                && !player.Character.Ssf
                && GameEvents.CanManageGuildStash(player)
                ? Game.GuildStashOf(player)
                : null;
        }
        return player.StashOpen ? Game.PersonalStashOf(player) : null;
    }

    bool IsTabInfinite(AccountStash stash, int tab, out byte actualTabType)
    {
        actualTabType = 0;
        if (stash.IsTrade || tab < 0 || tab >= stash.Count) return false;
        if (stash.TabType(tab) is not byte type) return false;
        actualTabType = type;

        var records = stash.Records(null);
        if (InfiniteStashMatcher.ResolveTabHierarchy(records, tab) is not { } resolved)
            return false;

        var manual = ReadManualTabs(stash);
        return EvaluateTab(resolved, manual) != InfiniteStashMatcher.MatchReason.None;
    }

    // C→S 0x0028: left-click pick up onto empty cursor.
    async Task<bool> HandlePickUpItem(Player player, byte[] bytes)
    {
        if (bytes.Length < 10) return false;
        var stash = ResolveAccessibleStash(player, expectedKind: null);
        if (stash is null) return false;

        var pick = InstanceItems.ReadPickUpItem(bytes);
        if (stash.TabOf(pick.InventoryId) is not int tab)
            return false;

        return await CopyToCursorAsync(player, stash, tab, pick.ItemId, requestedAmount: null);
    }

    // C→S 0x007c: Shift+click stack split, and plain left-click on specialty slotted tabs (e.g. Currency / Divination).
    async Task<bool> HandleSplitStack(Player player, byte[] bytes)
    {
        if (bytes.Length < 14) return false;
        var stash = ResolveAccessibleStash(player, expectedKind: null);
        if (stash is null) return false;

        var split = InstanceItems.ReadSplitStack(bytes);
        if (stash.TabOf(split.InventoryId) is not int tab)
            return false;

        int amount = (int)Math.Min(split.Amount, ushort.MaxValue);
        if (amount < 1) return false;

        return await CopyToCursorAsync(player, stash, tab, split.ItemId, requestedAmount: amount);
    }

    // C→S 0x002b: click a cell on a specialty sub-tab (Map page, Unique category, or Breach page).
    // If cursor holds an item, return false immediately so normal deposit runs untouched.
    async Task<bool> HandleSubTabClick(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceStash.SubTabClickLength) return false;
        var req = InstanceStash.ReadSubTabClick(bytes);
        var stash = ResolveAccessibleStash(player, req.Kind);
        if (stash is null) return false;

        var items = Game.ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).Count > 0)
            return false;

        if (stash.FindSubTab(req.Tab, req.SubTabKey) is not int targetTab)
            return false;

        var (_, tabItems) = stash.Inventory(targetTab);
        InventoryItem? clicked = null;
        for (int i = 0; i < tabItems.Count; i++)
        {
            var entry = tabItems[i];
            if ((entry.X == req.X && entry.Y == req.Y)
                || (Game.ShapeOf(entry.Item) is { } shape
                    && req.X >= entry.X && req.X < entry.X + shape.Width
                    && req.Y >= entry.Y && req.Y < entry.Y + shape.Height))
            {
                clicked = entry;
                break;
            }
        }
        if (clicked is null) return false;

        return await CopyToCursorAsync(player, stash, targetTab, clicked.Id, requestedAmount: null);
    }

    // C→S 0x00e3: Ctrl+click (Bulk == 0) or Ctrl+Right-click (Bulk != 0) take from stash tab to inventory.
    async Task<bool> HandleTakeFromTab(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceStash.TakeFromTabLength) return false;
        var move = InstanceStash.ReadTakeFromTab(bytes);
        var stash = ResolveAccessibleStash(player, move.Kind);
        if (stash is null) return false;

        return await CopyToInventoryAsync(player, stash, move.Tab, move.ItemId, bulk: move.Bulk != 0);
    }

    // C→S 0x00f5: Ctrl+click an oil in the Blight tab (into anoint input slot if anoint target is present, else inventory).
    async Task<bool> HandleTakeBlightOil(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceStash.TakeBlightOilLength) return false;
        var move = InstanceStash.ReadTakeBlightOil(bytes);
        if (move.Tab > int.MaxValue) return false;
        var stash = ResolveAccessibleStash(player, move.Kind);
        if (stash is null) return false;

        return await CopyBlightOilAsync(player, stash, (int)move.Tab, move.ItemId);
    }

    // C→S 0x00f9: storage take-out (personal stash tab -> inventory).
    async Task<bool> HandleHarvestMoveItem(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceHarvest.MoveItemLength) return false;
        var stash = ResolveAccessibleStash(player, InstanceStash.Personal);
        if (stash is null) return false;

        var move = InstanceHarvest.ReadMoveItem(bytes);
        return await CopyToInventoryAsync(player, stash, move.Tab, move.ItemId, bulk: false);
    }

    async Task<bool> CopyToCursorAsync(Player player, AccountStash stash, int tab, uint itemId, int? requestedAmount)
    {
        if (!IsTabInfinite(stash, tab, out byte tabType))
            return false;

        var items = Game.ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).Count > 0)
            return false;

        var (_, tabItems) = stash.Inventory(tab);
        InventoryItem? prefetched = FindItem(tabItems, itemId);
        if (prefetched is null || prefetched.Item.MercenaryLocked)
            return false;

        var rules = Game.ItemsFor(player).Stash;
        if (_choices.Behavior.ExcludeCraftingSlots
            && InfiniteStashMatcher.IsExcludedCraftingSlot(rules, tabType, prefetched.X, prefetched.Y))
        {
            return false;
        }

        if (Game.ShapeOf(prefetched.Item) is not { } prefetchShape)
            return false;

        // Resolve stack limit outside Saves.Atomically / container locks (may invoke external stack-limit hooks).
        int stackLimit = Math.Max(stash.StackLimit(tab, prefetched.Item, prefetchShape), 1);

        InventoryItem? added = Saves.Atomically(() =>
        {
            if (items.Items(PlayerInventories.Cursor).Count > 0) return null;
            if (tab < 0 || tab >= stash.Count || stash.TabType(tab) != tabType) return null;

            var (_, latestItems) = stash.Inventory(tab);
            var latest = FindItem(latestItems, itemId);
            if (latest is null
                || latest.Item.MercenaryLocked
                || latest.Item.TypeHash != prefetched.Item.TypeHash
                || latest.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack"))
            {
                return null;
            }
            if (Game.ShapeOf(latest.Item) is not { } shape) return null;

            bool stackable = shape.MaxStack > 1 || latest.Item.StackSize > 1;
            ushort qty;
            if (stackable)
            {
                int maxAllowed = Math.Min((int)latest.Item.StackSize, stackLimit);
                if (maxAllowed < 1) return null;
                qty = (ushort)(requestedAmount is int req ? Math.Clamp(req, 1, maxAllowed) : maxAllowed);
            }
            else
            {
                qty = 1;
            }

            var cloned = InfiniteStashMatcher.CloneForWithdraw(latest.Item, qty);
            var completed = stackable
                ? PlayerInventories.Completed(new InventoryItem(0, 0, 0, cloned), shape).Item
                : cloned;

            stash.SetLastTab(tab);
            return items.Add(PlayerInventories.Cursor, 0, 0, completed);
        });

        if (added is null)
            return false;

        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            await Program.PlayerOf(player).Send(
                InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(PlayerInventories.Cursor),
                    items.NextRevision(PlayerInventories.Cursor),
                    [],
                    [added]),
                $"infinitestash: copy item {itemId} from tab {tab} -> cursor {added.Id} x{added.Item.StackSize}");
        }
        return true;
    }

    async Task<bool> CopyToInventoryAsync(Player player, AccountStash stash, int tab, uint itemId, bool bulk)
    {
        if (!IsTabInfinite(stash, tab, out byte tabType))
            return false;

        var (_, tabItems) = stash.Inventory(tab);
        InventoryItem? prefetched = FindItem(tabItems, itemId);
        if (prefetched is null || prefetched.Item.MercenaryLocked)
            return false;

        var rules = Game.ItemsFor(player).Stash;
        if (_choices.Behavior.ExcludeCraftingSlots
            && InfiniteStashMatcher.IsExcludedCraftingSlot(rules, tabType, prefetched.X, prefetched.Y))
        {
            return false;
        }

        if (Game.ShapeOf(prefetched.Item) is not { } prefetchShape)
            return false;

        var items = Game.ItemsOf(player);
        bool expandedAllowed = Game.ExpandedInventoryGranted(player);
        bool prefetchStack = prefetchShape.MaxStack > 1 || prefetched.Item.StackSize > 1;

        if (prefetchStack)
        {
            // Resolve stack limits outside Saves.Atomically / container locks.
            var resolved = PlayerInventories.ResolveStackLimits(prefetched.Item, Game.ShapeOf);
            int perStack = Math.Max(resolved.Limit, 1);

            var outcome = Saves.Atomically(() =>
            {
                if (tab < 0 || tab >= stash.Count || stash.TabType(tab) != tabType) return null;
                var (_, latestItems) = stash.Inventory(tab);
                var latest = FindItem(latestItems, itemId);
                if (latest is null
                    || latest.Item.MercenaryLocked
                    || latest.Item.TypeHash != prefetched.Item.TypeHash
                    || latest.Item.Components.Contains("Stack") != prefetched.Item.Components.Contains("Stack"))
                {
                    return null;
                }

                ushort requested = bulk
                    ? InfiniteStashMatcher.CalculateBulkQuantity(
                        latest.Item.StackSize,
                        perStack,
                        _choices.Behavior.BulkTakeMode,
                        _choices.Behavior.BulkMaxStacks)
                    : (ushort)Math.Min(latest.Item.StackSize, perStack);
                if (requested == 0) return null;

                var payload = InfiniteStashMatcher.CloneForWithdraw(latest.Item, requested);
                var main = items.AddStacked(PlayerInventories.MainInventory, payload, Game.ShapeOf, resolved);
                int left = main.Left;
                PlayerInventories.Stacking? expanded = null;
                if (left > 0 && expandedAllowed)
                {
                    expanded = items.AddStacked(
                        PlayerInventories.ExpandedInventory,
                        payload with { StackSize = (ushort)left },
                        Game.ShapeOf,
                        resolved);
                }

                if (!main.Any && expanded?.Any != true)
                    return new StackCopyResult(false, null, null); // Inventory full; refuse cleanly.

                stash.SetLastTab(tab);
                return new StackCopyResult(true, main.Any ? main : null, expanded?.Any == true ? expanded : null);
            });

            if (outcome is null)
                return false;
            if (!outcome.Placed)
                return true; // Inventory full: do not fall through to native removal!

            if (outcome.Main is { } mainStack && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                await Program.PlayerOf(player).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                        items.NextRevision(PlayerInventories.MainInventory),
                        mainStack.RemovedIds,
                        mainStack.AddedItems),
                    $"infinitestash: stack copy {itemId} from tab {tab} -> main inventory");
            }
            if (outcome.Expanded is { } expStack && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                await Program.PlayerOf(player).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(PlayerInventories.ExpandedInventory),
                        items.NextRevision(PlayerInventories.ExpandedInventory),
                        expStack.RemovedIds,
                        expStack.AddedItems),
                    $"infinitestash: stack copy {itemId} from tab {tab} -> expanded inventory");
            }
            if (outcome.Main is not null && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                await GameEvents.RunInventoryChanged(player, PlayerInventories.MainInventory);
            if (outcome.Expanded is not null && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                await GameEvents.RunInventoryChanged(player, PlayerInventories.ExpandedInventory);
            return true;
        }

        // Non-stackable item copy into MainInventory, then ExpandedInventory.
        var nonStackOutcome = Saves.Atomically(() =>
        {
            if (tab < 0 || tab >= stash.Count || stash.TabType(tab) != tabType) return null;
            var (_, latestItems) = stash.Inventory(tab);
            var latest = FindItem(latestItems, itemId);
            if (latest is null || latest.Item.MercenaryLocked || Game.ShapeOf(latest.Item) is not { } shape)
                return null;

            byte targetRow = PlayerInventories.MainInventory;
            var cell = items.FreeCell(targetRow, shape.Width, shape.Height, Game.ShapeOf);
            if (cell is null && expandedAllowed)
            {
                targetRow = PlayerInventories.ExpandedInventory;
                cell = items.FreeCell(targetRow, shape.Width, shape.Height, Game.ShapeOf);
            }
            if (cell is not { } dst)
                return new SingleCopyResult(false, 0, null); // Inventory full.

            var added = items.Add(targetRow, dst.X, dst.Y, InfiniteStashMatcher.CloneForWithdraw(latest.Item));
            stash.SetLastTab(tab);
            return new SingleCopyResult(true, targetRow, added);
        });

        if (nonStackOutcome is null)
            return false;
        if (!nonStackOutcome.Placed || nonStackOutcome.Added is not { } placed)
            return true; // Inventory full: cleanly refuse without removing from stash.

        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            await Program.PlayerOf(player).Send(
                InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(nonStackOutcome.Row),
                    items.NextRevision(nonStackOutcome.Row),
                    [],
                    [placed]),
                $"infinitestash: copy {itemId} from tab {tab} -> row {nonStackOutcome.Row} ({placed.X},{placed.Y}) as {placed.Id}");
        }
        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            await GameEvents.RunInventoryChanged(player, nonStackOutcome.Row);
        return true;
    }

    async Task<bool> CopyBlightOilAsync(Player player, AccountStash stash, int tab, uint itemId)
    {
        if (!IsTabInfinite(stash, tab, out byte tabType))
            return false;
        if (tabType != StashRules.Blight)
            return await CopyToInventoryAsync(player, stash, tab, itemId, bulk: false);

        var rules = Game.ItemsFor(player).Stash;
        var (_, tabItems) = stash.Inventory(tab);
        var oil = FindItem(tabItems, itemId);
        if (oil is null || oil.Item.MercenaryLocked)
            return false;

        // Withdrawing from the anoint target cell or the anoint input cells should always remove normally.
        if (rules.IsInputSlot(StashRules.Blight, oil.X, oil.Y) || rules.TakesAnything(StashRules.Blight, oil.X, oil.Y))
            return false;

        bool hasAnointTarget = tabItems.Any(i => rules.TakesAnything(StashRules.Blight, i.X, i.Y));
        var inputSlots = hasAnointTarget ? rules.AnointInputs(StashRules.Blight, oil.Item.TypeHash) : [];
        if (inputSlots.Count == 0)
            return await CopyToInventoryAsync(player, stash, tab, itemId, bulk: false);

        var result = Saves.Atomically(() =>
        {
            if (tab < 0 || tab >= stash.Count || stash.TabType(tab) != StashRules.Blight) return null;
            var (_, latestItems) = stash.Inventory(tab);
            var latest = FindItem(latestItems, itemId);
            if (latest is null || latest.Item.MercenaryLocked) return null;
            if (!latestItems.Any(i => rules.TakesAnything(StashRules.Blight, i.X, i.Y))) return null;

            int freeSlot = -1;
            for (int i = 0; i < inputSlots.Count; i++)
            {
                int slot = inputSlots[i];
                if (!latestItems.Any(e => e.X == slot && e.Y == 0))
                {
                    freeSlot = slot;
                    break;
                }
            }
            if (freeSlot < 0)
                return new AnointCopyResult(Full: true, Placed: null);

            var oneOil = InfiniteStashMatcher.CloneForWithdraw(latest.Item, 1);
            var placedTuple = stash.Place(tab, freeSlot, 0, new InventoryItem(0, (byte)freeSlot, 0, oneOil), Game.ShapeOf, out _);
            if (placedTuple is not var (placedItem, displaced) || displaced is not null)
                return new AnointCopyResult(Full: true, Placed: null);

            stash.SetLastTab(tab);
            return new AnointCopyResult(Full: false, Placed: placedItem);
        });

        if (result is null)
            return false;
        if (result.Full || result.Placed is not { } oilPlaced)
            return true; // All anoint input slots are occupied: match retail no-op without shrinking stack.

        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            await Game.SendTabChange(player, stash, tab, [], [oilPlaced],
                $"infinitestash: copy blight oil {itemId} -> anoint slot ({oilPlaced.X}, {oilPlaced.Y}) as {oilPlaced.Id}");
        }
        return true;
    }

    static InventoryItem? FindItem(IReadOnlyList<InventoryItem> items, uint itemId)
    {
        for (int i = 0; i < items.Count; i++)
            if (items[i].Id == itemId) return items[i];
        return null;
    }

    sealed record StackCopyResult(bool Placed, PlayerInventories.Stacking? Main, PlayerInventories.Stacking? Expanded);
    sealed record SingleCopyResult(bool Placed, byte Row, InventoryItem? Added);
    sealed record AnointCopyResult(bool Full, InventoryItem? Placed);
}
