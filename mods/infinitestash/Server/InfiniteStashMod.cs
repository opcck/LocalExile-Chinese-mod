using System.Text;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>
/// Stash Copy Withdraw (infinitestash): keeps original items intact when withdrawing from selected stash tabs across all stash types.
/// Tabs are matched by name marker (default "*"), parent folder marker, optional fixed tab types, or per-league
/// /infstash chat commands stored in AccountStash.ModuleData.
/// </summary>
public sealed partial class InfiniteStashMod : IMod, IDisposable
{
    sealed record MatchingSettings(string NameMarkers, bool MatchFolderMarker, string[] InfiniteTabTypes);
    sealed record BehaviorSettings(string BulkTakeMode, int BulkMaxStacks, bool ExcludeCraftingSlots, bool AllowGuildStash);
    sealed record Choices(bool Enabled, string Language, MatchingSettings Matching, BehaviorSettings Behavior);

    const string ManualTabsModuleKey = "infinitestash.tabs.v1";

    Choices _choices = new(
        true,
        "auto",
        new("*", true, []),
        new("capped", 10, true, false));

    IReadOnlyList<string> _markers = ["*"];
    HashSet<byte> _infiniteTabTypes = [];
    bool _autoChinese;
    bool _disposed;

    bool UseChinese =>
        string.Equals(_choices.Language, "zh", StringComparison.OrdinalIgnoreCase)
        || (!string.Equals(_choices.Language, "en", StringComparison.OrdinalIgnoreCase) && _autoChinese);

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        _markers = InfiniteStashMatcher.ParseMarkers(_choices.Matching.NameMarkers);
        _infiniteTabTypes = InfiniteStashMatcher.ParseTabTypes(_choices.Matching.InfiniteTabTypes);
        _autoChinese = ResolveWaypointChinese();
        SyncWaypointFiles(mod.Folder);
        StartWaypointLanguageWatch(mod.Folder);

        mod.Log($"loaded (enabled={_choices.Enabled}, markers=[{string.Join(", ", _markers)}], " +
            $"folder={_choices.Matching.MatchFolderMarker}, types={_infiniteTabTypes.Count}, " +
            $"bulk={_choices.Behavior.BulkTakeMode}:{_choices.Behavior.BulkMaxStacks}, " +
            $"excludeCrafting={_choices.Behavior.ExcludeCraftingSlots}, guild={_choices.Behavior.AllowGuildStash}, " +
            $"lang={(_choices.Language == "auto" ? (_autoChinese ? "auto:zh" : "auto:en") : _choices.Language)})");

        GameEvents.Packet(InstanceItems.PickUpItemId).Add(id, HandlePickUpItem);
        GameEvents.Packet(InstanceItems.SplitStackId).Add(id, HandleSplitStack);
        GameEvents.Packet(InstanceStash.TakeFromTabId).Add(id, HandleTakeFromTab);
        GameEvents.Packet(InstanceStash.SubTabClickId).Add(id, HandleSubTabClick);
        GameEvents.Packet(InstanceStash.TakeBlightOilId).Add(id, HandleTakeBlightOil);
        GameEvents.Packet(InstanceHarvest.MoveItemId).Add(id, HandleHarvestMoveItem);

        GameEvents.Command(id, "infstash",
            "/infstash [toggle | list | add <tab> | remove <tab> | clear | status]",
            HandleCommand);
    }

    public void Dispose()
    {
        _disposed = true;
        StopWaypointLanguageWatch();
    }

    static HashSet<int> ReadManualTabs(AccountStash stash) =>
        InfiniteStashMatcher.ParseManualTabIds(stash.ModuleData(ManualTabsModuleKey));

    static bool ToggleManualTab(AccountStash stash, int topTabIndex)
    {
        bool enabledNow = false;
        stash.ChangeModuleData(ManualTabsModuleKey, raw =>
        {
            var set = InfiniteStashMatcher.ParseManualTabIds(raw);
            if (!set.Remove(topTabIndex))
            {
                set.Add(topTabIndex);
                enabledNow = true;
            }
            else
            {
                enabledNow = false;
            }
            return InfiniteStashMatcher.SerializeManualTabIds(set);
        });
        return enabledNow;
    }

    static bool SetManualTab(AccountStash stash, int topTabIndex, bool enable)
    {
        bool changed = false;
        stash.ChangeModuleData(ManualTabsModuleKey, raw =>
        {
            var set = InfiniteStashMatcher.ParseManualTabIds(raw);
            changed = enable ? set.Add(topTabIndex) : set.Remove(topTabIndex);
            return InfiniteStashMatcher.SerializeManualTabIds(set);
        });
        return changed;
    }

    static int ClearManualTabs(AccountStash stash)
    {
        int removed = 0;
        stash.ChangeModuleData(ManualTabsModuleKey, raw =>
        {
            var set = InfiniteStashMatcher.ParseManualTabIds(raw);
            removed = set.Count;
            return null;
        });
        return removed;
    }

    async Task HandleCommand(Player player, string[] args)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var stash = Game.PersonalStashOf(player);
        var records = stash.Records(null);

        if (args.Length == 0 || args[0].Equals("toggle", StringComparison.OrdinalIgnoreCase))
        {
            int current = stash.LastTab;
            if (InfiniteStashMatcher.ResolveTabHierarchy(records, current) is not { } resolved)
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
                    $"* [Stash Copy Withdraw] Manually enabled tab #{resolved.Index} \"{resolved.Name}\" (copy on withdraw saved for this league).");
            }
            else if (reason != InfiniteStashMatcher.MatchReason.None)
            {
                string whyZh = ReasonLabel(reason, zh: true);
                string whyEn = ReasonLabel(reason, zh: false);
                await Tell(player,
                    $"★ [仓库取出不减] 已关闭 #{resolved.Index}「{resolved.Name}」的手动开关，但该页仍因【{whyZh}】处于取出不减状态。",
                    $"* [Stash Copy Withdraw] Removed manual override on tab #{resolved.Index} \"{resolved.Name}\", but it stays active via [{whyEn}].");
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
                $"★ [仓库取出不减] 已清空当前联盟的 {count} 条手动指令开关（页名标记、文件夹标记与类型规则不受影响）。",
                $"* [Stash Copy Withdraw] Cleared {count} manual tab toggle(s) for this league (name markers, folder markers, and tab-type rules still apply).");
            return;
        }
        if (sub is "add" or "on" or "remove" or "rm" or "off")
        {
            bool enable = sub is "add" or "on";
            if (args.Length < 2)
            {
                await Tell(player,
                    "用法：/infstash add <页编号或页名> | /infstash remove <页编号或页名> | /infstash list",
                    "Usage: /infstash add <tab index or name> | /infstash remove <tab index or name> | /infstash list");
                return;
            }
            string query = string.Join(' ', args[1..]).Trim();
            if (FindTopTab(records, query) is not { } target)
            {
                await Tell(player,
                    $"★ [仓库取出不减] 找不到仓库页「{query}」，输入 /infstash list 查看所有编号与名称。",
                    $"* [Stash Copy Withdraw] Stash tab \"{query}\" not found. Use /infstash list to see indices and names.");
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
                if (remaining != InfiniteStashMatcher.MatchReason.None)
                {
                    await Tell(player,
                        $"★ [仓库取出不减] 已移除 #{target.Index}「{target.Name}」的手动开关，但仍因【{ReasonLabel(remaining, true)}】生效。",
                        $"* [Stash Copy Withdraw] Removed manual toggle on tab #{target.Index} \"{target.Name}\", but it stays active via [{ReasonLabel(remaining, false)}].");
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
            "★ [仓库取出不减] 指令：/infstash（切换当前页）| /infstash list（查看所有页）| /infstash add/remove <编号或名称> | /infstash clear | /infstash status",
            "* [Stash Copy Withdraw] Commands: /infstash (toggle active tab) | /infstash list | /infstash add/remove <index or name> | /infstash clear | /infstash status");
    }

    async Task ReplyList(Player player, AccountStash stash, IReadOnlyList<InstanceStash.Tab> records)
    {
        var manual = ReadManualTabs(stash);
        var visible = new List<InfiniteStashMatcher.ResolvedTab>();
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Hidden || r.HiddenKey != 0 || r.Type is StashRules.Folder or StashRules.Trade) continue;
            if (InfiniteStashMatcher.ResolveTabHierarchy(records, i) is { } resolved)
                visible.Add(resolved);
        }

        if (visible.Count == 0)
        {
            await Tell(player, "★ [仓库取出不减] 当前个人仓库无可见仓库页。", "* [Stash Copy Withdraw] No visible personal stash tabs.");
            return;
        }

        bool zh = UseChinese;
        int activeCount = 0;
        var sb = new StringBuilder();
        var lines = new List<string>(visible.Count + 1);
        foreach (var tab in visible)
        {
            var reason = EvaluateTab(tab, manual);
            if (reason != InfiniteStashMatcher.MatchReason.None) activeCount++;
            string folderPart = tab.FolderName is { Length: > 0 } fn
                ? (zh ? $" [文件夹:{fn}]" : $" [Folder:{fn}]")
                : "";
            string statePart = reason != InfiniteStashMatcher.MatchReason.None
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
        var manual = ReadManualTabs(stash);
        int total = 0, active = 0;
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Hidden || r.HiddenKey != 0 || r.Type is StashRules.Folder or StashRules.Trade) continue;
            if (InfiniteStashMatcher.ResolveTabHierarchy(records, i) is not { } resolved) continue;
            total++;
            if (EvaluateTab(resolved, manual) != InfiniteStashMatcher.MatchReason.None) active++;
        }

        string bulkSummaryZh = _choices.Behavior.BulkTakeMode.ToLowerInvariant() switch
        {
            "onestack" => "仅 1 组",
            "fillinventory" => "填满背包",
            _ => $"最多 {Math.Clamp(_choices.Behavior.BulkMaxStacks, 1, 60)} 组",
        };
        string bulkSummaryEn = _choices.Behavior.BulkTakeMode.ToLowerInvariant() switch
        {
            "onestack" => "1 stack only",
            "fillinventory" => "fill inventory",
            _ => $"capped at {Math.Clamp(_choices.Behavior.BulkMaxStacks, 1, 60)} stacks",
        };

        await Tell(player,
            $"★ [仓库取出不减] 状态：{(_choices.Enabled ? "已开启" : "已关闭")} | 生效页：{active}/{total} | 页名标记：{FormatMarkers()} | " +
            $"文件夹标记：{(_choices.Matching.MatchFolderMarker ? "开" : "关")} | 类型规则：{_infiniteTabTypes.Count} 项 | 手动指令页：{manual.Count} 页 | " +
            $"Ctrl+右键：{bulkSummaryZh} | 排除制造槽：{(_choices.Behavior.ExcludeCraftingSlots ? "开" : "关")} | 公会仓：{(_choices.Behavior.AllowGuildStash ? "开" : "关")}",
            $"* [Stash Copy Withdraw] Status: {(_choices.Enabled ? "ON" : "OFF")} | Active tabs: {active}/{total} | Markers: {FormatMarkers()} | " +
            $"Folder marker: {(_choices.Matching.MatchFolderMarker ? "ON" : "OFF")} | Type rules: {_infiniteTabTypes.Count} | Manual tabs: {manual.Count} | " +
            $"Ctrl+Right-Click: {bulkSummaryEn} | Exclude crafting slots: {(_choices.Behavior.ExcludeCraftingSlots ? "ON" : "OFF")} | Guild stash: {(_choices.Behavior.AllowGuildStash ? "ON" : "OFF")}");
    }

    string FormatMarkers() => _markers.Count == 0
        ? (UseChinese ? "无（已关闭）" : "none (disabled)")
        : string.Join(", ", _markers);

    static string ReasonLabel(InfiniteStashMatcher.MatchReason reason, bool zh) => reason switch
    {
        InfiniteStashMatcher.MatchReason.TabNameMarker => zh ? "页名标记" : "name marker",
        InfiniteStashMatcher.MatchReason.FolderNameMarker => zh ? "文件夹标记" : "folder marker",
        InfiniteStashMatcher.MatchReason.TabTypeRule => zh ? "类型规则" : "tab type",
        InfiniteStashMatcher.MatchReason.ManualCommand => zh ? "手动指令" : "manual command",
        _ => "",
    };

    static InfiniteStashMatcher.ResolvedTab? FindTopTab(IReadOnlyList<InstanceStash.Tab> records, string query)
    {
        if (int.TryParse(query, out int index))
        {
            if (index >= 0 && index < records.Count && !records[index].Hidden && records[index].HiddenKey == 0
                && records[index].Type is not (StashRules.Folder or StashRules.Trade))
            {
                return InfiniteStashMatcher.ResolveTabHierarchy(records, index);
            }
        }

        InfiniteStashMatcher.ResolvedTab? partial = null;
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Hidden || r.HiddenKey != 0 || r.Type is StashRules.Folder or StashRules.Trade) continue;
            if (r.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                return InfiniteStashMatcher.ResolveTabHierarchy(records, i);
            if (partial is null && r.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                partial = InfiniteStashMatcher.ResolveTabHierarchy(records, i);
        }
        return partial;
    }

    InfiniteStashMatcher.MatchReason EvaluateTab(InfiniteStashMatcher.ResolvedTab resolved, IReadOnlySet<int> manualTabs) =>
        InfiniteStashMatcher.EvaluateMatch(
            resolved,
            _markers,
            _choices.Matching.MatchFolderMarker,
            _infiniteTabTypes,
            manualTabs);

    Task Tell(Player player, string zh, string en) =>
        Program.PlayerOf(player).Tell(UseChinese ? zh : en);
}
