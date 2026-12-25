using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed partial class DropFilterMod
{
    sealed record SettingText(string EnLabel, string ZhLabel, string? EnDesc = null, string? ZhDesc = null);

    const string ManifestNameEn = "Server Drop Filter";
    const string ManifestNameZh = "服务端掉落过滤 (Server Drop Filter)";
    const string ManifestDescEn = "Evaluates your active client .filter file on the server before drops are created, suppressing hidden items to eliminate client lag and server ground-item overhead.";
    const string ManifestDescZh = "在掉落写入地面与发包前按客户端 .filter 规则过滤，直接拦截隐藏物品以大幅减轻卡顿与服务端负担。";

    static readonly Dictionary<string, (string En, string Zh)> RecommendedReasons = new(StringComparer.Ordinal)
    {
        ["uniquetracker"] = (
            "Pairs with Unique Collection Tracker to suppress already-owned unique drops while keeping unowned uniques highlighted.",
            "联动拦截已拥有的传奇装备，并强制放行未拥有传奇由图鉴模组高亮提示。"),
    };

    static readonly JsonSerializerOptions WaypointWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly Dictionary<string, SettingText> SettingTexts = new(StringComparer.Ordinal)
    {
        ["enabled"] = new(
            "Enable drop suppression",
            "开启掉落过滤拦截",
            "When enabled, drops matching a Hide rule in your active .filter file are suppressed before being added to the ground or sent to the client.",
            "开启后，命中当前 .filter 过滤器 Hide 规则的掉落物将在写入地面与发包前直接拦截丢弃，大幅降低客户端与服务端负载。"),
        ["dryRun"] = new(
            "Dry-run mode (stats only)",
            "演习模式（仅统计不拦截）",
            "Evaluate every drop against the filter and count what would be hidden without actually suppressing any items. Useful when testing a new filter.",
            "照常评估每件掉落并统计拦截率，但不会真正拦截任何物品；首次使用或更换新过滤器时建议先开启验证。"),
        ["language"] = new(
            "Language / 语言",
            "Language / 语言",
            "Display language for mod title, Waypoint settings, and /dropfilter chat replies. Auto follows Waypoint's Language setting.",
            "设置模组名称、Waypoint 设置面板与 /dropfilter 聊天指令的显示语言；自动模式默认跟随 Waypoint 语言设置。"),
        ["filter"] = new(
            "Filter Source",
            "过滤器来源",
            "Locate and track the Path of Exile .filter file to evaluate.",
            "设置要读取与追踪的流放之路 .filter 过滤器文件。"),
        ["filter.autoDetectFromConfig"] = new(
            "Auto-detect active filter",
            "自动读取游戏当前过滤器",
            "Read item_filter= from Documents\\My Games\\Path of Exile\\LocalExile\\production_Config.ini (falling back to Path of Exile\\production_Config.ini).",
            "自动从 LocalExile\\production_Config.ini 的 item_filter 键读取你在游戏内当前选用的过滤器。"),
        ["filter.filterFolder"] = new(
            "Filter folder override",
            "过滤器目录覆盖（留空用默认）",
            "Leave empty for Documents\\My Games\\Path of Exile. Set a custom path only if your .filter files live elsewhere.",
            "留空时默认读取 Documents\\My Games\\Path of Exile；仅当过滤器存放在自定义目录时填写。"),
        ["filter.filterFile"] = new(
            "Manual filter file",
            "手动指定过滤器文件名",
            "Used when auto-detect is off, or as a fallback if no item_filter= entry is configured (e.g. NeverSink.filter).",
            "当关闭自动读取或配置文件中未设置过滤器时使用（可填文件名或完整路径）。"),
        ["filter.autoReload"] = new(
            "Auto-reload on change",
            "自动热重载",
            "Watch production_Config.ini and the active .filter file and recompile automatically when you switch or edit your filter in-game.",
            "自动监听配置与过滤器文件变动，游戏内切换或编辑过滤器后无需重启即自动同步。"),
        ["safety"] = new(
            "Safety Protections",
            "安全防误吞开关",
            "Quest items, Voidstones, Gold, and player-dropped items are always allowed. Optional extra safeguards below can be toggled freely.",
            "任务物品、虚空石、金币及玩家手动丢弃的物品无论设置如何都强制放行；下方为可选的额外保护开关。"),
        ["safety.neverHideUniques"] = new(
            "Never hide Unique items",
            "永不拦截传奇装备",
            "Always allow Unique items to drop even if a strict filter hides low-value uniques (useful with Unique Collection Tracker).",
            "即使严格过滤器隐藏低价传奇，也强制允许传奇装备掉落（搭配传奇图鉴收集非常实用）。"),
        ["safety.ownedUniques"] = new(
            "Owned Uniques (Unique Collection Tracker)",
            "已拥有传奇联动拦截（需 Unique Collection Tracker）",
            "Pairs with Unique Collection Tracker: unowned uniques are always allowed and highlighted, while already-owned uniques can be suppressed by filter Hide rules or suppressed altogether (uses the tracker's ownership scope).",
            "与 Unique Collection Tracker 联动：未拥有传奇始终放行并高亮；已拥有传奇可选择按过滤器隐藏或全部阻止掉落（复用图鉴模组的拥有判定范围）。"),
        ["safety.neverHideCurrency"] = new(
            "Never hide Stackable Currency",
            "永不拦截堆叠通货",
            "Always allow Stackable Currency drops regardless of filter Hide rules. Leave off to let your filter suppress low-tier scrolls and shards.",
            "开启后所有堆叠通货均不被拦截；保持关闭以按过滤器规则隐藏低级卷轴与碎片。"),
        ["safety.neverHideSynthesisedOrFractured"] = new(
            "Never hide Synthesised or Fractured",
            "永不拦截忆境或破裂物品",
            "Always allow items carrying Synthesised or Fractured modifiers to drop.",
            "强制放行带有忆境（Synthesised）或破裂（Fractured）标记的掉落物。"),
        ["safety.neverHideSixLinks"] = new(
            "Never hide 6-linked items",
            "永不拦截六连装备",
            "Always allow any item with 6 linked sockets to drop.",
            "强制放行任何 6 连装备。"),
    };

    static readonly Dictionary<string, Dictionary<string, (string En, string Zh)>> OptionTexts = new(StringComparer.Ordinal)
    {
        ["language"] = new(StringComparer.Ordinal)
        {
            ["auto"] = ("Follow Waypoint (Auto)", "跟随 Waypoint（自动）"),
            ["zh"] = ("简体中文（opcck汉化）", "简体中文（opcck汉化）"),
            ["en"] = ("English", "English（英文）"),
        },
        ["safety.ownedUniques"] = new(StringComparer.Ordinal)
        {
            ["off"] = ("Off", "关闭（不联动）"),
            ["hiddenOnly"] = ("Suppress owned uniques hidden by filter (Recommended)", "仅拦截过滤器隐藏的已拥有传奇（推荐）"),
            ["allOwned"] = ("Suppress all owned uniques (ignore filter)", "拦截全部已拥有传奇（无视过滤器）"),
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
        // Waypoint's Language is "" (follow OS). Fall back to detecting a Chinese game client cleanly.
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
            if (root["recommended"] is JsonArray recs)
            {
                foreach (var entry in recs)
                {
                    if (entry is not JsonObject recObj || (string?)recObj["id"] is not { } recId) continue;
                    if (!RecommendedReasons.TryGetValue(recId, out var pair)) continue;
                    string wantReason = zh ? pair.Zh : pair.En;
                    if ((string?)recObj["reason"] != wantReason)
                    {
                        recObj["reason"] = wantReason;
                        changed = true;
                    }
                }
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
