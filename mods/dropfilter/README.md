# Server Drop Filter (`dropfilter`)

A server-side mod for LocalExile that evaluates your active Path of Exile `.filter` file **before** monster or chest drops are added to the ground or sent over the network.

Items matching a `Hide` block are suppressed at the server (`GameEvents.GroundItemClaiming`), so they are never inserted into `InstanceGround`, never serialized into `0x02bb` drop packets, and never spawned as 3D ground objects or labels on the client. Items matching `Show` / `Minimal` drop normally and continue to be styled (colors, beams, minimap icons, sounds) by your client filter.

> **中文简介（服务端掉落过滤）**
> 本 Mod 在怪物或宝箱掉落物品**写入地面与发包前**，直接按你客户端当前选用的 `.filter` 过滤器进行实时评估：命中 `Hide` 的掉落物直接由服务端丢弃，不再下发封包也不在客户端生成 3D 掉落物，大幅减轻高数量刷图时的卡顿与内存/带宽占用；命中 `Show` 的物品照常掉落并由客户端渲染光柱、图标与音效。

## Features

- **Zero-overhead hot path**: Pre-compiles `.filter` blocks into per-`ItemClass` buckets at load time (preserving exact top-to-bottom rule order and `Continue` semantics) and evaluates drops on the stack with zero per-drop heap allocations.
- **Auto-detect & live reload**: Automatically reads `item_filter=` from `Documents\My Games\Path of Exile\LocalExile\production_Config.ini` (falling back to `Path of Exile\production_Config.ini`), resolves the `.filter` file in `Documents\My Games\Path of Exile\`, and reloads automatically when you switch or edit your filter in-game.
- **Bilingual localized filter support**: Automatically extracts parenthesized English base names from localized filters (e.g., `BaseType == "明镜(House of Mirrors)"`) so high-value `Show` rules match server-side English `BaseItemTypes` accurately.
- **Fail-open safety guarantees**:
  - Player-dropped items, Quest items, Voidstones (`AtlasUpgradeItem`), and Gold are **always allowed**.
  - Any `Hide` block containing an unsupported or unknown condition is disabled (skipped) so it can never over-hide items.
  - Any `Show` / `Minimal` block whose only unresolved condition is an unmappable localized name conservatively allows the drop instead of letting it fall through to a later `Hide` block.
  - Optional safety toggles for Uniques, Stackable Currency, Synthesised/Fractured items, and 6-links.
- **Dry-run & inspection commands**: Verify filter behavior before enabling real suppression.

## Compatibility Notes

- **`GameEvents.GroundItemPreparing` mods** (e.g., `autoidentify`, `toptieronly`): Run *before* `GroundItemClaiming` and work seamlessly with `dropfilter`.
- **Post-drop ground scanners** (e.g., `excitingitems`): Because `dropfilter` strictly follows your `.filter` file, items suppressed before landing on the ground will not be seen by post-drop scanners. Only items your filter shows will drop and be eligible.
- **Pressing `Alt` in-game**: Suppressed items do not exist on the client, so holding `Alt` will not reveal them. Use `/dropfilter off` or `/dropfilter dryrun on` whenever you want to inspect all raw drops.

## Supported Filter Conditions

- **Flow**: `Show`, `Hide`, `Minimal`, `Continue`, `#` comments, quoted and unquoted tokens, exact `==` and substring `=` / implicit matching, numeric operators `=`, `==`, `!=`, `>`, `>=`, `<`, `<=`.
- **Text & Sets**: `Class`, `BaseType`, `HasInfluence`, `Sockets`, `SocketGroup`, `HasExplicitMod`, `EnchantmentPassiveNode`.
- **Numeric**: `Rarity`, `ItemLevel`, `DropLevel`, `AreaLevel`, `Quality`, `StackSize`, `MapTier`, `LinkedSockets`, `GemLevel`, `Width`, `Height`, `MemoryStrands`, `BaseArmour`, `BaseEvasion`, `BaseEnergyShield`, `BaseWard`, `BaseDefencePercentile`, `CorruptedMods`, `HasSearingExarchImplicit`, `HasEaterOfWorldsImplicit`, `EnchantmentPassiveNum`.
- **Boolean**: `Corrupted`, `Identified`, `Mirrored`, `SynthesisedItem`, `FracturedItem`, `ShaperItem`, `ElderItem`, `AnyEnchantment`, `BlightedMap`, `UberBlightedMap`, `TransfiguredGem`, `Foulborn`, `Vestigial`, `Replica`, `Split`.

## Chat Commands / 聊天指令

- `/dropfilter` — Show active filter file, compiled block summary, and session suppression stats / 查看当前过滤器、规则统计与本会话拦截比例
- `/dropfilter on` | `/dropfilter off` — Toggle suppression immediately / 即时开启或暂停拦截
- `/dropfilter dryrun on` | `/dropfilter dryrun off` — Toggle dry-run mode (stats only, no drops removed) / 切换演习模式（仅统计不真拦）
- `/dropfilter reload` — Re-read `production_Config.ini` and recompile the active `.filter` / 手动重载配置与过滤器
- `/dropfilter test <BaseType>` — Simulate evaluating an item base name against the active filter (e.g. `/dropfilter test House of Mirrors` or `/dropfilter test Scroll of Wisdom`) / 模拟测试指定英文基底名会命中哪一条规则

## Settings (`settings.json`)

| Key | Default | Description |
|---|---|---|
| `enabled` | `true` | Master toggle for drop suppression |
| `dryRun` | `false` | Evaluate and count drops without suppressing them |
| `language` | `auto` | Chat reply language (`auto`, `zh`, `en`) |
| `filter.autoDetectFromConfig` | `true` | Auto-read `item_filter=` from `production_Config.ini` |
| `filter.filterFolder` | `""` | Custom `.filter` directory (empty = `Documents\My Games\Path of Exile`) |
| `filter.filterFile` | `""` | Manual `.filter` filename override or fallback |
| `filter.autoReload` | `true` | Watch config and filter files for automatic hot-reload |
| `safety.neverHideUniques` | `true` | Never suppress Unique items |
| `safety.neverHideCurrency` | `false` | Never suppress Stackable Currency |
| `safety.neverHideSynthesisedOrFractured` | `true` | Never suppress Synthesised or Fractured items |
| `safety.neverHideSixLinks` | `true` | Never suppress 6-linked items |
