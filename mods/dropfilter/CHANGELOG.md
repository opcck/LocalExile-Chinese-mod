# Changelog

All notable changes to **Server Drop Filter（服务端掉落过滤）** are documented in this file.

## [1.1.1] - 2026-12-30

- **兼容性更新**：新增 LocalExile `0.10.0-beta` 客户端版本适配标识并完成编译兼容性验证。

---

- **Compatibility**: Added `0.10.0-beta` to `compatibleClientVersions` and verified build compatibility.

## [1.1.0] - 2026-12-25

- **新增 Unique Collection Tracker 联动过滤**：在「安全防误吞开关」下新增 **已拥有传奇联动拦截**（3 档可选，默认关闭）：
  - `关闭（不联动）`：保持原版行为。
  - `仅拦截过滤器隐藏的已拥有传奇（推荐）`：未拥有传奇始终强制放行并由图鉴高亮；已拥有传奇交由 `.filter` 规则决定（高价 `Show` 照常掉落，低价 `Hide` 直接拦截）。
  - `拦截全部已拥有传奇（无视过滤器）`：图鉴中已拥有的传奇全部阻止掉落，只保留未拥有传奇。
- **多人同图保护与状态统计**：仅当同图所有在线玩家均已拥有该传奇时才拦截；`/dropfilter status` 新增图鉴联动状态与已拦截次数统计。
- **Waypoint 双向推荐**：在 `mod.json` 中添加 `uniquetracker` 推荐关联，在 Waypoint「兼容性 → 可选与推荐」中可直接查看联动状态。

---

- **Unique Collection Tracker integration**: Added a 3-mode **Owned Uniques** option under Safety Protections (default `off`):
  - `off`: No tracker integration.
  - `hiddenOnly` (Recommended): Always allows unowned uniques for highlighting; delegates already-owned uniques to your `.filter` `Show`/`Hide` rules.
  - `allOwned`: Suppresses all already-owned unique drops regardless of filter rules.
- **Co-op safety & status reporting**: Only suppresses when all live players in the instance own the unique; `/dropfilter status` displays tracker linkage state and owned-unique suppression count.
- **Waypoint recommendations**: Added `recommended` metadata linking `uniquetracker` in Waypoint's Compatibility tab.

## [1.0.1] - 2026-12-23

- **自动跟随 Waypoint 语言**：默认 `auto` 选项读取 Waypoint 设置的语言（兼容 Gateway `InvariantGlobalization` 兜底），启动或运行中切换语言时自动同步本机 `mod.json` 与 `settings.json`，同时保留手动切换中文/英文。
- **双语默认清单**：仓库默认名称与概览说明改为中文在前、英文在后，方便中文玩家在 Waypoint Browse 列表中识别。

---

- **Follow Waypoint language**: Default `auto` mode reads Waypoint's configured language (with `InvariantGlobalization`-safe fallback) and idempotently syncs local `mod.json` and `settings.json`, while keeping manual English/Chinese overrides.
- **Bilingual default manifest**: Updated repository title and description to Chinese-first bilingual text for Waypoint Browse clarity.

## [1.0.0] - 2026-12-23

- 首次发布至 `opcck/LocalExile-Chinese-mod`（适配 LocalExile `0.8.0-beta` / `0.9.0-beta` / `0.9.1-beta`）。
- 在怪物与宝箱掉落写入地面和发包前按客户端 `.filter` 规则进行零分配评估，直接拦截命中 `Hide` 的掉落物；支持自动追踪 `production_Config.ini`、热重载、双语过滤器还原、防误吞安全保护及 `/dropfilter` 演习与测试指令。

---

- Initial release in `opcck/LocalExile-Chinese-mod` (compatible with LocalExile `0.8.0-beta`, `0.9.0-beta`, and `0.9.1-beta`).
- Zero-allocation server-side `.filter` evaluation before drops spawn, auto-detection & live reload of active filter, bilingual base-name extraction, fail-open safety protections, and `/dropfilter` dry-run/test commands.
