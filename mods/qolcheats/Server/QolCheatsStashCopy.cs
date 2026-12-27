using System.Text;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Feature 2: Stash Copy Withdraw (integrated into QoL Cheats).
/// Keeps original items intact when withdrawing from matched stash tabs across all stash types, preserving the
/// existing <c>stashcopy.tabs.v1</c> per-league storage key and <c>/stashcopy</c> chat commands.
/// </summary>
internal sealed class QolCheatsStashCopy
{
    // Kept identical to standalone stashcopy so existing per-league manual tab selections carry over seamlessly.
    const string ManualTabsModuleKey = "stashcopy.tabs.v1";

    readonly string _modId;
    readonly Func<QolCheatsMod.StashCopySettings> _getSettings;
    readonly Func<bool> _useChinese;

    IReadOnlyList<string> _markers = ["*"];
    HashSet<byte> _infiniteTabTypes = [];

    public QolCheatsStashCopy(string modId, Func<QolCheatsMod.StashCopySettings> getSettings, Func<bool> useChinese)
    {
        _modId = modId;
        _getSettings = getSettings;
        _useChinese = useChinese;
        RefreshParsedRules();
    }

    public IReadOnlyList<string> Markers => _markers;
    public int TabTypeRuleCount => _infiniteTabTypes.Count;

    public void RefreshParsedRules()
    {
        var s = _getSettings();
        _markers = QolCheatsStashCopyMatcher.ParseMarkers(s.NameMarkers);
        _infiniteTabTypes = QolCheatsStashCopyMatcher.ParseTabTypes(s.InfiniteTabTypes);
    }

    public void Register()
    {
        GameEvents.Packet(InstanceItems.PickUpItemId).Add(_modId, HandlePickUpItem);
        GameEvents.Packet(InstanceItems.SplitStackId).Add(_modId, HandleSplitStack);
        GameEvents.Packet(InstanceStash.TakeFromTabId).Add(_modId, HandleTakeFromTab);
        GameEvents.Packet(InstanceStash.SubTabClickId).Add(_modId, HandleSubTabClick);
        GameEvents.Packet(InstanceStash.TakeBlightOilId).Add(_modId, HandleTakeBlightOil);
        GameEvents.Packet(InstanceHarvest.MoveItemId).Add(_modId, HandleHarvestMoveItem);

        GameEvents.Command(_modId, "stashcopy",
            "/stashcopy [toggle | list | add <tab> | remove <tab> | clear | status]",
            HandleCommand);
    }

    // ── Per-league manual tab persistence ──────────────────────────────────────────────────────────────────────

    static HashSet<int> ReadManualTabs(AccountStash stash) =>
        QolCheatsStashCopyMatcher.ParseManualTabIds(stash.ModuleData(ManualTabsModuleKey));

    static bool ToggleManualTab(AccountStash stash, int topTabIndex)
    {
        bool enabledNow = false;
        stash.ChangeModuleData(ManualTabsModuleKey, raw =>
        {
            var set = QolCheatsStashCopyMatcher.ParseManualTabIds(raw);
            if (!set.Remove(topTabIndex))
            {
                set.Add(topTabIndex);
                enabledNow = true;
            }
            else
            {
                enabledNow = false;
            }
            return QolCheatsStashCopyMatcher.SerializeManualTabIds(set);
        });
        return enabledNow;
    }

    static bool SetManualTab(AccountStash stash, int topTabIndex, bool enable)
    {
        bool changed = false;
        stash.ChangeModuleData(ManualTabsModuleKey, raw =>
        {
            var set = QolCheatsStashCopyMatcher.ParseManualTabIds(raw);
            changed = enable ? set.Add(topTabIndex) : set.Remove(topTabIndex);
            return QolCheatsStashCopyMatcher.SerializeManualTabIds(set);
        });
        return changed;
    }

    static int ClearManualTabs(AccountStash stash)
    {
        int removed = 0;
        stash.ChangeModuleData(ManualTabsModuleKey, raw =>
        {
            var set = QolCheatsStashCopyMatcher.ParseManualTabIds(raw);
            removed = set.Count;
            return null;
        });
        return removed;
    }

    // ── /stashcopy (and /qolcheats stash) commands ──────────────────────────────────────────────────────────────

    public async Task HandleCommand(Player player, string[] args)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var stash = Game.PersonalStashOf(player);
        var records = stash.Records(null);

        if (args.Length == 0 || args[0].Equals("toggle", StringComparison.OrdinalIgnoreCase))
        {
            int current = stash.LastTab;
            if (QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, current) is not { } resolved)
            {
                await Tell(player,
                    "★ [仓库取出不减] 未找到当前仓库页，请先打开仓库并选中目标仓库页后再试。",
                    "* [Stash Copy Withdraw] No active stash tab found. Open your stash and select a tab first.");
                return;
            }
            bool nowOn = ToggleManualTab(stash, resolved.Index);
            var manual = ReadManualTabs(stash);
            var reason = EvaluateTab(resolved, manual);
            if (nowOn)
            {
                await Tell(player,
                    $"★ [仓库取出不减] 已手动开启 #{resolved.Index}「{resolved.Name}」（取出不减少，按当前联盟保存）。",
                    $"* [Stash Copy Withdraw] Manually enabled tab #{resolved.Index} \"{resolved.Name}\" (saved for this league).");
            }
            else if (reason != QolCheatsStashCopyMatcher.MatchReason.None)
            {
                await Tell(player,
                    $"★ [仓库取出不减] 已关闭 #{resolved.Index}「{resolved.Name}」的手动开关，但该页仍因【{ReasonLabel(reason, true)}】生效。",
                    $"* [Stash Copy Withdraw] Removed manual override on tab #{resolved.Index} \"{resolved.Name}\", still active via [{ReasonLabel(reason, false)}].");
            }
            else
            {
                await Tell(player,
                    $"★ [仓库取出不减] 已关闭 #{resolved.Index}「{resolved.Name}」（已恢复正常取出）。",
                    $"* [Stash Copy Withdraw] Disabled tab #{resolved.Index} \"{resolved.Name}\" (normal withdrawal restored).");
            }
            return;
        }

        string sub = args[0].ToLowerInvariant();
        if (sub is "list" or "ls")
        {
            await ReplyList(player, stash, records);
            return;
        }
        if (sub is "status" or "info")
        {
            await ReplyStatus(player, stash, records);
            return;
        }
        if (sub is "clear" or "reset")
        {
            int count = ClearManualTabs(stash);
            await Tell(player,
                $"★ [仓库取出不减] 已清空当前联盟的 {count} 条手动指令开关。",
                $"* [Stash Copy Withdraw] Cleared {count} manual tab toggle(s) for this league.");
            return;
        }
        if (sub is "add" or "on" or "remove" or "rm" or "off")
        {
            bool enable = sub is "add" or "on";
            if (args.Length < 2)
            {
                await Tell(player,
                    "用法：/stashcopy add <编号或页名> | /stashcopy remove <编号或页名> | /stashcopy list",
                    "Usage: /stashcopy add <index or name> | /stashcopy remove <index or name> | /stashcopy list");
                return;
            }
            string query = string.Join(' ', args[1..]).Trim();
            if (FindTopTab(records, query) is not { } target)
            {
                await Tell(player,
                    $"★ [仓库取出不减] 找不到仓库页「{query}」，输入 /stashcopy list 查看编号与名称。",
                    $"* [Stash Copy Withdraw] Stash tab \"{query}\" not found. Use /stashcopy list to see indices and names.");
                return;
            }
            SetManualTab(stash, target.Index, enable);
            if (enable)
            {
                await Tell(player,
                    $"★ [仓库取出不减] 已开启 #{target.Index}「{target.Name}」的取出不减。",
                    $"* [Stash Copy Withdraw] Enabled copy-on-withdraw on tab #{target.Index} \"{target.Name}\".");
            }
            else
            {
                var remaining = EvaluateTab(target, ReadManualTabs(stash));
                if (remaining != QolCheatsStashCopyMatcher.MatchReason.None)
                {
                    await Tell(player,
                        $"★ [仓库取出不减] 已移除 #{target.Index}「{target.Name}」的手动开关，但仍因【{ReasonLabel(remaining, true)}】生效。",
                        $"* [Stash Copy Withdraw] Removed manual toggle on tab #{target.Index} \"{target.Name}\", still active via [{ReasonLabel(remaining, false)}].");
                }
                else
                {
                    await Tell(player,
                        $"★ [仓库取出不减] 已关闭 #{target.Index}「{target.Name}」的取出不减。",
                        $"* [Stash Copy Withdraw] Disabled copy-on-withdraw on tab #{target.Index} \"{target.Name}\".");
                }
            }
            return;
        }

        await Tell(player,
            "★ [仓库取出不减] 指令：/stashcopy（切换当前页）| /stashcopy list | /stashcopy add/remove <编号或页名> | /stashcopy clear | /stashcopy status",
            "* [Stash Copy Withdraw] Commands: /stashcopy (toggle active tab) | /stashcopy list | /stashcopy add/remove <index or name> | /stashcopy clear | /stashcopy status");
    }

    async Task ReplyList(Player player, AccountStash stash, IReadOnlyList<InstanceStash.Tab> records)
    {
        var manual = ReadManualTabs(stash);
        var visible = new List<QolCheatsStashCopyMatcher.ResolvedTab>();
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Hidden || r.HiddenKey != 0 || r.Type is StashRules.Folder or StashRules.Trade) continue;
            if (QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, i) is { } resolved)
                visible.Add(resolved);
        }

        if (visible.Count == 0)
        {
            await Tell(player, "★ [仓库取出不减] 当前个人仓库无可见仓库页。", "* [Stash Copy Withdraw] No visible personal stash tabs.");
            return;
        }

        bool zh = _useChinese();
        int activeCount = 0;
        var sb = new StringBuilder();
        var lines = new List<string>(visible.Count + 1);
        foreach (var tab in visible)
        {
            var reason = EvaluateTab(tab, manual);
            if (reason != QolCheatsStashCopyMatcher.MatchReason.None) activeCount++;
            string folderPart = tab.FolderName is { Length: > 0 } fn
                ? (zh ? $" [文件夹:{fn}]" : $" [Folder:{fn}]")
                : "";
            string statePart = reason != QolCheatsStashCopyMatcher.MatchReason.None
                ? (zh ? $" => 不减({ReasonLabel(reason, true)})" : $" => COPY({ReasonLabel(reason, false)})")
                : "";
            lines.Add($"#{tab.Index} {tab.Name} ({stash.TypeOf(tab.Index)}){folderPart}{statePart}");
        }

        string header = zh
            ? $"★ [仓库取出不减] 共 {visible.Count} 页，当前已生效 {activeCount} 页（标记: {FormatMarkers()}）："
            : $"* [Stash Copy Withdraw] {activeCount}/{visible.Count} tab(s) active (markers: {FormatMarkers()}):";
        sb.AppendLine(header);
        const int maxPerChunk = 12;
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0 && i % maxPerChunk == 0)
            {
                await Program.PlayerOf(player).Tell(sb.ToString().TrimEnd());
                sb.Clear();
            }
            sb.AppendLine(lines[i]);
        }
        if (sb.Length > 0)
            await Program.PlayerOf(player).Tell(sb.ToString().TrimEnd());
    }

    async Task ReplyStatus(Player player, AccountStash stash, IReadOnlyList<InstanceStash.Tab> records)
    {
        var s = _getSettings();
        var manual = ReadManualTabs(stash);
        int total = 0, active = 0;
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Hidden || r.HiddenKey != 0 || r.Type is StashRules.Folder or StashRules.Trade) continue;
            if (QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, i) is not { } resolved) continue;
            total++;
            if (EvaluateTab(resolved, manual) != QolCheatsStashCopyMatcher.MatchReason.None) active++;
        }

        string bulkZh = s.BulkTakeMode.ToLowerInvariant() switch
        {
            "onestack" => "仅 1 组",
            "fillinventory" => "填满背包",
            _ => $"最多 {Math.Clamp(s.BulkMaxStacks, 1, 60)} 组",
        };
        string bulkEn = s.BulkTakeMode.ToLowerInvariant() switch
        {
            "onestack" => "1 stack",
            "fillinventory" => "fill inventory",
            _ => $"cap {Math.Clamp(s.BulkMaxStacks, 1, 60)} stacks",
        };

        await Tell(player,
            $"★ [仓库取出不减] 状态：{(s.Enabled ? "开" : "关")} | 生效页：{active}/{total} | 标记：{FormatMarkers()} | " +
            $"文件夹：{(s.MatchFolderMarker ? "开" : "关")} | 类型规则：{_infiniteTabTypes.Count} | 手动页：{manual.Count} | " +
            $"Ctrl+右键：{bulkZh} | 排制造槽：{(s.ExcludeCraftingSlots ? "开" : "关")} | 公会仓：{(s.AllowGuildStash ? "开" : "关")}",
            $"* [Stash Copy Withdraw] {(s.Enabled ? "ON" : "OFF")} | Active: {active}/{total} | Markers: {FormatMarkers()} | " +
            $"Folders: {(s.MatchFolderMarker ? "ON" : "OFF")} | Types: {_infiniteTabTypes.Count} | Manual: {manual.Count} | " +
            $"Bulk: {bulkEn} | Crafting guard: {(s.ExcludeCraftingSlots ? "ON" : "OFF")} | Guild: {(s.AllowGuildStash ? "ON" : "OFF")}");
    }

    // ── Withdrawal packet handlers (all 6 stash withdrawal entrypoints) ────────────────────────────────────────

    AccountStash? ResolveAccessibleStash(Player player, byte? expectedKind)
    {
        var s = _getSettings();
        if (!s.Enabled || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return null;

        if (expectedKind is byte kind)
        {
            if (kind == InstanceStash.Personal)
                return player.StashOpen ? Game.PersonalStashOf(player) : null;
            if (kind == InstanceStash.Guild)
                return s.AllowGuildStash
                    && !player.Character.Ssf
                    && player.GuildStashOpen
                    && GameEvents.CanManageGuildStash(player)
                    ? Game.GuildStashOf(player)
                    : null;
            return null;
        }

        if (player.TradeStashOpen)
            return null;
        if (player.GuildStashOpen)
        {
            return s.AllowGuildStash
                && !player.Character.Ssf
                && GameEvents.CanManageGuildStash(player)
                ? Game.GuildStashOf(player)
                : null;
        }
        return player.StashOpen ? Game.PersonalStashOf(player) : null;
    }

    bool IsTabCopyEnabled(AccountStash stash, int tab, out byte actualTabType)
    {
        actualTabType = 0;
        if (stash.IsTrade || tab < 0 || tab >= stash.Count) return false;
        if (stash.TabType(tab) is not byte type) return false;
        actualTabType = type;

        var records = stash.Records(null);
        if (QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, tab) is not { } resolved)
            return false;

        var manual = ReadManualTabs(stash);
        return EvaluateTab(resolved, manual) != QolCheatsStashCopyMatcher.MatchReason.None;
    }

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

    async Task<bool> HandleTakeFromTab(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceStash.TakeFromTabLength) return false;
        var move = InstanceStash.ReadTakeFromTab(bytes);
        var stash = ResolveAccessibleStash(player, move.Kind);
        if (stash is null) return false;

        return await CopyToInventoryAsync(player, stash, move.Tab, move.ItemId, bulk: move.Bulk != 0);
    }

    async Task<bool> HandleTakeBlightOil(Player player, byte[] bytes)
    {
        if (bytes.Length < InstanceStash.TakeBlightOilLength) return false;
        var move = InstanceStash.ReadTakeBlightOil(bytes);
        if (move.Tab > int.MaxValue) return false;
        var stash = ResolveAccessibleStash(player, move.Kind);
        if (stash is null) return false;

        return await CopyBlightOilAsync(player, stash, (int)move.Tab, move.ItemId);
    }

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
        if (!IsTabCopyEnabled(stash, tab, out byte tabType))
            return false;

        var items = Game.ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).Count > 0)
            return false;

        var (_, tabItems) = stash.Inventory(tab);
        InventoryItem? prefetched = FindItem(tabItems, itemId);
        if (prefetched is null || prefetched.Item.MercenaryLocked)
            return false;

        var s = _getSettings();
        var rules = Game.ItemsFor(player).Stash;
        if (s.ExcludeCraftingSlots
            && QolCheatsStashCopyMatcher.IsExcludedCraftingSlot(rules, tabType, prefetched.X, prefetched.Y))
            return false;

        if (Game.ShapeOf(prefetched.Item) is not { } prefetchShape)
            return false;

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
                return null;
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

            var cloned = QolCheatsStashCopyMatcher.CloneForWithdraw(latest.Item, qty);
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
                $"qolcheats.stashcopy: copy item {itemId} from tab {tab} -> cursor {added.Id} x{added.Item.StackSize}");
        }
        return true;
    }

    async Task<bool> CopyToInventoryAsync(Player player, AccountStash stash, int tab, uint itemId, bool bulk)
    {
        if (!IsTabCopyEnabled(stash, tab, out byte tabType))
            return false;

        var (_, tabItems) = stash.Inventory(tab);
        InventoryItem? prefetched = FindItem(tabItems, itemId);
        if (prefetched is null || prefetched.Item.MercenaryLocked)
            return false;

        var s = _getSettings();
        var rules = Game.ItemsFor(player).Stash;
        if (s.ExcludeCraftingSlots
            && QolCheatsStashCopyMatcher.IsExcludedCraftingSlot(rules, tabType, prefetched.X, prefetched.Y))
            return false;

        if (Game.ShapeOf(prefetched.Item) is not { } prefetchShape)
            return false;

        var items = Game.ItemsOf(player);
        bool expandedAllowed = Game.ExpandedInventoryGranted(player);
        bool prefetchStack = prefetchShape.MaxStack > 1 || prefetched.Item.StackSize > 1;

        if (prefetchStack)
        {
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
                    return null;

                ushort requested = bulk
                    ? QolCheatsStashCopyMatcher.CalculateBulkQuantity(
                        latest.Item.StackSize, perStack, s.BulkTakeMode, s.BulkMaxStacks)
                    : (ushort)Math.Min(latest.Item.StackSize, perStack);
                if (requested == 0) return null;

                var payload = QolCheatsStashCopyMatcher.CloneForWithdraw(latest.Item, requested);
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
                    return new StackCopyResult(false, null, null);

                stash.SetLastTab(tab);
                return new StackCopyResult(true, main.Any ? main : null, expanded?.Any == true ? expanded : null);
            });

            if (outcome is null)
                return false;
            if (!outcome.Placed)
                return true;

            if (outcome.Main is { } mainStack && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                await Program.PlayerOf(player).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                        items.NextRevision(PlayerInventories.MainInventory),
                        mainStack.RemovedIds,
                        mainStack.AddedItems),
                    $"qolcheats.stashcopy: stack copy {itemId} from tab {tab} -> main inventory");
            }
            if (outcome.Expanded is { } expStack && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                await Program.PlayerOf(player).Send(
                    InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(PlayerInventories.ExpandedInventory),
                        items.NextRevision(PlayerInventories.ExpandedInventory),
                        expStack.RemovedIds,
                        expStack.AddedItems),
                    $"qolcheats.stashcopy: stack copy {itemId} from tab {tab} -> expanded inventory");
            }
            if (outcome.Main is not null && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                await GameEvents.RunInventoryChanged(player, PlayerInventories.MainInventory);
            if (outcome.Expanded is not null && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                await GameEvents.RunInventoryChanged(player, PlayerInventories.ExpandedInventory);
            return true;
        }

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
                return new SingleCopyResult(false, 0, null);

            var added = items.Add(targetRow, dst.X, dst.Y, QolCheatsStashCopyMatcher.CloneForWithdraw(latest.Item));
            stash.SetLastTab(tab);
            return new SingleCopyResult(true, targetRow, added);
        });

        if (nonStackOutcome is null)
            return false;
        if (!nonStackOutcome.Placed || nonStackOutcome.Added is not { } placed)
            return true;

        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            await Program.PlayerOf(player).Send(
                InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(nonStackOutcome.Row),
                    items.NextRevision(nonStackOutcome.Row),
                    [],
                    [placed]),
                $"qolcheats.stashcopy: copy {itemId} from tab {tab} -> row {nonStackOutcome.Row} ({placed.X},{placed.Y}) as {placed.Id}");
        }
        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            await GameEvents.RunInventoryChanged(player, nonStackOutcome.Row);
        return true;
    }

    async Task<bool> CopyBlightOilAsync(Player player, AccountStash stash, int tab, uint itemId)
    {
        if (!IsTabCopyEnabled(stash, tab, out byte tabType))
            return false;
        if (tabType != StashRules.Blight)
            return await CopyToInventoryAsync(player, stash, tab, itemId, bulk: false);

        var rules = Game.ItemsFor(player).Stash;
        var (_, tabItems) = stash.Inventory(tab);
        var oil = FindItem(tabItems, itemId);
        if (oil is null || oil.Item.MercenaryLocked)
            return false;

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

            var oneOil = QolCheatsStashCopyMatcher.CloneForWithdraw(latest.Item, 1);
            var placedTuple = stash.Place(tab, freeSlot, 0, new InventoryItem(0, (byte)freeSlot, 0, oneOil), Game.ShapeOf, out _);
            if (placedTuple is not var (placedItem, displaced) || displaced is not null)
                return new AnointCopyResult(Full: true, Placed: null);

            stash.SetLastTab(tab);
            return new AnointCopyResult(Full: false, Placed: placedItem);
        });

        if (result is null)
            return false;
        if (result.Full || result.Placed is not { } oilPlaced)
            return true;

        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            await Game.SendTabChange(player, stash, tab, [], [oilPlaced],
                $"qolcheats.stashcopy: copy blight oil {itemId} -> anoint slot ({oilPlaced.X}, {oilPlaced.Y}) as {oilPlaced.Id}");
        }
        return true;
    }

    // ── Formatting & lookup helpers ────────────────────────────────────────────────────────────────────────────

    string FormatMarkers() => _markers.Count == 0
        ? (_useChinese() ? "无" : "none")
        : string.Join(", ", _markers);

    static string ReasonLabel(QolCheatsStashCopyMatcher.MatchReason reason, bool zh) => reason switch
    {
        QolCheatsStashCopyMatcher.MatchReason.TabNameMarker => zh ? "页名标记" : "name marker",
        QolCheatsStashCopyMatcher.MatchReason.FolderNameMarker => zh ? "文件夹标记" : "folder marker",
        QolCheatsStashCopyMatcher.MatchReason.TabTypeRule => zh ? "类型规则" : "tab type",
        QolCheatsStashCopyMatcher.MatchReason.ManualCommand => zh ? "手动指令" : "manual command",
        _ => "",
    };

    static QolCheatsStashCopyMatcher.ResolvedTab? FindTopTab(IReadOnlyList<InstanceStash.Tab> records, string query)
    {
        if (int.TryParse(query, out int index))
        {
            if (index >= 0 && index < records.Count && !records[index].Hidden && records[index].HiddenKey == 0
                && records[index].Type is not (StashRules.Folder or StashRules.Trade))
                return QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, index);
        }

        QolCheatsStashCopyMatcher.ResolvedTab? partial = null;
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Hidden || r.HiddenKey != 0 || r.Type is StashRules.Folder or StashRules.Trade) continue;
            if (r.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                return QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, i);
            if (partial is null && r.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                partial = QolCheatsStashCopyMatcher.ResolveTabHierarchy(records, i);
        }
        return partial;
    }

    QolCheatsStashCopyMatcher.MatchReason EvaluateTab(QolCheatsStashCopyMatcher.ResolvedTab resolved, IReadOnlySet<int> manualTabs) =>
        QolCheatsStashCopyMatcher.EvaluateMatch(
            resolved, _markers, _getSettings().MatchFolderMarker, _infiniteTabTypes, manualTabs);

    static InventoryItem? FindItem(IReadOnlyList<InventoryItem> items, uint itemId)
    {
        for (int i = 0; i < items.Count; i++)
            if (items[i].Id == itemId) return items[i];
        return null;
    }

    Task Tell(Player player, string zh, string en) =>
        Program.PlayerOf(player).Tell(_useChinese() ? zh : en);

    sealed record StackCopyResult(bool Placed, PlayerInventories.Stacking? Main, PlayerInventories.Stacking? Expanded);
    sealed record SingleCopyResult(bool Placed, byte Row, InventoryItem? Added);
    sealed record AnointCopyResult(bool Full, InventoryItem? Placed);
}
