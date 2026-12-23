# LocalExile-Chinese-mod

Self-hosted community mod collection for [LocalExile](https://github.com/LocalExile/LocalExile) by **opcck**, indexed automatically in Waypoint's **Browse** panel via the `localexile-mod` GitHub topic.

> **中文简介**
> 由 **opcck** 维护的 LocalExile 个人模组集合仓库（支持中英文双语），通过 `localexile-mod` 标签接入 Waypoint 社区模组列表，玩家可在 Waypoint 中一键安装与更新。

## Mods / 模组列表

| Mod ID | Name / 名称 | Version | Description / 简介 |
|---|---|---|---|
| [`uniquetracker`](mods/uniquetracker/README.md) | Unique Collection Tracker（传奇收集追踪） | `1.0.2` | Highlights dropped unique items missing from your Unique Stash Tab with configurable ground beams, minimap icons, and chat alerts (English & Chinese). |
| [`dropfilter`](mods/dropfilter/README.md) | Server Drop Filter（服务端掉落过滤） | `1.0.0` | Evaluates your active client `.filter` file on the server before drops are created, suppressing hidden items to reduce client lag and server ground-item overhead (English & Chinese). |

## Installation / 安装方式

1. Open **Waypoint** → **Mods** → **Browse** (or **Community mods**).
2. Search for the mod name (`Unique Collection Tracker` / `Server Drop Filter`) and click **Install**.
3. Alternatively, download `<id>-<version>.zip` from [Releases](../../releases) and extract it to `Mods/Binaries/<id>/`.

## Maintainer Workflow / 维护与发版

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
