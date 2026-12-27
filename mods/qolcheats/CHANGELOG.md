# Changelog / 更新日志

## [1.0.1] - 2026-12-27
- **变更 / Changed**: 转为纯服务端脚本模组（移除 LECE `rawAccess` 客户端插件），以满足 `LocalExile/Archives` 社区模组目录自动收录要求。
- **变更 / Changed**: 默认开启“灌注时不腐化技能石”（`gemImbue.keepUncorrupted = true`），未腐化技能石可直接右键或按住 `Shift` 无限次刷新灌注词条。
- **新增 / Added**: 新增 `/qolcheats reroll [红|绿|蓝]` 聊天指令，支持对鼠标拿起的**已腐化 / 21 级**技能石消耗硬币覆盖刷新灌注词条。

## [1.0.0] - 2026-12-27
- **新增 / Added**: **体验优化作弊版 (QoL Cheats)** 首个正式版本。
- **新增 / Added**: **技能硬币重复刷新** — 力量/技能/知识硬币支持无限次覆盖刷新主动技能石灌注词条（支持 Shift 连续刷新、免腐化开关与最低等级设置）。
- **整合 / Integrated**: **仓库取出不减 (Stash Copy Withdraw)** — 完整整合全类型仓库页取出不减功能（页名标记、文件夹标记、类型规则、`/stashcopy` 指令与制造槽保护，无缝兼容原有 `stashcopy.tabs.v1` 存档数据）。
