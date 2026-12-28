# 7 Days to Die MODs（V3.5 b16）

两个为《七日杀》V3.5 b16 编写的实用 MOD，配合使用效果最佳：先召唤血月测试庇护所，再让基地自动修复。

## AutoRepairBase — 自动修复建筑

血月过后不用再手动补墙。MOD 会定期扫描玩家领地范围，自动修复受损方块的耐久（默认每 20 秒恢复 25% 最大耐久），不消耗材料、不需要修理旗。只修改方块损伤值，不影响箱子内容、门锁、油漆和朝向。已被摧毁或降级的方块无法恢复。

- 聊天命令：`/autorepair status | on | off | now`（中文别名 `/自动修复`）
- 配置：`AutoRepairBase/Config/settings.xml`
- 联机只需装在服务器 / 房主一端

## SummonBloodMoon — 随时召唤血月

不用苦等第七天。按 **F10** 弹出对话框，选择：1. 马上血月 2. 定为今晚 3. 提前结束 4. 查看血月状态。使用游戏原版血月机制，召唤结束后自动恢复原本排定的下一个血月日，不打乱游戏节奏。专为测试庇护所强度而生。

- 聊天命令：`/bloodmoon now | tonight | stop | status`（中文别名 `/血月`）
- 快捷键可在 `SummonBloodMoon/Config/settings.xml` 中修改

## 安装

1. 包含 C# DLL，必须**关闭 EAC** 启动游戏。
2. 把 MOD 文件夹放进 `<游戏目录>\Mods\` 下，例如 `Mods\AutoRepairBase\ModInfo.xml`。
3. 本仓库提供源码；编译好的 DLL 请从 Releases 下载，或用 Visual Studio 打开 `Source` 里的 `.csproj` 自行编译（需把 `GamePath` 指向你的游戏目录）。

## 适配版本

7 Days to Die V3.5 b16
