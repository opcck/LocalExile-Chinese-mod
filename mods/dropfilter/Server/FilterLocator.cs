namespace DropFilter;

/// <summary>
/// Locates the active Path of Exile <c>.filter</c> file from <c>production_Config.ini</c> (LocalExile isolated config
/// first, then stock Path of Exile config) or manual mod settings, and optionally watches for changes with debounced
/// hot-reload notifications.
/// </summary>
internal sealed class FilterLocator : IDisposable
{
    internal sealed record Resolution(
        string? FilterPath,
        string? ConfigPath,
        string? ConfiguredName,
        string Source,
        string? Warning);

    const int DebounceMs = 500;

    readonly Lock _lock = new();
    readonly List<FileSystemWatcher> _watchers = [];
    Timer? _debounce;
    Action? _onChanged;
    bool _disposed;

    public static string DefaultPoeDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile");

    public static string ResolveFilterFolder(string? folderOverride)
    {
        if (!string.IsNullOrWhiteSpace(folderOverride))
            return Environment.ExpandEnvironmentVariables(folderOverride.Trim());
        return DefaultPoeDirectory;
    }

    public static Resolution Resolve(bool autoDetectFromConfig, string? folderOverride, string? manualFilterFile)
    {
        string poeDir = DefaultPoeDirectory;
        string filterDir = ResolveFilterFolder(folderOverride);
        string? configPath = FindConfigIni(poeDir);
        string? configuredName = configPath is not null ? ReadItemFilterSetting(configPath) : null;

        if (autoDetectFromConfig && !string.IsNullOrWhiteSpace(configuredName))
        {
            string? resolved = ResolveCandidatePath(filterDir, configuredName);
            if (resolved is not null)
                return new(resolved, configPath, configuredName, "config", null);

            // Fall back to manual filter file if configured filter is missing.
            if (!string.IsNullOrWhiteSpace(manualFilterFile))
            {
                string? manual = ResolveCandidatePath(filterDir, manualFilterFile);
                if (manual is not null)
                    return new(manual, configPath, configuredName, "manual-fallback",
                        $"Configured filter '{configuredName}' was not found in '{filterDir}'; using manual filter.");
            }

            return new(null, configPath, configuredName, "config-missing",
                $"Configured filter '{configuredName}' from '{configPath}' was not found in '{filterDir}'.");
        }

        if (!string.IsNullOrWhiteSpace(manualFilterFile))
        {
            string? manual = ResolveCandidatePath(filterDir, manualFilterFile);
            if (manual is not null)
                return new(manual, configPath, configuredName, "manual", null);

            return new(null, configPath, configuredName, "manual-missing",
                $"Manual filter '{manualFilterFile}' was not found in '{filterDir}'.");
        }

        return new(null, configPath, configuredName, "none",
            configPath is null
                ? $"Could not find production_Config.ini under '{poeDir}' and no manual filterFile is configured."
                : $"No item_filter= entry is set in '{configPath}' and no manual filterFile is configured.");
    }

    public void Watch(bool enabled, string? folderOverride, string? activeFilterPath, string? configPath, Action onChanged)
    {
        lock (_lock)
        {
            ClearWatchersLocked();
            _onChanged = onChanged;
            if (_disposed || !enabled) return;

            var watchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Watch production_Config.ini directory (LocalExile\ and stock PoE\) for filter switches in game Options.
            string poeDir = DefaultPoeDirectory;
            string localExileDir = Path.Combine(poeDir, "LocalExile");
            TryAddWatcherLocked(localExileDir, "production_Config.ini", watchedDirs);
            TryAddWatcherLocked(poeDir, "production_Config.ini", watchedDirs);
            if (!string.IsNullOrWhiteSpace(configPath))
            {
                string? cfgDir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrWhiteSpace(cfgDir))
                    TryAddWatcherLocked(cfgDir, Path.GetFileName(configPath), watchedDirs);
            }

            // Watch filter directory for edits or newly applied filters.
            string filterDir = ResolveFilterFolder(folderOverride);
            TryAddWatcherLocked(filterDir, "*.filter", watchedDirs);
            if (!string.IsNullOrWhiteSpace(activeFilterPath))
            {
                string? activeDir = Path.GetDirectoryName(activeFilterPath);
                if (!string.IsNullOrWhiteSpace(activeDir))
                    TryAddWatcherLocked(activeDir, "*.filter", watchedDirs);
            }
        }
    }

    void TryAddWatcherLocked(string directory, string pattern, HashSet<string> dedup)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        string key = $"{directory}|{pattern}";
        if (!dedup.Add(key)) return;
        try
        {
            var watcher = new FileSystemWatcher(directory, pattern)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            watcher.Changed += OnFsEvent;
            watcher.Created += OnFsEvent;
            watcher.Renamed += OnFsRenamed;
            _watchers.Add(watcher);
        }
        catch
        {
            // Ignore unreadable directories; manual /dropfilter reload remains available.
        }
    }

    void OnFsEvent(object sender, FileSystemEventArgs e) => ScheduleReload();
    void OnFsRenamed(object sender, RenamedEventArgs e) => ScheduleReload();

    void ScheduleReload()
    {
        lock (_lock)
        {
            if (_disposed || _onChanged is null) return;
            if (_debounce is null)
                _debounce = new Timer(OnDebounceElapsed, null, DebounceMs, Timeout.Infinite);
            else
                _debounce.Change(DebounceMs, Timeout.Infinite);
        }
    }

    void OnDebounceElapsed(object? _)
    {
        Action? callback;
        lock (_lock)
        {
            if (_disposed) return;
            callback = _onChanged;
        }
        try { callback?.Invoke(); }
        catch { }
    }

    void ClearWatchersLocked()
    {
        _debounce?.Dispose();
        _debounce = null;
        for (int i = 0; i < _watchers.Count; i++)
        {
            var w = _watchers[i];
            try
            {
                w.EnableRaisingEvents = false;
                w.Changed -= OnFsEvent;
                w.Created -= OnFsEvent;
                w.Renamed -= OnFsRenamed;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _onChanged = null;
            ClearWatchersLocked();
        }
    }

    static string? FindConfigIni(string poeDir)
    {
        string localExileIni = Path.Combine(poeDir, "LocalExile", "production_Config.ini");
        if (File.Exists(localExileIni)) return localExileIni;
        string stockIni = Path.Combine(poeDir, "production_Config.ini");
        if (File.Exists(stockIni)) return stockIni;
        return null;
    }

    internal static string? ReadItemFilterSetting(string configPath)
    {
        try
        {
            using var stream = new FileStream(configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var span = line.AsSpan().Trim();
                if (span.IsEmpty || span[0] == ';' || span[0] == '#' || span[0] == '[') continue;
                int eq = span.IndexOf('=');
                if (eq <= 0) continue;
                var key = span[..eq].Trim();
                if (!key.Equals("item_filter", StringComparison.OrdinalIgnoreCase)) continue;
                string value = span[(eq + 1)..].Trim().Trim('"').ToString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
        catch { }
        return null;
    }

    static string? ResolveCandidatePath(string baseFolder, string rawName)
    {
        string cleaned = Environment.ExpandEnvironmentVariables(rawName.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(cleaned)) return null;

        if (Path.IsPathRooted(cleaned))
        {
            if (cleaned.EndsWith(".filter", StringComparison.OrdinalIgnoreCase) && File.Exists(cleaned))
                return Path.GetFullPath(cleaned);
            string withExt = cleaned + ".filter";
            if (File.Exists(withExt))
                return Path.GetFullPath(withExt);
            return null;
        }

        // Reject path traversal outside the configured filter directory.
        if (cleaned.Contains("..", StringComparison.Ordinal)) return null;
        string fullBase = Path.GetFullPath(baseFolder);
        if (!fullBase.EndsWith(Path.DirectorySeparatorChar))
            fullBase += Path.DirectorySeparatorChar;

        string candidate1 = Path.GetFullPath(Path.Combine(baseFolder, cleaned));
        if (candidate1.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate1))
            return candidate1;

        if (!cleaned.EndsWith(".filter", StringComparison.OrdinalIgnoreCase))
        {
            string candidate2 = Path.GetFullPath(Path.Combine(baseFolder, cleaned + ".filter"));
            if (candidate2.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate2))
                return candidate2;
        }

        return null;
    }
}
