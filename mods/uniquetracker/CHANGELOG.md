# Changelog

All notable changes to **Unique Collection Tracker（传奇收集追踪）** are documented in this file.

## [1.1.1] - 2026-12-30

- **兼容性更新**：新增 LocalExile `0.10.0-beta` 客户端版本适配标识并完成编译兼容性验证。

---

- **Compatibility**: Added `0.10.0-beta` to `compatibleClientVersions` and verified build compatibility.

## [1.1.0] - 2026-12-25

- **新增联动支持**：暴露只读拥有判定接口（`localexile.uniquetracker.checkOwned`），支持与 **Server Drop Filter（服务端掉落过滤）** 联动拦截已拥有的传奇装备，并自动保护不在传奇仓库页布局中的特殊传奇；在 Waypoint「兼容性 → 可选与推荐」中双向关联 `dropfilter`。
- **新增传奇仓库增强开关（默认关闭）**：
  - **取出不减原件（复制取出）**：从传奇仓库页左键拿起或 Ctrl+左键快速取出时生成复制品，不减少仓库原件。
  - **存入自动鉴定并满 Roll**：存入传奇仓库页的传奇装备自动鉴定并将显式/隐式词缀与护甲基底防御拉至最优满 Roll（含已腐化传奇，复用 `/item_max` 同款选型保护与负面最低值规则）。
- **新增指令 `/uniques maxroll`**：一键将传奇仓库页内所有已存入的传奇装备自动鉴定并刷至满 Roll。

---

- **Companion integration**: Exposed a read-only ownership bridge (`localexile.uniquetracker.checkOwned`) for **Server Drop Filter** to suppress already-owned unique drops while keeping untracked uniques safe; added mutual `recommended` metadata for `dropfilter`.
- **Unique Stash Enhancements (off by default)**:
  - **Infinite withdraw (copy on take)**: Left-clicking or Ctrl+clicking out of the Unique Stash Tab copies the item to your cursor/inventory without removing the original.
  - **Auto-identify & max-roll on deposit**: Uniques placed into the Unique Stash Tab are automatically identified and rolled to optimal values (including corrupted uniques, preserving selector stats and rolling lower-is-better stats to their minimum).
- **New command `/uniques maxroll`**: Auto-identifies and max-rolls all existing uniques in your Unique Stash Tab(s).

## [1.0.3] - 2026-12-23

- **自动跟随 Waypoint 语言**：默认 `auto` 选项读取 Waypoint 设置的语言（兼容 Gateway `InvariantGlobalization` 兜底），启动或运行中切换语言时自动同步本机 `mod.json` 与 `settings.json`，同时保留手动切换中文/英文。
- **双语默认清单**：仓库默认名称与概览说明改为中文在前、英文在后，方便中文玩家在 Waypoint Browse 列表中识别。

---

- **Follow Waypoint language**: Default `auto` mode reads Waypoint's configured language (with `InvariantGlobalization`-safe fallback) and idempotently syncs local `mod.json` and `settings.json`, while keeping manual English/Chinese overrides.
- **Bilingual default manifest**: Updated repository title and description to Chinese-first bilingual text for Waypoint Browse clarity.

## [1.0.2] - 2026-12-23

- 迁移至独立社区仓库 `opcck/LocalExile-Chinese-mod`（支持 `localexile-mod` 自动发现），适配 LocalExile `0.8.0-beta` / `0.9.0-beta` / `0.9.1-beta`。
- 支持未拥有传奇掉落时的地面光柱、小地图图标、聊天框播报独立开关与颜色/形状自定义，以及 `/uniques` 与 `/uniques test` 指令。

---

- Migrated to standalone self-hosted repository `opcck/LocalExile-Chinese-mod` (`localexile-mod` discovery), compatible with LocalExile `0.8.0-beta`, `0.9.0-beta`, and `0.9.1-beta`.
- Configurable ground beams, minimap icons, chat alerts, ownership scope options, and `/uniques` / `/uniques test` commands.
