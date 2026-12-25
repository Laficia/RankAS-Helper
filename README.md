# RankA/S Helper

基于 [img02/HuntHelper](https://github.com/img02/HuntHelper) 定制的《最终幻想 XIV》国服（API 15）狩猎插件。

- **A/S 车记录**：`/hht` 管理 A 怪车序，`/hhs` 管理 S 怪记录与带车模式，`/hh` 打开狩猎地图。
- **情报与报点**：按区服和版本分类，支持分享码导入导出、Sonar 与雀巢播报同步、自定义坐标报点宏。

## 安装

本插件仅通过统一主订阅库发布更新。在国服卫月「设置 → 第三方插件库」添加：

```text
https://raw.githubusercontent.com/Laficia/DalamudPlugins/main/pluginmaster.json
```

刷新后搜索 **RankA/S Helper** 安装即可（首次使用请先停用原版 Hunt Helper 避免命令冲突）。

- [详细使用指南](USER_GUIDE.zh-CN.md)
- [安装包下载](https://github.com/Laficia/RankAS-Helper/releases)
- [旧订阅换源说明](https://github.com/Laficia/DalamudPlugins/blob/main/MIGRATION.md)

## 本地编译

需要 .NET 10 SDK 与国服 Dalamud API 15（默认读取 `%APPDATA%\XIVLauncherCN\addon\Hooks\dev`，可用 `-p:DALAMUD_HOME=...` 覆盖）：

```powershell
dotnet build HuntHelper.sln -c Release
```

发布流程见 [scripts/PUBLISHING.md](scripts/PUBLISHING.md)。本插件采用 MIT 许可，详见 [LICENSE](LICENSE)。
