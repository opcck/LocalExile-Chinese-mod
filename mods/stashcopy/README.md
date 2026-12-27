# 仓库取出不减 (Stash Copy Withdraw)

按仓库页名标记、文件夹标记、仓库页类型或 `/stashcopy` 指令指定任意仓库页为“取出不减少”模式的纯服务端模组（取出物品时复制原件而非扣除，无需 LECE，零战斗/刷图热路径开销）。

A pure server-side LocalExile mod that keeps original items intact when withdrawing from selected stash tabs—copying items instead of removing them, matched by tab name marker, folder marker, tab type, or `/stashcopy` commands, with zero client-mod dependencies and zero gameplay hot-path overhead.

## 使用方式 / How to Use

任一规则命中即对该仓库页（含地图页、传奇页、裂隙页的隐藏子页）生效：

1. **仓库页名标记（默认推荐）**：右键重命名仓库页并在名称中加入 `*`（例如 `Currency*`、`通货*`、`地图*`），即刻生效；删除 `*` 即刻恢复正常取出。标记符号可在 Waypoint 设置中自定义，支持多个逗号分隔（如 `*, ∞`）。
2. **文件夹名称标记**：将无法重命名的初始普通页（`1/2/3/4`）或任意仓库页拖入名称包含 `*` 的仓库文件夹中，文件夹内所有页自动生效，移出即恢复。
3. **固定仓库页类型**：可在 Waypoint 设置中勾选指定仓库页类型（如通货页、碎片页等）永久生效。
4. **游戏内聊天指令（按联盟保存）**：
   - `/stashcopy` 或 `/stashcopy toggle`：一键切换当前最后访问仓库页的取出不减状态
   - `/stashcopy list`：列出个人仓库全部可见页与生效原因
   - `/stashcopy add <页编号或名称>` / `/stashcopy remove <页编号或名称>`：指定增删单页
   - `/stashcopy clear`：清空当前联盟的手动指令列表
   - `/stashcopy status`：查看当前配置与生效统计

## 覆盖范围与安全保护 / Coverage & Safeguards

- **完整支持全仓库取出方式**：左键拿取（`0x0028` / 特殊页 `0x007c`）、Shift + 左键拆分（`0x007c`）、Ctrl + 左键 / Ctrl + 右键快捷取出（`0x00e3` / `0x00f9`）、地图/传奇/裂隙子页点击（`0x002b`）、枯疫页涂油与取圣油（`0x00f5`）。
- **堆叠与上限安全**：严格遵循单组上限与 `biggerstacks` 等堆叠上限模组；Ctrl + 右键批量取出默认限制单次最多复制 10 组（可调），防止死循环或塞爆背包。
- **制造槽防卡保护**：默认排除通货/精华页中间制造槽与枯疫页涂油装备槽/输入槽，防止洗完装备卡在槽内无法移出（通货页底部 14 个自由通货格照常取出不减）。
- **仓库隔离**：异步交易商店仓库永久禁止；公会仓库默认关闭，开启时严格校验非 SSF 与公会管理权限。
- **说明**：本模组仅覆盖“从仓库取出”操作，不包含工艺台/NPC 购买/仓库内右键直接消耗通货；如同时使用 `Unique Collection Tracker`，建议将其中的“取出不减原件”保持关闭以免混淆。
