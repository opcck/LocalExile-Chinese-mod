using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed partial class UniqueTrackerMod
{
    sealed record SettingText(string EnLabel, string ZhLabel, string? EnDesc = null, string? ZhDesc = null);

    const string ManifestNameEn = "Unique Collection Tracker";
    const string ManifestNameZh = "传奇收集追踪 (Unique Collection Tracker)";
    const string ManifestDescEn = "Highlights dropped unique items missing from your Unique Stash Tab with configurable ground beams, minimap icons, and chat alerts.";
    const string ManifestDescZh = "高亮掉落的未拥有传奇装备，支持自定义地面光柱、小地图图标与聊天框播报。";

    static readonly Dictionary<string, (string En, string Zh)> RecommendedReasons = new(StringComparer.Ordinal)
    {
        ["dropfilter"] = (
            "Pairs with Server Drop Filter to suppress already-owned duplicate unique drops on the server.",
            "联动在服务端直接过滤已拥有的重复传奇装备，只保留未拥有传奇掉落。"),
    };

    static readonly JsonSerializerOptions WaypointWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly Dictionary<string, SettingText> SettingTexts = new(StringComparer.Ordinal)
    {
        ["language"] = new(
            "Language / 语言",
            "Language / 语言",
            "Display language for mod title, Waypoint settings, chat alerts, and /uniques commands. Auto follows Waypoint's Language setting.",
            "设置模组名称、Waypoint 设置面板、聊天播报与 /uniques 指令的显示语言；自动模式默认跟随 Waypoint 语言设置。"),
        ["beam"] = new(
            "Beam Effect",
            "地面光柱",
            "Show a persistent ground beam on unowned unique drops until picked up (no loot filter changes needed).",
            "在未拥有传奇装备的掉落位置显示常驻光柱，拾取后自动熄灭（无需修改过滤器）。"),
        ["beam.enabled"] = new("Enable beam", "开启光柱"),
        ["beam.color"] = new("Beam color", "光柱颜色"),
        ["minimapIcon"] = new(
            "Minimap Icon",
            "小地图图标",
            "Show a minimap and overlay map icon on unowned unique drops until picked up.",
            "在小地图与大地图上为未拥有传奇显示专属图标，拾取后自动消失。"),
        ["minimapIcon.enabled"] = new("Enable minimap icon", "开启小地图图标"),
        ["minimapIcon.color"] = new("Icon color", "图标颜色"),
        ["minimapIcon.shape"] = new("Icon shape", "图标形状"),
        ["minimapIcon.size"] = new("Icon size", "图标大小"),
        ["chat"] = new(
            "Chat Alert",
            "聊天框播报",
            "Send a chat message whenever an unowned unique drops.",
            "当未拥有的传奇掉落时在聊天栏发送提醒。"),
        ["chat.enabled"] = new("Enable chat alert", "开启聊天播报"),
        ["chat.revealName"] = new(
            "Reveal unique name",
            "显示传奇名称",
            "Show the unique item's name even while unidentified. Turn off to only show its base type.",
            "即使装备未鉴定也直接显示传奇名称；关闭则仅显示基底名。"),
        ["collection"] = new(
            "Ownership Scope",
            "拥有判定范围",
            "Control where the mod checks whether you already own a dropped unique item.",
            "设置检查“是否已拥有”的仓库与背包范围。"),
        ["collection.checkAllStashTabs"] = new(
            "Check all stash tabs",
            "检查全部仓库页",
            "Off (default): only checks your Unique Stash Tab(s). On: checks every visible stash tab in the league.",
            "关闭（默认）：仅检查传奇仓库页；开启：检查当前联盟全部仓库页。"),
        ["collection.checkInventory"] = new(
            "Include character inventory",
            "包含当前角色背包",
            "When enabled, uniques currently carried in your inventory (not yet stashed) are also counted as owned.",
            "开启后，当前背包中已捡起但尚未存仓的同名传奇也会视作已拥有，不再重复提醒。"),
        ["uniqueStash"] = new(
            "Unique Stash Enhancements",
            "传奇仓库增强",
            "Optional convenience features for your Unique Stash Tab (off by default). You can also run /uniques maxroll at any time to max-roll all uniques currently in your Unique Stash Tab.",
            "传奇仓库页专属便利功能（默认关闭）。也可随时使用 /uniques maxroll 将传奇仓库内已有装备一键满 Roll。"),
        ["uniqueStash.infiniteWithdraw"] = new(
            "Infinite withdraw (copy on take)",
            "取出不减原件（复制取出）",
            "When enabled, left-clicking or Ctrl+clicking an item out of your Unique Stash Tab creates a copy in your cursor/inventory without removing the original.",
            "开启后，从传奇仓库页左键拿起或 Ctrl+左键取出装备时不会减少仓库原件，相当于取出一份复制品；需要真正移除原件时关闭即可。"),
        ["uniqueStash.autoMaxRollOnDeposit"] = new(
            "Auto-identify & max-roll on deposit",
            "存入自动鉴定并满 Roll",
            "When enabled, uniques placed into your Unique Stash Tab are automatically identified and max-rolled (including corrupted uniques, preserving selector stats like Timeless Jewel seeds and rolling lower-is-better stats to their minimum).",
            "开启后，存入传奇仓库页的传奇装备会自动鉴定并将词缀与护甲基底防御拉至最优满 Roll（含已腐化传奇，并自动保留永恒珠宝种子等选型词缀与负面最低值）。"),
    };

    static readonly Dictionary<string, (string En, string Zh)> ColorOptions = new(StringComparer.Ordinal)
    {
        ["Cyan"] = ("Cyan", "青色"),
        ["Red"] = ("Red", "红色"),
        ["Green"] = ("Green", "绿色"),
        ["Blue"] = ("Blue", "蓝色"),
        ["White"] = ("White", "白色"),
        ["Brown"] = ("Brown", "棕色"),
        ["Yellow"] = ("Yellow", "黄色"),
        ["Grey"] = ("Grey", "灰色"),
        ["Orange"] = ("Orange", "橙色"),
        ["Pink"] = ("Pink", "粉色"),
        ["Purple"] = ("Purple", "紫色"),
    };

    static readonly Dictionary<string, Dictionary<string, (string En, string Zh)>> OptionTexts = new(StringComparer.Ordinal)
    {
        ["language"] = new(StringComparer.Ordinal)
        {
            ["auto"] = ("Follow Waypoint (Auto)", "跟随 Waypoint（自动）"),
            ["zh"] = ("简体中文（opcck汉化）", "简体中文（opcck汉化）"),
            ["en"] = ("English", "English（英文）"),
        },
        ["beam.color"] = ColorOptions,
        ["minimapIcon.color"] = ColorOptions,
        ["minimapIcon.shape"] = new(StringComparer.Ordinal)
        {
            ["Star"] = ("Star", "星星"),
            ["Circle"] = ("Circle", "圆形"),
            ["Diamond"] = ("Diamond", "菱形"),
            ["Hexagon"] = ("Hexagon", "六边形"),
            ["Square"] = ("Square", "正方形"),
            ["Triangle"] = ("Triangle", "三角形"),
            ["Cross"] = ("Cross", "十字"),
            ["Moon"] = ("Moon", "月亮"),
            ["Raindrop"] = ("Raindrop", "水滴"),
            ["Kite"] = ("Kite", "菱盾"),
            ["Pentagon"] = ("Pentagon", "五边形"),
            ["UpsideDownHouse"] = ("UpsideDownHouse", "倒屋"),
        },
        ["minimapIcon.size"] = new(StringComparer.Ordinal)
        {
            ["Large"] = ("Large", "大"),
            ["Medium"] = ("Medium", "中"),
            ["Small"] = ("Small", "小"),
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

    /// <summary>Matches Waypoint's own language rule: explicit <c>Language</c> in Waypoint's
    /// <c>settings.json</c> wins; empty or missing falls back to OS UI culture.</summary>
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
