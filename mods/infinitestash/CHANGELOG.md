# Changelog

## [1.0.0] - 2026-12-27
### 中文
- 首次发布独立纯服务端模组 **仓库取出不减 (Stash Copy Withdraw)**（ID: `infinitestash`）。
- 主打**仓库页名称标记联动**（默认 `*`，支持自定义与多标记逗号分隔），右键改名即刻生效、删标记即刻恢复。
- 同步支持**所属文件夹名称标记联动**（完美适配不可改名的初始普通页）、**Waypoint 按固定仓库页类型多选**与 **`/infstash` 聊天指令**（按账号与联盟独立保存）。
- 完整覆盖全类型仓库页与全部取出封包：左键拿取（`0x0028` / `0x007c`）、Shift 拆分（`0x007c`）、Ctrl + 左键 / Ctrl + 右键快捷取出（`0x00e3` / `0x00f9`）、地图/传奇/裂隙子页点击（`0x002b`）及枯疫页圣油取出与涂油输入槽复制（`0x00f5`）。
- 内置多项防误触与协议安全保护：全新角色物品 ID 分配与 `SkillBarGemId` 递归清洗、超额堆叠截断与碎片自动合成、Ctrl + 右键组数上限（默认 10 组）、通货/精华/枯疫制造槽防卡装备保护、永久排除交易商店仓库及公会仓权限校验。
- 内置中英文多语言与 Waypoint 界面语言自动跟随。

### English
- Initial release of **Stash Copy Withdraw** (`infinitestash`), a pure server-side mod with zero client-mod dependencies.
- Match copy-on-withdraw tabs by **tab name marker** (default `*`, customizable comma-separated tokens), **parent folder marker**, optional **fixed stash tab types**, or per-league **`/infstash`** chat commands.
- Covers all withdrawal paths across all stash types: left-click pickup (`0x0028` / `0x007c`), Shift+click stack split (`0x007c`), Ctrl+click / Ctrl+Right-Click quick take (`0x00e3` / `0x00f9`), Map/Unique/Breach sub-tab click (`0x002b`), and Blight tab oil withdrawal / anoint input copy (`0x00f5`).
- Includes safety safeguards: fresh character item IDs with recursive `SkillBarGemId` cleanup, stack-limit clamping and shard `FullStack` completion, configurable Ctrl+Right-Click bulk cap (default 10 stacks), crafting/anoint slot exclusion so finished gear never gets stuck, strict merchant-trade exclusion, and guild permission checks.
- Includes bilingual Chinese/English localization with automatic Waypoint language syncing.
