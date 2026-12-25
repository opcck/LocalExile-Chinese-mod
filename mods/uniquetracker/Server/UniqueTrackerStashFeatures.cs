using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

public sealed partial class UniqueTrackerMod
{
    readonly ConditionalWeakTable<AccountStash, HashSet<uint>> _maxRolledItemIds = new();

    static readonly Regex LowerIsBetter = new(
        @"damage_taken_(from_hits_|over_time_|from_crit_)?\+|_cost_\+|charges_used_\+|requirements?_\+"
        + @"|^(local_)?self_.*(duration|effect)_\+%|(curse|chill|shocked)_effect(iveness)?_on_self_\+%|ailment_on_self_duration_\+%"
        + @"|against_self|^self_.*damage_on_.*skill_use|life_taken_per_minute|reservation_efficiency_-2%_per_1|^-%_of_your",
        RegexOptions.CultureInvariant);

    static readonly Regex OnEnemies = new(
        @"enem(y|ies).*damage_taken|ailment_types|chilling_areas",
        RegexOptions.CultureInvariant);

    static bool PicksSomething(string stat) => stat.Contains("_index", StringComparison.Ordinal)
        || stat.StartsWith("local_unique_jewel_alternate_tree_", StringComparison.Ordinal)
        || stat.StartsWith("unique_jewel_grants_notable_hash_part_", StringComparison.Ordinal)
        || stat is "local_jewel_variable_ring_radius_value" or "veiled_mod_seed";

    static bool LessIsBetter(string stat) => LowerIsBetter.IsMatch(stat) && !OnEnemies.IsMatch(stat);

    static bool IsUniqueStashChildTab(AccountStash stash, int tab)
    {
        for (int parent = 0; parent < stash.Count; parent++)
        {
            if (stash.TabType(parent) != StashRules.Unique) continue;
            foreach (int child in stash.UniqueChildren(parent))
                if (child == tab) return true;
        }
        return false;
    }

    /// <summary>Max-rolls a unique item's implicit/explicit mod values (matching /item_max's PicksSomething and
    /// LessIsBetter rules) and armour base defence percentile, and auto-identifies it (including corrupted uniques).</summary>
    static Item MaxRollUnique(Player player, Item item)
    {
        var mods = Game.ItemsFor(player).Mods;
        var own = Game.UniquesFor(player).RollsOf(item);
        bool changed = !item.Identified;

        byte defenceRoll = item.Components.Contains("Armour")
            ? Item.MaximumDefenceBaseRoll
            : item.DefenceBaseRoll;
        if (defenceRoll != item.DefenceBaseRoll) changed = true;

        var newMods = new List<ItemMod>(item.Mods.Count);
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var on = item.Mods[i];
            if (on.Section is not (ModSection.Implicit or ModSection.Explicit) || mods.ByHash(on.Hash) is not { } mod)
            {
                newMods.Add(on);
                continue;
            }
            var vals = new List<int>(mod.Stats.Count);
            bool modChanged = on.Values.Count != mod.Stats.Count;
            for (int stat = 0; stat < mod.Stats.Count; stat++)
            {
                int val;
                if (PicksSomething(mod.Stats[stat].Name) && stat < on.Values.Count)
                {
                    val = on.Values[stat];
                }
                else
                {
                    var (min, max) = own?.Invoke(mod, on.Section, stat) ?? mod.RangeAt(stat);
                    val = LessIsBetter(mod.Stats[stat].Name) ? Math.Min(min, max) : Math.Max(min, max);
                }
                if (stat < on.Values.Count && on.Values[stat] != val) modChanged = true;
                vals.Add(val);
            }
            if (modChanged)
            {
                changed = true;
                newMods.Add(new ItemMod(on.Section, mod.Hash, vals));
            }
            else
            {
                newMods.Add(on);
            }
        }

        if (!changed) return item;
        return item with
        {
            Identified = true,
            DefenceBaseRoll = defenceRoll,
            Mods = newMods,
        };
    }

    async Task<bool> HandleInfinitePickUp(Player player, byte[] bytes)
    {
        if (!_choices.UniqueStash.InfiniteWithdraw) return false;
        if (!player.StashOpen || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;

        var pick = InstanceItems.ReadPickUpItem(bytes);
        var stash = Game.PersonalStashOf(player);
        if (stash.TabOf(pick.InventoryId) is not int tab || !IsUniqueStashChildTab(stash, tab))
            return false;

        var items = Game.ItemsOf(player);
        if (items.Items(PlayerInventories.Cursor).Count > 0)
            return false;

        var (_, tabItems) = stash.Inventory(tab);
        InventoryItem? src = null;
        for (int i = 0; i < tabItems.Count; i++)
        {
            if (tabItems[i].Id == pick.ItemId) { src = tabItems[i]; break; }
        }
        if (src is null) return false;

        var added = items.Add(PlayerInventories.Cursor, 0, 0, src.Item);
        await Program.PlayerOf(player).Send(
            InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor),
                [],
                [added]),
            $"uniquetracker: infinite withdraw copy {src.Id} from tab {tab} -> cursor {added.Id}");
        return true;
    }

    async Task<bool> HandleInfiniteQuickTake(Player player, byte[] bytes)
    {
        if (!_choices.UniqueStash.InfiniteWithdraw) return false;
        if (!player.StashOpen || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;

        var move = InstanceStash.ReadTakeFromTab(bytes);
        if (move.Kind != InstanceStash.Personal) return false;

        var stash = Game.PersonalStashOf(player);
        if (!IsUniqueStashChildTab(stash, move.Tab)) return false;

        var (_, tabItems) = stash.Inventory(move.Tab);
        InventoryItem? src = null;
        for (int i = 0; i < tabItems.Count; i++)
        {
            if (tabItems[i].Id == move.ItemId) { src = tabItems[i]; break; }
        }
        if (src is null) return false;

        if (Game.ShapeOf(src.Item) is not { } shape) return false;

        var items = Game.ItemsOf(player);
        byte targetRow = PlayerInventories.MainInventory;
        var cell = items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, Game.ShapeOf);
        if (cell is null && Game.ExpandedInventoryGranted(player))
        {
            targetRow = PlayerInventories.ExpandedInventory;
            cell = items.FreeCell(PlayerInventories.ExpandedInventory, shape.Width, shape.Height, Game.ShapeOf);
        }
        if (cell is not { } dst)
            return true; // no room in inventory; refuse cleanly without removing from Unique Stash

        var added = items.Add(targetRow, dst.X, dst.Y, src.Item);
        await Program.PlayerOf(player).Send(
            InstanceItems.InventoryChange(
                PlayerInventories.InventoryId(targetRow),
                items.NextRevision(targetRow),
                [],
                [added]),
            $"uniquetracker: infinite quick-take copy {src.Id} from tab {move.Tab} -> row {targetRow} ({dst.X},{dst.Y}) as {added.Id}");

        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            await GameEvents.RunInventoryChanged(player, targetRow);
        return true;
    }

    async Task SyncAutoMaxRollInUniqueStash(Player player)
    {
        if (!_choices.UniqueStash.AutoMaxRollOnDeposit || !player.StashOpen) return;
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;

        var stash = Game.PersonalStashOf(player);
        var seen = _maxRolledItemIds.GetOrCreateValue(stash);
        await MaxRollUniqueStashCore(player, stash, seen, onlyUnseen: true);
    }

    async Task ReplyMaxRollAll(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var stash = Game.PersonalStashOf(player);
        var seen = _maxRolledItemIds.GetOrCreateValue(stash);
        var (updated, scanned) = await MaxRollUniqueStashCore(player, stash, seen, onlyUnseen: false);

        string msg = UseChinese
            ? $"★ [传奇图鉴] 传奇仓库满 Roll 完成：已更新 {updated:N0} / {scanned:N0} 件传奇装备（未鉴定已自动鉴定，含已腐化装备）。"
            : $"* [Unique Tracker] Unique Stash max-roll complete: updated {updated:N0} / {scanned:N0} unique(s) (auto-identified, including corrupted).";
        await Program.PlayerOf(player).Tell(msg);
    }

    async Task<(int Updated, int Scanned)> MaxRollUniqueStashCore(Player player, AccountStash stash, HashSet<uint> seen, bool onlyUnseen)
    {
        int updatedCount = 0;
        int scannedCount = 0;
        var tabUpdates = new List<(int Tab, List<uint> Gone, List<InventoryItem> Added)>();

        for (int parent = 0; parent < stash.Count; parent++)
        {
            if (!stash.IsShownTab(parent) || stash.TabType(parent) != StashRules.Unique) continue;
            foreach (int child in stash.UniqueChildren(parent))
            {
                var (_, items) = stash.Inventory(child);
                if (items.Count == 0) continue;

                List<InventoryItem>? pending = null;
                for (int i = 0; i < items.Count; i++)
                {
                    var entry = items[i];
                    if (entry.Item.Rarity != ItemRarity.Unique) continue;
                    scannedCount++;
                    if (onlyUnseen)
                    {
                        lock (seen)
                        {
                            if (seen.Contains(entry.Id)) continue;
                        }
                    }
                    var maxed = MaxRollUnique(player, entry.Item);
                    if (ReferenceEquals(maxed, entry.Item))
                    {
                        lock (seen) seen.Add(entry.Id);
                        continue;
                    }
                    (pending ??= []).Add(entry with { Item = maxed });
                }

                if (pending is null) continue;

                var gone = new List<uint>(pending.Count);
                var added = new List<InventoryItem>(pending.Count);
                Saves.Atomically(() =>
                {
                    foreach (var next in pending)
                    {
                        if (stash.Take(child, next.Id) is not { } taken) continue;
                        var placed = stash.Place(child, taken.X, taken.Y, taken with { Item = next.Item }, Game.ShapeOf, out _);
                        if (placed is var (newItem, _))
                        {
                            gone.Add(taken.Id);
                            added.Add(newItem);
                            lock (seen) seen.Add(newItem.Id);
                            updatedCount++;
                        }
                        else
                        {
                            // Fallback safety: restore original item if placement ever failed
                            stash.Place(child, taken.X, taken.Y, taken, Game.ShapeOf, out _);
                        }
                    }
                });

                if (gone.Count > 0)
                    tabUpdates.Add((child, gone, added));
            }
        }

        if (player.StashOpen && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            foreach (var (tab, gone, added) in tabUpdates)
            {
                await Game.SendTabChange(player, stash, tab, gone, added,
                    $"uniquetracker: max-rolled {added.Count} unique(s) in tab {tab}");
            }
        }

        return (updatedCount, scannedCount);
    }
}
