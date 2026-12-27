using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed partial class StashCopyMod
{
    sealed record SettingText(string EnLabel, string ZhLabel, string? EnDesc = null, string? ZhDesc = null);

    const string ManifestNameEn = "Stash Copy Withdraw";
    const string ManifestNameZh = "仓库取出不减 (Stash Copy Withdraw)";
    const string ManifestDescEn = "Keep original items when withdrawing from selected stash tabs—copies items instead of removing them, matched by tab name marker, folder marker, tab type, or /stashcopy commands across all stash types.";
    const string ManifestDescZh = "按仓库页名标记、文件夹标记、仓库页类型或 /stashcopy 指令指定任意仓库页为“取出不减少”模式，取出物品时复制原件而非扣除，覆盖全类型仓库页与堆叠/拆分/快捷取出。";

    static readonly JsonSerializerOptions WaypointWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly Dictionary<string, SettingText> SettingTexts = new(StringComparer.Ordinal)
    {
        ["enabled"] = new(
            "Enable Stash Copy Withdraw",
            "开启仓库取出不减",
            "When enabled, withdrawing items from matched stash tabs creates a copy in your cursor or inventory without removing the original.",
            "开启后，从命中规则的仓库页取出物品时仅复制一份给鼠标或背包，仓库原件保持不变。"),
        ["language"] = new(
            "Language / 语言",
            "Language / 语言",
            "Display language for mod title, Waypoint settings, and /stashcopy chat replies. Auto follows Waypoint's Language setting.",
            "设置模组名称、Waypoint 设置面板与 /stashcopy 聊天指令的显示语言；自动模式默认跟随 Waypoint 语言设置。"),
        ["matching"] = new(
            "Tab Matching Rules",
            "仓库页匹配规则",
            "Any matching rule enables copy-on-withdraw for that tab (including Map, Unique, and Breach child pages). You can also toggle individual tabs in-game with /stashcopy.",
            "任意一条规则命中即对该仓库页（含地图/传奇/裂隙隐藏子页）启用取出不减；游戏内也可用 /stashcopy 指令单独开关任意页。"),
        ["matching.nameMarkers"] = new(
            "Tab name markers",
            "仓库页名称标记",
            "Any tab whose name contains one of these markers (case-insensitive) keeps originals on withdraw. Separate multiple markers with commas (e.g. *, ∞). Leave empty to disable name matching.",
            "仓库页名称包含任意标记即启用取出不减（不区分大小写），多个标记可用逗号分隔（例如 *, ∞）；留空则关闭名称标记匹配。"),
        ["matching.matchFolderMarker"] = new(
            "Match parent folder markers",
            "同步匹配文件夹名称标记",
            "When a tab sits inside a stash folder whose name contains a marker, all tabs in that folder keep originals on withdraw (handy for non-renameable starter normal tabs).",
            "当仓库页所在的文件夹名称包含上述标记时，文件夹内所有仓库页自动启用取出不减（适合无法直接改名的初始普通页 1/2/3/4）。"),
        ["matching.infiniteTabTypes"] = new(
            "Always-keep tab types",
            "按固定仓库页类型启用",
            "Optional: selected tab types always keep originals on withdraw without needing a name marker (empty by default).",
            "可选：勾选的仓库页类型无需加标记即自动启用取出不减（默认全不选，仅按页名标记、文件夹标记或 /stashcopy 指令生效）。"),
        ["behavior"] = new(
            "Withdrawal & Safety",
            "取出行为与安全保护",
            "Controls bulk-take caps, crafting-slot safety, and guild stash eligibility.",
            "控制批量取出上限、制造槽防卡保护与公会仓库权限。"),
        ["behavior.bulkTakeMode"] = new(
            "Ctrl + Right-Click bulk mode",
            "Ctrl + 右键批量取出模式",
            "Prevents infinite loops or accidentally flooding your entire inventory on Ctrl + Right-Click.",
            "防止在取出不减页按 Ctrl + 右键时陷入死循环或一次塞爆整个背包。"),
        ["behavior.bulkMaxStacks"] = new(
            "Max stacks per Ctrl + Right-Click",
            "Ctrl + 右键最大复制组数",
            "Used when bulk mode is set to Capped (never exceeds the source slot's current stack size).",
            "仅在批量取出模式设为“最多复制指定组数”时生效（实际数量不会超过该格当前原堆叠数）。"),
        ["behavior.excludeCraftingSlots"] = new(
            "Exclude crafting & anoint slots",
            "排除制造槽与涂油槽（防卡装备）",
            "Recommended: crafting slots (Currency/Essence/Blight) and Blight anoint input slots withdraw normally so finished gear never gets stuck. Bottom currency overflow slots still copy on withdraw.",
            "推荐开启：通货/精华页中间制造槽与枯疫页涂油装备槽/输入槽仍走正常取出，避免洗完装备卡在槽内无法移出（通货页底部 14 个自由通货格不受影响）。"),
        ["behavior.allowGuildStash"] = new(
            "Allow Guild Stash tabs",
            "允许对公会仓库生效",
            "Off by default (personal stash only). When enabled, also applies to Guild Stash tabs when you have guild stash permissions. Merchant trade tabs are never affected.",
            "默认仅对个人仓库生效；开启后对具备管理权限的公会仓库页也生效（异步交易商店仓库永久禁止）。"),
    };

    static readonly Dictionary<string, Dictionary<string, (string En, string Zh)>> OptionTexts = new(StringComparer.Ordinal)
    {
        ["language"] = new(StringComparer.Ordinal)
        {
            ["auto"] = ("Follow Waypoint (Auto)", "跟随 Waypoint（自动）"),
            ["zh"] = ("简体中文（opcck汉化）", "简体中文（opcck汉化）"),
            ["en"] = ("English", "English（英文）"),
        },
        ["matching.infiniteTabTypes"] = new(StringComparer.Ordinal)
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
        ["behavior.bulkTakeMode"] = new(StringComparer.Ordinal)
        {
            ["oneStack"] = ("Copy 1 stack only", "仅复制 1 组（最防手滑）"),
            ["capped"] = ("Cap at max stacks below (Recommended)", "最多复制下方指定组数（推荐）"),
            ["fillInventory"] = ("Fill available inventory space", "尽量填满当前背包"),
        },
    };

    readonly Lock _waypointWatchLock = new();
    FileSystemWatcher? _waypointWatcher;
    Timer? _waypointDebounce;
    string? _modFolder;

    static string? FindWaypointSettingsPath()
    {
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localApp))
        {
            string p = Path.Combine(localApp, "Waypoint", "settings.json");
            if (File.Exists(p)) return p;
        }
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            string p = Path.Combine(appData, "Waypoint", "settings.json");
            if (File.Exists(p)) return p;
        }
        return !string.IsNullOrWhiteSpace(localApp)
            ? Path.Combine(localApp, "Waypoint", "settings.json")
            : null;
    }

    static bool ResolveWaypointChinese()
    {
        try
        {
            string? path = FindWaypointSettingsPath();
            if (path is not null && File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                string? lang = null;
                if (doc.RootElement.TryGetProperty("Language", out var prop) && prop.ValueKind == JsonValueKind.String)
                    lang = prop.GetString();
                if (string.IsNullOrWhiteSpace(lang)
                    && doc.RootElement.TryGetProperty("ForBridge", out var bridge)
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

        // Gateway builds with InvariantGlobalization=true, so CultureInfo.CurrentUICulture.Name is empty when
        // Waypoint's Language is "" (follow OS). Fall back to pure-managed Chinese game client detection.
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
