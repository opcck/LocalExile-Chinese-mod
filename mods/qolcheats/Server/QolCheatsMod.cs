using GameServer.Modding;

/// <summary>
/// QoL Cheats (qolcheats): modular quality-of-life suite for LocalExile combining server scripts with an optional
/// LECE client half. Each feature lives in its own server/client module and syncs live client toggles via
/// <see cref="QolCheatsBridge"/>.
/// </summary>
public sealed partial class QolCheatsMod : IMod, IDisposable
{
    internal sealed record GemImbueSettings(bool Enabled, bool KeepUncorrupted, int MinGemLevel);
    internal sealed record StashCopySettings(
        bool Enabled,
        string NameMarkers,
        bool MatchFolderMarker,
        string[] InfiniteTabTypes,
        string BulkTakeMode,
        int BulkMaxStacks,
        bool ExcludeCraftingSlots,
        bool AllowGuildStash);
    internal sealed record Choices(string Language, GemImbueSettings GemImbue, StashCopySettings StashCopy);

    IModContext? _mod;
    Choices _choices = new(
        "auto",
        new(true, false, 20),
        new(true, "*", true, [], "capped", 10, true, false));
    QolCheatsBridge? _bridge;
    QolCheatsGemImbue? _gemImbue;
    QolCheatsStashCopy? _stashCopy;
    bool _autoChinese;
    volatile bool _disposed;

    internal Choices CurrentChoices => _choices;

    internal bool UseChinese =>
        string.Equals(_choices.Language, "zh", StringComparison.OrdinalIgnoreCase)
        || (!string.Equals(_choices.Language, "en", StringComparison.OrdinalIgnoreCase) && _autoChinese);

    public void Load(IModContext mod)
    {
        _mod = mod;
        string id = mod.Manifest.Id;
        _choices = NormalizeChoices(mod.Settings<Choices>());
        _autoChinese = ResolveWaypointChinese();
        SyncWaypointFiles(mod.Folder);
        StartWaypointLanguageWatch(mod.Folder);

        _bridge = new QolCheatsBridge(id, BuildClientConfig);
        _bridge.Register();

        _gemImbue = new QolCheatsGemImbue(id, () => _choices.GemImbue, mod.Log);
        _gemImbue.Register();

        _stashCopy = new QolCheatsStashCopy(id, () => _choices.StashCopy, () => UseChinese);
        _stashCopy.Register();

        GameEvents.Command(id, "qolcheats",
            "/qolcheats [status | imbue on|off | keepuncorrupted on|off | minlevel <1-21> | stash ...]",
            HandleCommand);

        mod.Log($"loaded (imbue={_choices.GemImbue.Enabled}/keepUncorrupted={_choices.GemImbue.KeepUncorrupted}/minLvl={_choices.GemImbue.MinGemLevel}, " +
            $"stashCopy={_choices.StashCopy.Enabled}/markers=[{string.Join(", ", _stashCopy.Markers)}]/types={_stashCopy.TabTypeRuleCount}, " +
            $"lang={_choices.Language}:{(UseChinese ? "zh" : "en")})");

        _bridge.BroadcastToInGamePlayers();
    }

    public void Dispose()
    {
        _disposed = true;
        StopWaypointLanguageWatch();
        _bridge?.BroadcastDisabledToInGamePlayers();
        _bridge = null;
        _gemImbue = null;
        _stashCopy = null;
        _mod = null;
    }

    QolCheatsClientConfig BuildClientConfig() => new(
        CoinAllowCorrupted: !_disposed && _choices.GemImbue.Enabled);

    static Choices NormalizeChoices(Choices raw)
    {
        string lang = string.IsNullOrWhiteSpace(raw.Language) ? "auto" : raw.Language.Trim();
        var imbue = raw.GemImbue ?? new GemImbueSettings(true, false, 20);
        imbue = imbue with { MinGemLevel = Math.Clamp(imbue.MinGemLevel, 1, 21) };

        var stash = raw.StashCopy ?? new StashCopySettings(true, "*", true, [], "capped", 10, true, false);
        stash = stash with
        {
            NameMarkers = stash.NameMarkers ?? "*",
            InfiniteTabTypes = stash.InfiniteTabTypes ?? [],
            BulkTakeMode = string.IsNullOrWhiteSpace(stash.BulkTakeMode) ? "capped" : stash.BulkTakeMode.Trim(),
            BulkMaxStacks = Math.Clamp(stash.BulkMaxStacks, 1, 60),
        };
        return new Choices(lang, imbue, stash);
    }

    async Task HandleCommand(Player player, string[] args)
    {
        bool zh = UseChinese;
        if (args.Length == 0 || args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            await SendStatus(player, zh);
            return;
        }

        string sub = args[0].ToLowerInvariant();
        switch (sub)
        {
            case "imbue":
                if (args.Length < 2 || !TryParseOnOff(args[1], out bool imbueOn))
                {
                    await Reply(player, zh
                        ? "[体验优化作弊版] 用法：/qolcheats imbue on|off"
                        : "[QoL Cheats] Usage: /qolcheats imbue on|off");
                    return;
                }
                UpdateAndSave(_choices with { GemImbue = _choices.GemImbue with { Enabled = imbueOn } });
                await Reply(player, zh
                    ? $"[体验优化作弊版] 技能硬币重复刷新已{(imbueOn ? "开启" : "关闭")}。"
                    : $"[QoL Cheats] Repeatable Skill Coin imbuing {(imbueOn ? "enabled" : "disabled")}.");
                return;

            case "keepuncorrupted":
            case "uncorrupted":
                if (args.Length < 2 || !TryParseOnOff(args[1], out bool keepUncorrupted))
                {
                    await Reply(player, zh
                        ? "[体验优化作弊版] 用法：/qolcheats keepuncorrupted on|off"
                        : "[QoL Cheats] Usage: /qolcheats keepuncorrupted on|off");
                    return;
                }
                UpdateAndSave(_choices with { GemImbue = _choices.GemImbue with { KeepUncorrupted = keepUncorrupted } });
                await Reply(player, zh
                    ? $"[体验优化作弊版] 灌注时不腐化技能石已{(keepUncorrupted ? "开启" : "关闭")}。"
                    : $"[QoL Cheats] Keep gem uncorrupted on imbue {(keepUncorrupted ? "enabled" : "disabled")}.");
                return;

            case "minlevel":
                if (args.Length < 2 || !int.TryParse(args[1], out int level) || level < 1 || level > 21)
                {
                    await Reply(player, zh
                        ? "[体验优化作弊版] 用法：/qolcheats minlevel <1-21>"
                        : "[QoL Cheats] Usage: /qolcheats minlevel <1-21>");
                    return;
                }
                UpdateAndSave(_choices with { GemImbue = _choices.GemImbue with { MinGemLevel = level } });
                await Reply(player, zh
                    ? $"[体验优化作弊版] 技能硬币最低技能石等级已设为 {level}。"
                    : $"[QoL Cheats] Minimum gem level for Skill Coins set to {level}.");
                return;

            case "stash":
            case "stashcopy":
                if (args.Length == 2 && TryParseOnOff(args[1], out bool stashOn))
                {
                    UpdateAndSave(_choices with { StashCopy = _choices.StashCopy with { Enabled = stashOn } });
                    await Reply(player, zh
                        ? $"[体验优化作弊版] 仓库取出不减已{(stashOn ? "开启" : "关闭")}。"
                        : $"[QoL Cheats] Stash Copy Withdraw {(stashOn ? "enabled" : "disabled")}.");
                    return;
                }
                if (_stashCopy is not null)
                    await _stashCopy.HandleCommand(player, args.Length > 1 ? args[1..] : []);
                return;

            default:
                await Reply(player, zh
                    ? "[体验优化作弊版] 指令：/qolcheats [status | imbue on|off | keepuncorrupted on|off | minlevel <1-21> | stash on|off] 或 /stashcopy"
                    : "[QoL Cheats] Commands: /qolcheats [status | imbue on|off | keepuncorrupted on|off | minlevel <1-21> | stash on|off] or /stashcopy");
                return;
        }
    }

    void UpdateAndSave(Choices next)
    {
        _choices = NormalizeChoices(next);
        _stashCopy?.RefreshParsedRules();
        _bridge?.BroadcastToInGamePlayers();
        try { _mod?.SaveSettings(_choices); }
        catch { }
    }

    async Task SendStatus(Player player, bool zh)
    {
        var g = _choices.GemImbue;
        var s = _choices.StashCopy;
        if (zh)
        {
            await Reply(player,
                $"[体验优化作弊版] 技能硬币重滚：{(g.Enabled ? "开" : "关")}（免腐化：{(g.KeepUncorrupted ? "开" : "关")}，等级≥{g.MinGemLevel}）| " +
                $"仓库取出不减：{(s.Enabled ? "开" : "关")}（标记：{(string.IsNullOrWhiteSpace(s.NameMarkers) ? "无" : s.NameMarkers)}）");
        }
        else
        {
            await Reply(player,
                $"[QoL Cheats] Skill Coins: {(g.Enabled ? "ON" : "OFF")} (keepUncorrupted={(g.KeepUncorrupted ? "ON" : "OFF")}, lvl>={g.MinGemLevel}) | " +
                $"Stash Copy: {(s.Enabled ? "ON" : "OFF")} (markers={(string.IsNullOrWhiteSpace(s.NameMarkers) ? "none" : s.NameMarkers)})");
        }
    }

    static bool TryParseOnOff(string raw, out bool value)
    {
        if (raw.Equals("on", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw == "1")
        {
            value = true;
            return true;
        }
        if (raw.Equals("off", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
            || raw == "0")
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }

    static Task Reply(Player player, string text) =>
        Program.PlayerOf(player).Tell(text);
}
