using System.Diagnostics;
using System.Globalization;
using DropFilter;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>
/// Server Drop Filter: evaluates the player's active client <c>.filter</c> file before drops are added to
/// <see cref="InstanceGround"/> or broadcast to the client, suppressing <c>Hide</c>-matched items with zero per-drop
/// heap allocations and fail-open safety guarantees.
/// </summary>
public sealed partial class DropFilterMod : IMod, IDisposable
{
    const string UniqueTrackerBridgeKey = "localexile.uniquetracker.checkOwned";

    sealed record FilterSettings(bool AutoDetectFromConfig, string FilterFolder, string FilterFile, bool AutoReload);
    sealed record SafetySettings(
        bool NeverHideUniques,
        string OwnedUniques,
        bool NeverHideCurrency,
        bool NeverHideSynthesisedOrFractured,
        bool NeverHideSixLinks);
    sealed record Choices(
        bool Enabled,
        bool DryRun,
        string Language,
        FilterSettings Filter,
        SafetySettings Safety);

    readonly Lock _reloadLock = new();
    readonly FilterLocator _locator = new();

    Choices _choices = new(
        true,
        false,
        "auto",
        new(true, "", "", true),
        new(true, "off", false, true, true));

    GameLookupCache _cache = new();
    CompiledFilter? _compiled;
    FilterLocator.Resolution? _lastResolution;
    string? _lastError;

    volatile bool _enabled = true;
    volatile bool _dryRun;
    bool _autoChinese;
    bool _disposed;
    Action<string> _log = _ => { };

    long _shownCount;
    long _hiddenCount;
    long _dryRunHiddenCount;
    long _safetyAllowedCount;
    long _failOpenAllowedCount;
    long _ownedUniqueHiddenCount;

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        _log = mod.Log;
        _enabled = _choices.Enabled;
        _dryRun = _choices.DryRun;
        _autoChinese = ResolveWaypointChinese();
        SyncWaypointFiles(mod.Folder);
        StartWaypointLanguageWatch(mod.Folder);
        _cache = new GameLookupCache();

        ReloadFilter("startup");
        UpdateWatchers();

        GameEvents.GroundItemClaiming.Add(id, OnClaimGroundItem);
        GameEvents.Command(id, "dropfilter",
            "/dropfilter [status|on|off|dryrun on|off|reload|test <BaseType>] (Server Drop Filter / 服务端掉落过滤)",
            HandleCommand);
    }

    public void Dispose()
    {
        _disposed = true;
        StopWaypointLanguageWatch();
        _locator.Dispose();
        Volatile.Write(ref _compiled, null);
    }

    bool UseChinese => _choices.Language.ToLowerInvariant() switch
    {
        "zh" => true,
        "en" => false,
        _ => _autoChinese,
    };

    SafetyOptions CurrentSafety => new(
        _choices.Safety.NeverHideUniques,
        _choices.Safety.NeverHideCurrency,
        _choices.Safety.NeverHideSynthesisedOrFractured,
        _choices.Safety.NeverHideSixLinks);

    void UpdateWatchers()
    {
        var res = _lastResolution;
        _locator.Watch(
            _choices.Filter.AutoReload,
            _choices.Filter.FilterFolder,
            res?.FilterPath,
            res?.ConfigPath,
            () =>
            {
                if (_disposed) return;
                ReloadFilter("auto-reload");
            });
    }

    bool ReloadFilter(string trigger)
    {
        lock (_reloadLock)
        {
            if (_disposed) return false;
            var res = FilterLocator.Resolve(
                _choices.Filter.AutoDetectFromConfig,
                _choices.Filter.FilterFolder,
                _choices.Filter.FilterFile);
            _lastResolution = res;

            if (res.FilterPath is null)
            {
                Volatile.Write(ref _compiled, null);
                _lastError = res.Warning ?? "No filter file resolved.";
                _log($"[{trigger}] {_lastError} Suppression is inactive.");
                return false;
            }

            try
            {
                var sw = Stopwatch.StartNew();
                var compiled = FilterParser.ParseFile(res.FilterPath, _cache.Classes);
                sw.Stop();
                Volatile.Write(ref _compiled, compiled);
                _lastError = null;
                string unknownSummary = compiled.UnknownKeywords.Length > 0
                    ? $", unknown=[{string.Join(", ", compiled.UnknownKeywords)}]"
                    : "";
                _log($"[{trigger}] compiled '{compiled.FileName}' in {sw.ElapsedMilliseconds} ms " +
                    $"(blocks={compiled.AllBlocks.Length}: Show={compiled.ShowCount}, Hide={compiled.HideCount}, Minimal={compiled.MinimalCount}, " +
                    $"disabledHide={compiled.DisabledHideCount}, bilingualBase={compiled.ExtractedBilingualBaseCount}{unknownSummary}, " +
                    $"state={(_enabled ? (_dryRun ? "dry-run" : "active") : "off")})");
                return true;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _log($"[{trigger}] failed to parse '{res.FilterPath}': {ex.Message}");
                return false;
            }
        }
    }

    bool OnClaimGroundItem(Player player, WorldItemObject worldItem)
    {
        if (!_enabled) return false;
        var compiled = Volatile.Read(ref _compiled);
        if (compiled is null) return false;
        if (worldItem.PlayerDropped) return false;

        var item = worldItem.Item;
        string ownedMode = (_choices.Safety.OwnedUniques ?? "off").ToLowerInvariant();
        int trackerOwned = -1;
        if (item.Rarity == ItemRarity.Unique && ownedMode is "hiddenonly" or "allowned"
            && AppDomain.CurrentDomain.GetData(UniqueTrackerBridgeKey) is Func<Player, Item, int> checkOwned)
        {
            trackerOwned = CheckOwnedByAllViewers(player, item, checkOwned);
            if (trackerOwned == 1 && ownedMode == "allowned")
            {
                if (_dryRun)
                {
                    Interlocked.Increment(ref _dryRunHiddenCount);
                    Interlocked.Increment(ref _ownedUniqueHiddenCount);
                    return false;
                }
                Interlocked.Increment(ref _hiddenCount);
                Interlocked.Increment(ref _ownedUniqueHiddenCount);
                return true;
            }
        }

        var catalog = Game.ItemsFor(player);
        var baseType = catalog.ByHash(item.TypeHash);
        if (baseType is null)
        {
            Interlocked.Increment(ref _safetyAllowedCount);
            return false;
        }

        var safety = CurrentSafety;
        if (trackerOwned == 0)
            safety = safety with { NeverHideUniques = true };
        else if (trackerOwned == 1 && ownedMode == "hiddenonly")
            safety = safety with { NeverHideUniques = false };

        int areaLevel = ResolveAreaLevel(player);
        var result = FilterEvaluator.Evaluate(
            compiled,
            _cache,
            catalog,
            Game.UniquesFor(player),
            item,
            baseType,
            areaLevel,
            safety,
            isPlayerDropped: worldItem.PlayerDropped);

        if (result.ShouldHide)
        {
            if (trackerOwned == 1)
                Interlocked.Increment(ref _ownedUniqueHiddenCount);
            if (_dryRun)
            {
                Interlocked.Increment(ref _dryRunHiddenCount);
                return false;
            }
            Interlocked.Increment(ref _hiddenCount);
            return true;
        }

        switch (result.Outcome)
        {
            case EvalOutcome.ShowBySafety:
                Interlocked.Increment(ref _safetyAllowedCount);
                break;
            case EvalOutcome.ShowByFailOpen:
                Interlocked.Increment(ref _failOpenAllowedCount);
                break;
            default:
                Interlocked.Increment(ref _shownCount);
                break;
        }
        return false;
    }

    static int CheckOwnedByAllViewers(Player player, Item item, Func<Player, Item, int> checkOwned)
    {
        var instance = player.Instance;
        bool sawAny = false;
        foreach (var peer in instance.InGamePlayers())
        {
            if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance) || !peer.Connection.PlayerSent)
                continue;
            sawAny = true;
            int status = checkOwned(peer, item);
            if (status <= 0) return status;
        }
        return sawAny ? 1 : checkOwned(player, item);
    }

    static int ResolveAreaLevel(Player player)
    {
        if (player.Instance.Map is { Area.Level: > 0 } map)
            return map.Area.Level;
        int lab = LabyrinthDay.AreaLevel(player.Layout.Id, player.Seed);
        return lab > 0 ? lab : ServerLevels.AreaLevel(player.Layout.Id);
    }

    async Task HandleCommand(Player player, string[] args)
    {
        var tell = Program.PlayerOf(player);
        if (args.Length == 0 || args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            await tell.Tell(BuildStatusMessage());
            return;
        }

        string cmd = args[0].ToLowerInvariant();
        switch (cmd)
        {
            case "on":
                _enabled = true;
                await tell.Tell(UseChinese
                    ? $"[掉落过滤] 已开启（模式: {(_dryRun ? "演习 Dry-Run" : "正式拦截")}）。"
                    : $"[Drop Filter] Enabled (mode: {(_dryRun ? "dry-run" : "active")}).");
                return;

            case "off":
                _enabled = false;
                await tell.Tell(UseChinese
                    ? "[掉落过滤] 已暂停，所有物品将正常掉落。"
                    : "[Drop Filter] Paused; all items will drop normally.");
                return;

            case "dryrun":
                if (args.Length >= 2)
                {
                    if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase)) _dryRun = true;
                    else if (args[1].Equals("off", StringComparison.OrdinalIgnoreCase)) _dryRun = false;
                    else _dryRun = !_dryRun;
                }
                else
                {
                    _dryRun = !_dryRun;
                }
                await tell.Tell(UseChinese
                    ? $"[掉落过滤] 演习模式（仅统计不拦截）: {(_dryRun ? "已开启" : "已关闭 — 现为正式拦截")}。"
                    : $"[Drop Filter] Dry-run mode (stats only): {(_dryRun ? "ON" : "OFF — live suppression active")}.");
                return;

            case "reload":
                bool ok = ReloadFilter("command");
                UpdateWatchers();
                await tell.Tell(ok
                    ? BuildStatusMessage()
                    : (UseChinese
                        ? $"[掉落过滤] 重载失败: {_lastError ?? "未找到过滤器文件"}"
                        : $"[Drop Filter] Reload failed: {_lastError ?? "no filter file found"}"));
                return;

            case "reset":
                Interlocked.Exchange(ref _shownCount, 0);
                Interlocked.Exchange(ref _hiddenCount, 0);
                Interlocked.Exchange(ref _dryRunHiddenCount, 0);
                Interlocked.Exchange(ref _safetyAllowedCount, 0);
                Interlocked.Exchange(ref _failOpenAllowedCount, 0);
                Interlocked.Exchange(ref _ownedUniqueHiddenCount, 0);
                await tell.Tell(UseChinese
                    ? "[掉落过滤] 本会话统计计数已清零。"
                    : "[Drop Filter] Session statistics reset.");
                return;

            case "test":
                if (args.Length < 2)
                {
                    await tell.Tell(UseChinese
                        ? "[掉落过滤] 用法: /dropfilter test <英文基底名>（例如 /dropfilter test House of Mirrors 或 /dropfilter test Scroll of Wisdom）"
                        : "[Drop Filter] Usage: /dropfilter test <BaseType> (e.g. /dropfilter test House of Mirrors or /dropfilter test Scroll of Wisdom)");
                    return;
                }
                await tell.Tell(RunTestSimulation(player, string.Join(' ', args.Skip(1))));
                return;

            default:
                await tell.Tell(UseChinese
                    ? "[掉落过滤] 指令: /dropfilter | /dropfilter on | off | dryrun on|off | reload | reset | test <英文基底名>"
                    : "[Drop Filter] Commands: /dropfilter | /dropfilter on | off | dryrun on|off | reload | reset | test <BaseType>");
                return;
        }
    }

    string BuildStatusMessage()
    {
        var compiled = Volatile.Read(ref _compiled);
        long shown = Interlocked.Read(ref _shownCount);
        long hidden = Interlocked.Read(ref _hiddenCount);
        long dryHidden = Interlocked.Read(ref _dryRunHiddenCount);
        long safe = Interlocked.Read(ref _safetyAllowedCount);
        long failOpen = Interlocked.Read(ref _failOpenAllowedCount);
        long ownedHidden = Interlocked.Read(ref _ownedUniqueHiddenCount);
        long total = shown + hidden + dryHidden + safe + failOpen;
        long suppressedOrWould = hidden + dryHidden;
        double pct = total > 0 ? suppressedOrWould * 100.0 / total : 0;

        if (compiled is null)
        {
            return UseChinese
                ? $"[掉落过滤] 未激活（{_lastError ?? "未找到过滤器"}）。请确认游戏已应用过滤器后执行 /dropfilter reload。"
                : $"[Drop Filter] Inactive ({_lastError ?? "no filter loaded"}). Apply a filter in Options and run /dropfilter reload.";
        }

        string modeZh = !_enabled ? "已暂停" : (_dryRun ? "演习(仅统计)" : "正式拦截");
        string modeEn = !_enabled ? "paused" : (_dryRun ? "dry-run" : "active");

        string ownedMode = (_choices.Safety.OwnedUniques ?? "off").ToLowerInvariant();
        bool trackerLinked = AppDomain.CurrentDomain.GetData(UniqueTrackerBridgeKey) is Func<Player, Item, int>;
        string trackerZh = ownedMode == "off" ? ""
            : (trackerLinked
                ? $" | 图鉴联动: {(ownedMode == "allowned" ? "拦截全部已拥有传奇" : "仅拦过滤器隐藏的已拥有传奇")}（已拦 {ownedHidden:N0}）"
                : " | 图鉴联动: 未检测到 Unique Collection Tracker");
        string trackerEn = ownedMode == "off" ? ""
            : (trackerLinked
                ? $" | UniqueTracker: {ownedMode} (owned-hidden={ownedHidden:N0})"
                : " | UniqueTracker: not loaded");

        if (UseChinese)
        {
            return $"[掉落过滤] 状态: {modeZh} | 过滤器: {compiled.FileName} " +
                $"（规则块 {compiled.AllBlocks.Length}：Show {compiled.ShowCount} / Hide {compiled.HideCount} / 保护跳过Hide {compiled.DisabledHideCount}，双语还原 {compiled.ExtractedBilingualBaseCount}） | " +
                $"本会话{(_dryRun ? "模拟拦截" : "已拦截")}: {suppressedOrWould:N0} / {total:N0} ({pct:0.1}%)（安全放行 {safe:N0}，兜底放行 {failOpen:N0}）{trackerZh}。";
        }

        return $"[Drop Filter] Mode: {modeEn} | Filter: {compiled.FileName} " +
            $"(blocks={compiled.AllBlocks.Length}: Show={compiled.ShowCount}, Hide={compiled.HideCount}, safeSkippedHide={compiled.DisabledHideCount}, bilingual={compiled.ExtractedBilingualBaseCount}) | " +
            $"Session {(_dryRun ? "would-hide" : "suppressed")}: {suppressedOrWould:N0} / {total:N0} ({pct:0.1}%) (safety={safe:N0}, failOpen={failOpen:N0}){trackerEn}.";
    }

    string RunTestSimulation(Player player, string query)
    {
        var compiled = Volatile.Read(ref _compiled);
        if (compiled is null)
        {
            return UseChinese
                ? "[掉落过滤] 当前未加载任何过滤器，无法模拟测试。"
                : "[Drop Filter] No active filter loaded.";
        }

        var catalog = Game.ItemsFor(player);
        ItemCatalog.BaseType? baseType = null;
        int gemVariant = 0;

        // Try exact display name first, then Find(), then FindGem() for transfigured/vaal gems.
        foreach (var candidate in catalog.All)
        {
            if (candidate.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                baseType = candidate;
                break;
            }
        }
        baseType ??= catalog.Find(query);
        if (baseType is null && catalog.FindGem(query) is { } foundGem)
        {
            baseType = foundGem.Type;
            gemVariant = foundGem.Variant.Index;
        }
        if (baseType is null)
        {
            return UseChinese
                ? $"[掉落过滤] 未在客户端基底表中找到 \"{query}\"（请使用英文原名，如 House of Mirrors、Scroll of Wisdom）。"
                : $"[Drop Filter] Base type \"{query}\" not found in ItemCatalog.";
        }

        int areaLevel = Math.Max(1, ResolveAreaLevel(player));
        var sample = ItemCatalog.Create(baseType) with
        {
            ItemLevel = (byte)Math.Clamp(areaLevel, 1, 100),
            Rarity = ItemRarity.Normal,
            GemVariant = gemVariant,
            Identified = true,
        };

        var res = FilterEvaluator.Evaluate(
            compiled,
            _cache,
            catalog,
            Game.UniquesFor(player),
            sample,
            baseType,
            areaLevel,
            CurrentSafety);

        string className = baseType.ClassRow >= 0 && baseType.ClassRow < _cache.Classes.Entries.Length
            ? _cache.Classes.Entries[baseType.ClassRow].Name
            : baseType.Class;
        string displayName = gemVariant > 0 && catalog.Gem(baseType) is { } g
            ? g.Variant(gemVariant).Name
            : baseType.Name;

        string decisionZh = res.Outcome switch
        {
            EvalOutcome.HideByRule => $"隐藏拦截 (Hide @ 第 {res.MatchedLine} 行)",
            EvalOutcome.ShowByRule => $"正常掉落 (Show @ 第 {res.MatchedLine} 行)",
            EvalOutcome.ShowBySafety => $"安全白名单放行 ({res.Reason})",
            EvalOutcome.ShowByFailOpen => $"Fail-Open 兜底放行 (第 {res.MatchedLine} 行)",
            _ => "默认掉落 (未命中任何块)",
        };
        string decisionEn = res.Outcome switch
        {
            EvalOutcome.HideByRule => $"HIDE (line {res.MatchedLine})",
            EvalOutcome.ShowByRule => $"SHOW (line {res.MatchedLine})",
            EvalOutcome.ShowBySafety => $"SHOW by safety ({res.Reason})",
            EvalOutcome.ShowByFailOpen => $"SHOW by fail-open (line {res.MatchedLine})",
            _ => "SHOW (default, no matching block)",
        };

        return UseChinese
            ? $"[掉落过滤] 模拟测试 \"{displayName}\"（类别: {className}, 物等/区等: {areaLevel}）=> {decisionZh}"
            : $"[Drop Filter] Test \"{displayName}\" (Class: {className}, iLvl/Area: {areaLevel}) => {decisionEn}";
    }
}
