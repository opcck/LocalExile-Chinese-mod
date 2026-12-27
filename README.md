# LocalExile-Chinese-mod

Self-hosted community mod collection for [LocalExile](https://github.com/LocalExile/LocalExile) by **opcck**, indexed automatically in Waypoint's **Browse** panel via the `localexile-mod` GitHub topic.

> **中文简介**
> 由 **opcck** 维护的 LocalExile 个人模组集合仓库（支持中英文双语），通过 `localexile-mod` 标签接入 Waypoint 社区模组列表，玩家可在 Waypoint 中一键安装与更新。

## Mods / 模组列表

| Mod ID | Name / 名称 | Version | Description / 简介 |
|---|---|---|---|
| [`uniquetracker`](mods/uniquetracker/README.md) | 传奇收集追踪 (Unique Collection Tracker) | `1.1.0` | 高亮掉落的未拥有传奇装备，支持自定义地面光柱、小地图图标与聊天框播报。 / Highlights dropped unique items missing from your Unique Stash Tab with configurable ground beams, minimap icons, and chat alerts. |
| [`dropfilter`](mods/dropfilter/README.md) | 服务端掉落过滤 (Server Drop Filter) | `1.1.0` | 在掉落写入地面与发包前按客户端 `.filter` 规则过滤，直接拦截隐藏物品以大幅减轻卡顿与服务端负担。 / Evaluates your active client `.filter` file on the server before drops are created, suppressing hidden items to eliminate client lag and server ground-item overhead. |
| [`infinitestash`](mods/infinitestash/README.md) | 仓库取出不减 (Stash Copy Withdraw) | `1.0.0` | 按仓库页名标记、文件夹标记、仓库页类型或 `/infstash` 指令指定任意仓库页为“取出不减少”模式，取出物品时复制原件而非扣除，覆盖全类型仓库页与堆叠/拆分/快捷取出。 / Keep original items when withdrawing from selected stash tabs—copies items instead of removing them, matched by tab name marker, folder marker, tab type, or `/infstash` commands across all stash types. |

## Installation / 安装方式

1. Open **Waypoint** → **Mods** → **Browse** (or **Community mods**).
2. Search for the mod name (`Unique Collection Tracker` / `Server Drop Filter` / `Stash Copy Withdraw`) and click **Install**.
3. Alternatively, download `<id>-<version>.zip` from [Releases](../../releases) and extract it to `Mods/Binaries/<id>/`.

## Maintainer Workflow / 维护与发版

- **One-click publish / 一键同步、校验并打标签发版**：
  ```powershell
  # 1. 本地预演（同步代码、改版本、更新 mods.json、试打 ZIP，不推送）
  pwsh -File tools/publish-mod.ps1 -Id dropfilter -Version 1.0.1 -SyncFrom "G:\game\poe\LocalExile\Mods\Binaries\dropfilter" -DryRun

  # 2. 正式提交、推送并打标签触发 GitHub Actions 自动发版
  pwsh -File tools/publish-mod.ps1 -Id dropfilter -Version 1.0.1 -Message "更新 dropfilter 到 1.0.1"
  ```
- Validate / regenerate `mods.json`:
  ```powershell
  pwsh -File tools/build-index.ps1
  pwsh -File tools/build-index.ps1 -Check
  ```
- Build a release ZIP locally:
  ```powershell
  pwsh -File tools/build-release.ps1 -Tag uniquetracker-v1.0.2 -OutFolder out
  ```
- Publish a release on GitHub: push a git tag `<id>-v<version>` (e.g. `uniquetracker-v1.0.2`), and `.github/workflows/release.yml` builds and attaches `<id>-<version>.zip` + `.sha256` automatically.
