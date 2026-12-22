# RankA/S Helper

基于 [img02/HuntHelper](https://github.com/img02/HuntHelper) 定制的《最终幻想 XIV》国服（API 15）狩猎插件。

- **A/S 车记录**：`/hht` 管理 A 怪车序，`/hhs` 管理 S 怪记录与带车模式，`/hh` 打开狩猎地图。
- **情报与报点**：按区服和版本分类，支持分享码导入导出、Sonar 与雀巢播报同步、自定义坐标报点宏。
- **巡点与联动**：支持 A 怪自动巡点、S 车跨服排队耗时预估，以及与 Navex / vnavmesh、DR / Lifestream 联动。

## 安装

暂只支持本地安装工作


## 本地编译

需要 .NET 10 SDK 与国服 Dalamud API 15（默认读取 `%APPDATA%\XIVLauncherCN\addon\Hooks\dev`，可用 `-p:DALAMUD_HOME=...` 覆盖）：

```powershell
dotnet build HuntHelper.sln -c Release
```

发布流程见 [scripts/PUBLISHING.md](scripts/PUBLISHING.md)。本插件采用 MIT 许可，详见 [LICENSE](LICENSE)。
