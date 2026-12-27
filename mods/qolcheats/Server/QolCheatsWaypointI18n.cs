using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed partial class QolCheatsMod
{
    sealed record SettingText(string EnLabel, string ZhLabel, string? EnDesc = null, string? ZhDesc = null);

    const string ManifestNameEn = "QoL Cheats";
    const string ManifestNameZh = "体验优化作弊版 (QoL Cheats)";
    const string ManifestDescEn = "QoL cheat pack: repeatable non-corrupting Skill Coin imbuing (command reroll for corrupted/lvl 21) and copy-on-withdraw stash tabs.";
    const string ManifestDescZh = "体验优化作弊合集：技能硬币免腐化无限重滚（已腐化/21级支持指令重滚）与指定仓库页取出不减。";

    static readonly JsonSerializerOptions WaypointWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly Dictionary<string, SettingText> SettingTexts = new(StringComparer.Ordinal)
    {
        ["language"] = new(
            "Language / 语言",
            "语言 / Language",
            "Display language for this mod.",
            "设置模组界面的显示语言。"),
        ["gemImbue"] = new(
            "Repeatable Skill Coins",
            "技能硬币重复刷新",
            "Let Coins of Power, Skill, and Knowledge repeatedly reroll imbued skill gems.",
            "允许力量/技能/知识硬币重复刷新主动技能石的灌注词条。"),
        ["gemImbue.enabled"] = new(
            "Enable repeatable imbuing",
            "开启重复刷新",
            "Right-click or Shift-click uncorrupted gems to reroll; for corrupted/lvl 21 gems, hold on cursor and run /qolcheats reroll.",
            "未腐化技能石可直接右键/按住 Shift 无限重滚；已腐化或 21 级技能石请拿起后输入 /qolcheats reroll。"),
        ["gemImbue.keepUncorrupted"] = new(
            "Keep gem uncorrupted",
            "灌注时不腐化技能石",
            "On by default so uncorrupted gems stay uncorrupted for direct right-click rerolling.",
            "默认开启，灌注未腐化技能石时不腐化，方便持续右键重滚。"),
        ["gemImbue.minGemLevel"] = new(
            "Minimum gem level",
            "最低技能石等级",
            "Lowest gem level allowed (default 20, includes level 21).",
            "允许使用技能硬币的最低宝石等级（默认 20，自动兼容 21 级）。"),
        ["stashCopy"] = new(
            "Stash Copy Withdraw",
            "仓库取出不减",
            "Keep originals when withdrawing from matched stash tabs (markers, folders, types, or /stashcopy).",
            "从指定仓库页取出物品时保留原件（支持页名标记、文件夹、类型或 /stashcopy）。"),
        ["stashCopy.enabled"] = new(
            "Enable Stash Copy Withdraw",
            "开启仓库取出不减",
            "Withdrawing from matched stash tabs creates a copy without removing the original.",
            "命中规则的仓库页取出物品时仅复制一份，原件不减少。"),
        ["stashCopy.nameMarkers"] = new(
            "Tab name markers",
            "页名标记",
            "Tabs whose name contains any marker (comma-separated). Leave empty to disable.",
            "页名包含任意标记即生效，多标记用逗号分隔，留空关闭。"),
        ["stashCopy.matchFolderMarker"] = new(
            "Match folder markers",
            "匹配文件夹标记",
            "Applies to all tabs inside a folder whose name contains a marker.",
            "文件夹名包含标记时，内部所有仓库页同步生效。"),
        ["stashCopy.infiniteTabTypes"] = new(
            "Always-keep tab types",
            "固定生效类型",
            "Selected tab types always copy on withdraw without a marker.",
            "勾选的仓库页类型无需加标记直接生效。"),
        ["stashCopy.bulkTakeMode"] = new(
            "Ctrl+Right-Click mode",
            "Ctrl+右键批量模式",
            "Caps how much Ctrl+Right-Click copies at once.",
            "控制 Ctrl+右键一次复制的上限，防止塞爆背包。"),
        ["stashCopy.bulkMaxStacks"] = new(
            "Max bulk stacks",
            "批量最大组数",
            "Stack cap used in Capped bulk mode.",
            "批量模式选“最多指定组数”时生效。"),
        ["stashCopy.excludeCraftingSlots"] = new(
            "Exclude crafting & anoint slots",
            "排除制造槽与涂油槽",
            "Withdraws normally from crafting/anoint slots so gear never gets stuck.",
            "制造槽与涂油槽正常取出，避免洗完装备卡在槽里。"),
        ["stashCopy.allowGuildStash"] = new(
            "Allow Guild Stash",
            "对公会仓库生效",
            "Personal stash only by default; merchant trade tabs are always excluded.",
            "默认仅个人仓库生效，异步商店仓永久排除。"),
    };

    static readonly Dictionary<string, Dictionary<string, (string En, string Zh)>> OptionTexts = new(StringComparer.Ordinal)
    {
        ["language"] = new(StringComparer.Ordinal)
        {
            ["auto"] = ("Follow Waypoint (Auto)", "跟随 Waypoint（自动）"),
            ["zh"] = ("简体中文（opcck汉化）", "简体中文（opcck汉化）"),
            ["en"] = ("English", "English（英文）"),
        },
        ["stashCopy.infiniteTabTypes"] = new(StringComparer.Ordinal)
        {
            ["normal"] = ("Normal Stash", "普通仓库页"),
            ["premium"] = ("Premium Stash", "高级仓库页"),
            ["quad"] = ("Quad Stash", "高级大仓库页"),
            ["currency"] = ("Currency Stash", "通货仓库页"),
            ["map"] = ("Map Stash", "地图仓库页"),
            ["fragment"] = ("Fragment Stash", "碎片仓库页"),
            ["divination"] = ("Divination Card Stash", "命运卡仓库页"),
            ["essence"] = ("Essence Stash", "精华仓库页"),
            ["delve"] = ("Delve Stash", "掘狱（化石）仓库页"),
            ["blight"] = ("Blight Stash", "枯疫（圣油）仓库页"),
            ["delirium"] = ("Delirium Stash", "谵妄仓库页"),
            ["ultimatum"] = ("Ultimatum Stash", "最后通牒仓库页"),
            ["unique"] = ("Unique Stash", "传奇仓库页"),
            ["flask"] = ("Flask Stash", "药剂仓库页"),
            ["gem"] = ("Gem Stash", "技能石仓库页"),
            ["breach"] = ("Breach Stash", "裂隙仓库页"),
        },
        ["stashCopy.bulkTakeMode"] = new(StringComparer.Ordinal)
        {
            ["oneStack"] = ("1 stack only", "仅复制 1 组"),
            ["capped"] = ("Cap at max stacks", "最多指定组数（推荐）"),
            ["fillInventory"] = ("Fill inventory", "填满当前背包"),
        },
    };

    readonly object _waypointWatchLock = new();
    FileSystemWatcher? _waypointWatcher;
    Timer? _waypointDebounce;
    string? _modFolder;

    static string? FindWaypointSettingsPath()
    {
        string local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Waypoint", "settings.json");
        if (File.Exists(local)) return local;

        string roaming = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Waypoint", "settings.json");
        return File.Exists(roaming) ? roaming : null;
    }

    static bool ResolveWaypointChinese()
    {
        try
        {
            string? path = FindWaypointSettingsPath();
            if (path is not null)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                var root = doc.RootElement;
                string? lang = null;
                if (root.TryGetProperty("Language", out var prop) && prop.ValueKind == JsonValueKind.String)
                    lang = prop.GetString();
                if (string.IsNullOrWhiteSpace(lang)
                    && root.TryGetProperty("ForBridge", out var bridge)
                    && bridge.ValueKind == JsonValueKind.Object
                    && bridge.TryGetProperty("Language", out var bProp)
                    && bProp.ValueKind == JsonValueKind.String)
                {
                    lang = bProp.GetString();
                }
                if (!string.IsNullOrWhiteSpace(lang))
                    return lang.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        if (CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (string env in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
        {
            string? val = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrWhiteSpace(val))
                return val.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        // Gateway builds with InvariantGlobalization=true; fall back to pure-managed Chinese game client checks.
        try
        {
            string? chaos = Program.Items?.ById("Metadata/Items/Currency/CurrencyRerollRare")?.Name;
            if (!string.IsNullOrEmpty(chaos) && chaos.Contains("混沌石", StringComparison.Ordinal))
                return true;
        }
        catch { }

        return DetectChineseStatDescriptions();
    }

    static bool DetectChineseStatDescriptions()
    {
        try
        {
            string statDesc = Path.Combine("Client", "Metadata", "StatDescriptions", "stat_descriptions.txt");
            if (!File.Exists(statDesc)) return false;
            using var stream = File.OpenRead(statDesc);
            byte[] raw = new byte[Math.Min(stream.Length, 32768)];
            int read = 0;
            while (read < raw.Length)
            {
                int n = stream.Read(raw, read, raw.Length - read);
                if (n <= 0) break;
                read += n;
            }
            string text = (read >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
                ? Encoding.Unicode.GetString(raw, 2, (read - 2) & ~1)
                : Encoding.UTF8.GetString(raw, 0, read);
            bool hasHan = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF))
                    return false;
                if (c >= 0x4E00 && c <= 0x9FFF)
                    hasHan = true;
            }
            return hasHan;
        }
        catch { return false; }
    }

    void StartWaypointLanguageWatch(string modFolder)
    {
        _modFolder = modFolder;
        string? settingsPath = FindWaypointSettingsPath();
        string? dir = settingsPath is null ? null : Path.GetDirectoryName(settingsPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        lock (_waypointWatchLock)
        {
            StopWaypointLanguageWatchUnlocked();
            try
            {
                var watcher = new FileSystemWatcher(dir, "settings.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.FileName,
                    EnableRaisingEvents = true,
                };
                FileSystemEventHandler onChanged = (_, _) => ScheduleWaypointSync();
                RenamedEventHandler onRenamed = (_, _) => ScheduleWaypointSync();
                watcher.Changed += onChanged;
                watcher.Created += onChanged;
                watcher.Renamed += onRenamed;
                _waypointWatcher = watcher;
            }
            catch { }
        }
    }

    void ScheduleWaypointSync()
    {
        lock (_waypointWatchLock)
        {
            if (_waypointWatcher is null) return;
            _waypointDebounce ??= new Timer(_ => OnWaypointSettingsChanged(), null, Timeout.Infinite, Timeout.Infinite);
            try { _waypointDebounce.Change(300, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }

    void OnWaypointSettingsChanged()
    {
        if (_disposed) return;
        bool nextAuto = ResolveWaypointChinese();
        if (nextAuto == _autoChinese) return;
        _autoChinese = nextAuto;
        if (_modFolder is not null && string.Equals(_choices.Language, "auto", StringComparison.OrdinalIgnoreCase))
            SyncWaypointFiles(_modFolder);
    }

    void StopWaypointLanguageWatch()
    {
        lock (_waypointWatchLock)
            StopWaypointLanguageWatchUnlocked();
    }

    void StopWaypointLanguageWatchUnlocked()
    {
        if (_waypointWatcher is not null)
        {
            _waypointWatcher.EnableRaisingEvents = false;
            _waypointWatcher.Dispose();
            _waypointWatcher = null;
        }
        if (_waypointDebounce is not null)
        {
            _waypointDebounce.Dispose();
            _waypointDebounce = null;
        }
    }

    void SyncWaypointFiles(string modFolder)
    {
        if (string.IsNullOrWhiteSpace(modFolder) || !Directory.Exists(modFolder)) return;
        bool zh = UseChinese;
        SyncManifestJson(Path.Combine(modFolder, "mod.json"), zh);
        SyncSettingsJson(Path.Combine(modFolder, "settings.json"), zh);
    }

    static void SyncManifestJson(string path, bool zh)
    {
        if (!File.Exists(path)) return;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
            if (root is null) return;
            bool changed = false;
            string wantName = zh ? ManifestNameZh : ManifestNameEn;
            if ((string?)root["name"] != wantName)
            {
                root["name"] = wantName;
                changed = true;
            }
            string wantDesc = zh ? ManifestDescZh : ManifestDescEn;
            if ((string?)root["description"] != wantDesc)
            {
                root["description"] = wantDesc;
                changed = true;
            }
            if (!changed) return;
            File.WriteAllText(path, root.ToJsonString(WaypointWriteOptions) + "\n", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    static void SyncSettingsJson(string path, bool zh)
    {
        if (!File.Exists(path)) return;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (root?["settings"] is not JsonObject settingsObj) return;
            if (!ApplySettingNodes(settingsObj, "", zh)) return;
            File.WriteAllText(path, root.ToJsonString(WaypointWriteOptions) + "\n", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    static bool ApplySettingNodes(JsonObject container, string prefix, bool zh)
    {
        bool changed = false;
        foreach (var kv in container)
        {
            if (kv.Value is not JsonObject node) continue;
            string key = string.IsNullOrEmpty(prefix) ? kv.Key : $"{prefix}.{kv.Key}";
            if (SettingTexts.TryGetValue(key, out var text))
            {
                string wantLabel = zh ? text.ZhLabel : text.EnLabel;
                if ((string?)node["label"] != wantLabel)
                {
                    node["label"] = wantLabel;
                    changed = true;
                }
                if (text.EnDesc is not null && text.ZhDesc is not null)
                {
                    string wantDesc = zh ? text.ZhDesc : text.EnDesc;
                    if ((string?)node["description"] != wantDesc)
                    {
                        node["description"] = wantDesc;
                        changed = true;
                    }
                }
            }
            if (OptionTexts.TryGetValue(key, out var opts) && node["options"] is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    if (item is not JsonObject optObj || (string?)optObj["value"] is not { } val) continue;
                    if (!opts.TryGetValue(val, out var pair)) continue;
                    string wantOpt = zh ? pair.Zh : pair.En;
                    if ((string?)optObj["label"] != wantOpt)
                    {
                        optObj["label"] = wantOpt;
                        changed = true;
                    }
                }
            }
            if (node["settings"] is JsonObject child)
                changed |= ApplySettingNodes(child, key, zh);
        }
        return changed;
    }
}
