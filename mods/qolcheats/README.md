# 体验优化作弊版 (QoL Cheats)

面向 LocalExile（3.29.3c / 3.29.3d）的纯服务端体验优化作弊合集（无需客户端插件，支持 Waypoint 社区模组列表自动收录）。

A pure-server modular QoL cheat pack for LocalExile (3.29.3c / 3.29.3d) with zero client-side plugins required.

---

## 功能 / Features

### 1. 技能硬币重复刷新 / Repeatable Skill Coins
- 力量硬币（`Coin of Power`）、技能硬币（`Coin of Skill`）、知识硬币（`Coin of Knowledge`）可无限次覆盖刷新主动技能石的灌注辅助词条，支持跨色重洗与按住 `Shift` 连续点。
- 默认开启“灌注时不腐化技能石”，未腐化技能石可直接右键反复洗词条，洗满意后再用瓦尔宝珠或神庙双瓦冲 21 级（灌注词条完整保留）。
- 已腐化或 21 级技能石可鼠标拿起后输入 `/qolcheats reroll [红|绿|蓝]`（消耗背包或已打开仓库中的 1 枚对应硬币）进行覆盖刷新。
- 设置面板可调整最低宝石等级（1–21，默认 20）。

### 2. 仓库取出不减 / Stash Copy Withdraw
- 命中规则的仓库页（支持全部仓库页类型与地图/传奇/裂隙子页）取出物品时仅复制一份，原件不减少。
- 支持页名标记（默认 `*`）、父文件夹标记、按仓库页类型启用，以及 `/stashcopy` 聊天指令（按联盟保存，与原独立 `stashcopy` 存档无缝兼容）。
- 支持左键拿起、Shift 拆分、Ctrl+左键、Ctrl+右键限量复制与枯疫涂油槽安全保护，自动排除制造槽与异步交易商店仓。

---

## 聊天指令 / Chat Commands

- `/qolcheats` — 查看各功能状态 / Show feature status
- `/qolcheats reroll [红|绿|蓝]`（或 `red|green|blue`，可省略） — 刷新鼠标当前拿起的技能石（支持已腐化/21 级） / Reroll the skill gem held on cursor (supports corrupted/lvl 21)
- `/qolcheats imbue on|off` — 开关技能硬币重复刷新 / Toggle repeatable Skill Coins
- `/qolcheats keepuncorrupted on|off` — 开关灌注免腐化 / Toggle keep uncorrupted
- `/qolcheats minlevel <1-21>` — 设置最低宝石等级 / Set minimum gem level
- `/qolcheats stash on|off` — 开关仓库取出不减 / Toggle Stash Copy Withdraw
- `/stashcopy [toggle | list | add <tab> | remove <tab> | clear | status]` — 管理单页仓库取出不减 / Manage per-tab copy rules
