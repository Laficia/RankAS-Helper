using Dalamud.Bindings.ImGui;
using HuntHelper.Utilities;
using System;
using System.Numerics;

namespace HuntHelper.Gui;

internal sealed partial class NarrowRiftUI
{
    private uint _ssSelectedTerritory;
    private bool _ssFollowCurrentZone = true;
    private string? _ssMacroDraft;
    private string? _ssBossMacroDraft;
    private bool _ssMacroExpanded;
    private string _ssLocalStatus = "";

    private void DrawSSMinionTab(float scale)
    {
        var curZone = currentTerritory();
        var curIsSSZone = SSMinionCatalog.TryGetZone(curZone, out _);

        // Automatically follow the player's current territory; show "无" when outside 5.0-7.0 SS zones.
        if (_ssFollowCurrentZone)
            _ssSelectedTerritory = curIsSSZone ? curZone : 0u;

        var hasZone = SSMinionCatalog.TryGetZone(_ssSelectedTerritory, out var zone);
        uint mapId = 0;
        var displayZone = string.Empty;
        var bossName = string.Empty;
        if (hasZone)
        {
            var meta = ssMinion.GetZoneMeta(zone.TerritoryId);
            mapId = meta.MapId;
            displayZone = string.IsNullOrWhiteSpace(meta.PlaceName) ? zone.ZoneName : meta.PlaceName;
            bossName = ssMinion.ResolveBossName(zone);
        }

        // ── Row 1: Unified Header (matching Kirlirger, AFK & Rift style) ──
        ImGui.AlignTextToFramePadding();
        DrawBadge(hasZone ? zone.Expansion : "5–7.0", TrainTheme.Color(ImGuiCol.Button), Vector4.One, scale);
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(hasZone ? $"{displayZone} · {bossName}" : "SS 前置与本体位置");

        ImGui.SameLine(0, 8f * scale);
        if (ssMinion.ActiveBossTerritory.HasValue)
            DrawBadge("SS 现身!", new Vector4(0.62f, 0.22f, 0.94f, 0.96f), Vector4.One, scale);
        else if (ssMinion.ActiveAlertTerritory.HasValue)
            DrawBadge("前置侦察中", new Vector4(0.86f, 0.48f, 0.12f, 0.94f), Vector4.One, scale);
        else if (config.SSMinionListenEnabled)
            DrawBadge("监听中", new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
        else
            DrawBadge("已暂停", new Vector4(0.38f, 0.41f, 0.46f, 0.72f), Vector4.One, scale);

        // Right controls: Zone selector combo + Follow-current button
        var backBtnW = !_ssFollowCurrentZone ? (ImGui.CalcTextSize("跟随当前图").X + 16f * scale) : 0f;
        var comboW = Math.Clamp(230f * scale, 180f * scale, 300f * scale);
        var rightW = comboW + (backBtnW > 0 ? backBtnW + 6f * scale : 0f);
        if (!TryRightAlignSameLine(rightW, 8f * scale))
            ImGui.Spacing();

        var comboLabel = !hasZone
            ? "无（当前地图无 SS）"
            : $"{zone.Expansion} · {displayZone}（{bossName}）" + (curZone == zone.TerritoryId ? " [当前]" : " [预览]");
        ImGui.SetNextItemWidth(comboW);
        if (ImGui.BeginCombo("##SSZonePicker", comboLabel))
        {
            var curMapName = curZone != 0 ? MapHelpers.GetMapName(curZone) : "未加载";
            var autoOptLabel = curIsSSZone
                ? $"自动跟随当前地图（{curMapName}）"
                : $"无 · 自动跟随当前地图（当前：{curMapName} 无 SS）";
            if (ImGui.Selectable(autoOptLabel, _ssFollowCurrentZone))
            {
                _ssFollowCurrentZone = true;
                _ssSelectedTerritory = curIsSSZone ? curZone : 0u;
            }
            ImGui.Separator();
            foreach (var z in SSMinionCatalog.Zones)
            {
                var isCur = z.TerritoryId == curZone;
                var zBoss = ssMinion.ResolveBossName(z);
                var zLabel = $"{z.Expansion} · {z.ZoneName}（SS：{zBoss} · 前置：{z.MinionName}）" + (isCur ? "  [当前]" : "");
                if (ImGui.Selectable(zLabel, !_ssFollowCurrentZone && hasZone && z.TerritoryId == zone.TerritoryId))
                {
                    _ssSelectedTerritory = z.TerritoryId;
                    _ssFollowCurrentZone = isCur;
                }
            }
            ImGui.EndCombo();
        }
        if (!_ssFollowCurrentZone)
        {
            ImGui.SameLine(0, 6f * scale);
            if (new TrainTheme(TrainButtonTone.Neutral).Button("跟随当前图", new Vector2(backBtnW, 0)))
            {
                _ssFollowCurrentZone = true;
                _ssSelectedTerritory = curIsSSZone ? curZone : 0u;
            }
        }

        ImGui.Spacing();

        // ── Row 2: Unified Control Strip (same rounded-card aesthetic as Kirlirger / Rift banner) ──
        var stripBg = IsLightTheme
            ? new Vector4(0.91f, 0.96f, 1.00f, 0.98f)
            : new Vector4(0.10f, 0.19f, 0.30f, 0.85f);
        var stripBorder = config.SSMinionListenEnabled
            ? new Vector4(0.24f, 0.68f, 0.46f, 0.78f)
            : CardBorderColor;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, stripBg);
        ImGui.PushStyleColor(ImGuiCol.Border, stripBorder);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 6f) * scale);
        var stripH = MathF.Max(34f * scale, ImGui.GetFrameHeight() + 12f * scale);
        if (ImGui.BeginChild("##SSControlStrip", new Vector2(-1, stripH), true, ImGuiWindowFlags.NoScrollbar))
        {
            var listen = config.SSMinionListenEnabled;
            if (ImGui.Checkbox("监听 SS 触发", ref listen))
            {
                config.SSMinionListenEnabled = listen;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("监听游戏系统日志：前置开始侦察(9332)、前置撤退失败(9334)、前置全灭 SS 现身(9331)。");

            ImGui.SameLine(0, 14f * scale);
            ImGui.BeginDisabled(!config.SSMinionListenEnabled);
            var autoMinion = config.SSMinionAutoBroadcast;
            if (ImGui.Checkbox("自动播前置 1~4 点", ref autoMinion))
            {
                config.SSMinionAutoBroadcast = autoMinion;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("开启后，收到前置侦察消息时自动按模板喊话 1~4 号点位。");

            ImGui.SameLine(0, 14f * scale);
            var autoBoss = config.SSBossAutoBroadcast;
            if (ImGui.Checkbox("全灭后自动播 SS 位置", ref autoBoss))
            {
                config.SSBossAutoBroadcast = autoBoss;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("仅当监测到 4 只 SS 前置全部完成击杀、SS 本体现身时自动发送固定坐标播报；\n若前置超时或拉脱失败，绝不播报！");
            ImGui.EndDisabled();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);

        // ── Live Alert Banners when SS Boss or Minions are active ──
        if (ssMinion.ActiveBossTerritory is { } bossTid && SSMinionCatalog.TryGetZone(bossTid, out var bossZone))
        {
            ImGui.Spacing();
            var bName = ssMinion.ResolveBossName(bossZone);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, IsLightTheme
                ? new Vector4(0.92f, 0.88f, 1.00f, 0.96f)
                : new Vector4(0.28f, 0.14f, 0.42f, 0.88f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.72f, 0.42f, 0.98f, 0.98f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 6f) * scale);
            if (ImGui.BeginChild("##SSBossBanner", new Vector2(-1, 38f * scale), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.AlignTextToFramePadding();
                var text = $"★ SS 本体已现身：{bName} · {bossZone.ZoneName} ({bossZone.BossPoint.X:0.0}, {bossZone.BossPoint.Y:0.0})";
                ImGui.TextColored(IsLightTheme ? new Vector4(0.42f, 0.12f, 0.68f, 1f) : new Vector4(0.92f, 0.78f, 1f, 1f), text);

                var btnText = "播报 SS 位置";
                var bw = ImGui.CalcTextSize(btnText).X + 18f * scale;
                RightAlignSameLine(bw, 6f * scale);
                ImGui.BeginDisabled(macroBusy());
                if (TrainTheme.Tinted(new Vector4(0.64f, 0.24f, 0.96f, 1f), 0.50f).Button(btnText))
                    _ssLocalStatus = ssMinion.BroadcastBoss(bossTid, echoTest: false);
                ImGui.EndDisabled();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
        }
        else if (ssMinion.ActiveAlertTerritory is { } alertTid && SSMinionCatalog.TryGetZone(alertTid, out var alertZone))
        {
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.ChildBg, IsLightTheme
                ? new Vector4(1.00f, 0.93f, 0.76f, 0.96f)
                : new Vector4(0.42f, 0.24f, 0.06f, 0.86f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.95f, 0.66f, 0.16f, 0.98f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 6f) * scale);
            if (ImGui.BeginChild("##SSAlertBanner", new Vector2(-1, 38f * scale), true, ImGuiWindowFlags.NoScrollbar))
            {
                ImGui.AlignTextToFramePadding();
                var alertText = $"⚡ {alertZone.ZoneName} 检测到 SS 前置（{alertZone.MinionName}）侦察中！全灭后将自动播报 SS 位置";
                ImGui.TextColored(IsLightTheme ? new Vector4(0.58f, 0.26f, 0.02f, 1f) : new Vector4(1f, 0.88f, 0.42f, 1f), alertText);

                var btnText = "立即播报 1~4 点";
                var bw = ImGui.CalcTextSize(btnText).X + 16f * scale;
                RightAlignSameLine(bw, 6f * scale);
                ImGui.BeginDisabled(macroBusy());
                if (TrainTheme.Tinted(TrainTheme.Warning, 0.48f).Button(btnText))
                    _ssLocalStatus = ssMinion.BroadcastZone(alertTid, echoTest: false);
                ImGui.EndDisabled();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
        }

        ImGui.Spacing();

        // ── Middle area: Empty state ("无") OR Unified HD Map + SS Boss & 4 Minion Cards ──
        var bottomReserve = (_ssMacroExpanded ? 210f : 34f) * scale + 24f * scale;
        var midHeight = MathF.Max(220f * scale, ImGui.GetContentRegionAvail().Y - bottomReserve);

        if (!hasZone)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16f, 14f) * scale);
            if (ImGui.BeginChild("##SSNoZoneCard", new Vector2(-1, midHeight), true))
            {
                var curMapName = curZone != 0 ? MapHelpers.GetMapName(curZone) : "未知区域";
                var title = "无";
                var sub1 = $"当前所在「{curMapName}」没有 SS 前置或 SS 级恶名精英。";
                var sub2 = "切入 5.0 / 6.0 / 7.0 任意野外地图后会自动切换并显示该图点位；如需临时查看也可在右上角下拉选择。";

                var avail = ImGui.GetContentRegionAvail();
                var startY = MathF.Max(18f * scale, (avail.Y - ImGui.GetTextLineHeightWithSpacing() * 4.5f) * 0.42f);
                ImGui.SetCursorPosY(startY);

                var tw = ImGui.CalcTextSize(title).X;
                ImGui.SetCursorPosX(MathF.Max(12f * scale, (avail.X - tw) * 0.5f));
                ImGui.TextColored(TrainTheme.Color(ImGuiCol.TextDisabled), title);

                ImGui.Spacing();
                var s1w = ImGui.CalcTextSize(sub1).X;
                ImGui.SetCursorPosX(MathF.Max(12f * scale, (avail.X - s1w) * 0.5f));
                ImGui.TextUnformatted(sub1);

                var s2w = ImGui.CalcTextSize(sub2).X;
                ImGui.SetCursorPosX(MathF.Max(12f * scale, (avail.X - MathF.Min(avail.X - 24f * scale, s2w)) * 0.5f));
                ImGui.PushTextWrapPos(avail.X - 12f * scale);
                ImGui.TextDisabled(sub2);
                ImGui.PopTextWrapPos();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
        }
        else
        {
            var availW = ImGui.GetContentRegionAvail().X;
            var mapSide = MathF.Floor(Math.Clamp(MathF.Min(midHeight - 22f * scale, availW * 0.46f), 220f * scale, 400f * scale));

            if (ImGui.BeginChild("##SSMidMapCol", new Vector2(mapSide + 6f * scale, midHeight), false, ImGuiWindowFlags.NoScrollbar))
            {
                DrawSSMinionMap(zone, mapId, displayZone, bossName, mapSide, scale);
                ImGui.TextDisabled("红圆=1~4前置 · 紫菱=SS本体 · 点击标点");
            }
            ImGui.EndChild();

            ImGui.SameLine(0, 8f * scale);

            if (ImGui.BeginChild("##SSMidCardsCol", new Vector2(-1, midHeight), false))
            {
                // Unified SS Boss fixed point card
                var bossBg = IsLightTheme
                    ? new Vector4(0.95f, 0.92f, 1.00f, 0.96f)
                    : new Vector4(0.22f, 0.13f, 0.32f, 0.72f);
                var bossBorder = new Vector4(0.68f, 0.36f, 0.96f, 0.85f);
                if (BeginAutoHeightCard("##SSBossFixedCard", scale, bossBg, bossBorder))
                {
                    DrawBadge("SS 本体", new Vector4(0.62f, 0.22f, 0.94f, 0.98f), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted($"{bossName} · 固定位置 ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0})");
                    ImGui.Separator();

                    var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled(curZone == zone.TerritoryId ? "当前所在地图" : "预览模式");

                    var curWorldInfo = sRankManager.GetCurrentWorld();
                    var curInstance = curZone == zone.TerritoryId ? MapHelpers.CurrentInstance : 0u;
                    var ssInS = curWorldInfo.WorldID != 0 && IsSpotInSRank(curWorldInfo.WorldID, zone.BossNameId, curInstance, zone.TerritoryId);
                    var addLabel = ssInS ? "已入S" : "+S车";
                    var btnsW = ImGui.CalcTextSize("标点").X + ImGui.CalcTextSize("播报").X +
                                ImGui.CalcTextSize("测试").X + ImGui.CalcTextSize(addLabel).X + ImGui.CalcTextSize("前往").X +
                                pad2 * 5f + 18f * scale;
                    RightAlignSameLine(btnsW, 6f * scale);

                    if (ImGui.SmallButton("标点##BossFlag"))
                    {
                        _ssLocalStatus = ssMinion.SetMapFlag(zone.TerritoryId, mapId, zone.BossPoint)
                            ? $"已在地图标记 SS：{bossName} {displayZone} ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0})"
                            : "地图标点失败，请稍后重试。";
                    }
                    ImGui.SameLine(0, 4f * scale);

                    ImGui.BeginDisabled(macroBusy());
                    if (ImGui.SmallButton("播报##BossSend"))
                        _ssLocalStatus = ssMinion.BroadcastBoss(zone.TerritoryId, echoTest: false);
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip($"立即发送 SS 位置播报：/sh {bossName}位置{displayZone} ( {zone.BossPoint.X:0.0} , {zone.BossPoint.Y:0.0} )");

                    ImGui.SameLine(0, 4f * scale);
                    ImGui.BeginDisabled(macroBusy());
                    if (ImGui.SmallButton("测试##BossEcho"))
                        _ssLocalStatus = ssMinion.BroadcastBoss(zone.TerritoryId, echoTest: true);
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip("仅发 /e 默语测试 SS 位置链接，绝不外发公屏");

                    ImGui.SameLine(0, 4f * scale);
                    ImGui.BeginDisabled(curWorldInfo.WorldID == 0 || mapId == 0);
                    if (DrawAddToSTrainSmallButton("SSBossAdd", ssInS))
                        _ssLocalStatus = ssInS
                            ? FocusSpotInSRank(curWorldInfo.WorldID, curWorldInfo.WorldName, curInstance, zone.BossNameId, bossName, zone.TerritoryId)
                            : AddSpotToSRank(curWorldInfo.WorldID, curWorldInfo.WorldName, curInstance,
                                zone.BossNameId, bossName, zone.TerritoryId, mapId, displayZone, zone.BossPoint.X, zone.BossPoint.Y);
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(ssInS
                            ? $"S 车已收录「{bossName}」；点击直接打开 S 车并定位该条记录"
                            : $"将已触发的 SS 本体「{bossName}」加入当前服务器（{curWorldInfo.WorldName}）的 S 车列表");

                    ImGui.SameLine(0, 4f * scale);
                    if (ImGui.SmallButton("前往##BossGo"))
                    {
                        if (automation.TryGoToSpotAndLand(0, zone.TerritoryId, mapId, zone.BossPoint, $"{displayZone} {bossName}", out var err))
                            _ssLocalStatus = automation.SpotTravelStatus;
                        else
                            _ssLocalStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"传送并自动飞抵 {displayZone} SS 固定点 ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0}) 落地");
                }
                EndAutoHeightCard();

                ImGui.Spacing();

                // Unified 4 Minion points card (grouped neatly just like Kirlirger / AFK cards!)
                if (BeginAutoHeightCard("##SSMinionGroupCard", scale))
                {
                    DrawBadge("前置 4 点", new Vector4(0.84f, 0.36f, 0.22f, 0.94f), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(zone.MinionName);
                    ImGui.Separator();

                    var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
                    for (int i = 0; i < zone.Points.Count; i++)
                    {
                        var pt = zone.Points[i];
                        ImGui.PushID($"SSPt_{i}");
                        DrawBadge($"{i + 1}号", new Vector4(0.84f, 0.36f, 0.22f, 0.94f), Vector4.One, scale);
                        ImGui.SameLine(0, 8f * scale);
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted($"({pt.X:0.0}, {pt.Y:0.0})");

                        var btnsW = ImGui.CalcTextSize("标点").X + ImGui.CalcTextSize("单发").X + ImGui.CalcTextSize("前往").X +
                                    pad2 * 3f + 10f * scale;
                        RightAlignSameLine(btnsW, 6f * scale);

                        if (ImGui.SmallButton("标点"))
                        {
                            _ssLocalStatus = ssMinion.SetMapFlag(zone.TerritoryId, mapId, pt)
                                ? $"已在地图标记 {displayZone} {i + 1}号点 ({pt.X:0.0}, {pt.Y:0.0})"
                                : "地图标点失败，请稍后重试。";
                        }
                        ImGui.SameLine(0, 4f * scale);

                        ImGui.BeginDisabled(macroBusy());
                        if (ImGui.SmallButton("单发"))
                        {
                            var echo = ImGui.GetIO().KeyShift;
                            _ssLocalStatus = ssMinion.BroadcastSinglePoint(zone.TerritoryId, i, echo);
                        }
                        ImGui.EndDisabled();
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            ImGui.SetTooltip("单独发送该点位到 /sh 喊话（按住 Shift 点击则仅发 /e 默语测试）");

                        ImGui.SameLine(0, 4f * scale);
                        if (ImGui.SmallButton("前往"))
                        {
                            if (automation.TryGoToSpotAndLand(0, zone.TerritoryId, mapId, pt, $"{displayZone} {i + 1}号前置", out var err))
                                _ssLocalStatus = automation.SpotTravelStatus;
                            else
                                _ssLocalStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"传送并自动飞抵 {displayZone} {i + 1}号点 ({pt.X:0.0}, {pt.Y:0.0}) 落地");

                        ImGui.PopID();
                    }
                }
                EndAutoHeightCard();

                ImGui.Spacing();

                var busy = macroBusy();
                ImGui.BeginDisabled(busy);
                var primaryW = MathF.Max(148f * scale, ImGui.GetContentRegionAvail().X * 0.58f);
                if (new TrainTheme(TrainButtonTone.Accent).Button("一键播报 1~4 号前置点位", new Vector2(primaryW, 27f * scale)))
                    _ssLocalStatus = ssMinion.BroadcastZone(zone.TerritoryId, echoTest: false);
                ImGui.EndDisabled();

                ImGui.SameLine(0, 8f * scale);
                if (busy)
                {
                    if (TrainTheme.Tinted(TrainTheme.Danger, 0.35f).Button("取消发送", new Vector2(-1, 27f * scale)))
                    {
                        cancelMacro();
                        _ssLocalStatus = "已取消剩余 SS 播报。";
                    }
                }
                else
                {
                    if (new TrainTheme(TrainButtonTone.Neutral).Button("/e 默语测试", new Vector2(-1, 27f * scale)))
                        _ssLocalStatus = ssMinion.BroadcastZone(zone.TerritoryId, echoTest: true);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("将前置播报所有频道临时转为 /e 仅自己可见，安全测试 1~4 号点位链接。");
                }
            }
            ImGui.EndChild();
        }

        ImGui.Spacing();

        // ── Collapsible broadcast macro templates (always accessible even when current map is "无") ──
        _ssMacroExpanded = ImGui.CollapsingHeader("播报宏模板设置（前置 1~4 点 & SS 本体位置）");
        if (_ssMacroExpanded)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("SS 本体位置宏");
            ImGui.SameLine(0, 8f * scale);
            var exText = hasZone
                ? $"示例：/sh {bossName}位置{displayZone} ( {zone.BossPoint.X:0.0} , {zone.BossPoint.Y:0.0} )"
                : "示例：/sh 克尔位置厄尔庇斯 ( 22.7 , 19.8 )";
            ImGui.TextDisabled(exText);

            var bossDraft = _ssBossMacroDraft ?? (string.IsNullOrWhiteSpace(config.SSBossMacro) ? SSMinionCatalog.DefaultBossMacro : config.SSBossMacro);
            ImGui.SetNextItemWidth(MathF.Max(220f * scale, ImGui.GetContentRegionAvail().X - 148f * scale));
            if (ImGui.InputText("##SSBossMacro", ref bossDraft, 500))
                _ssBossMacroDraft = bossDraft;
            ImGui.SameLine(0, 6f * scale);
            ImGui.BeginDisabled(_ssBossMacroDraft == null || string.IsNullOrWhiteSpace(_ssBossMacroDraft));
            if (new TrainTheme(TrainButtonTone.Accent).Button("保存##SaveBoss") && _ssBossMacroDraft is { } savedBoss)
            {
                try
                {
                    SSMinionCatalog.ParseLines(savedBoss, forceEcho: false);
                    config.SaveSSBossMacro(savedBoss);
                    _ssBossMacroDraft = null;
                    _ssLocalStatus = "已保存 SS 本体位置播报宏。";
                }
                catch (Exception ex) { _ssLocalStatus = $"SS 宏格式错误：{ex.Message}"; }
            }
            ImGui.EndDisabled();
            ImGui.SameLine(0, 4f * scale);
            if (new TrainTheme(TrainButtonTone.Ghost).Button("默认##ResetBoss"))
            {
                try { config.SaveSSBossMacro(SSMinionCatalog.DefaultBossMacro); _ssBossMacroDraft = null; _ssLocalStatus = "已恢复默认 SS 本体播报宏。"; }
                catch (Exception ex) { _ssLocalStatus = $"恢复失败：{ex.Message}"; }
            }

            ImGui.Spacing();
            ImGui.TextUnformatted("SS 前置 1~4 号点位播报宏");
            var draft = _ssMacroDraft ?? (string.IsNullOrWhiteSpace(config.SSMinionMacro) ? SSMinionCatalog.DefaultMacro : config.SSMinionMacro);
            if (ImGui.InputTextMultiline("##SSMinionMacro", ref draft, 6000,
                    new Vector2(-1, MathF.Max(84f * scale, ImGui.GetTextLineHeight() * 4.8f))))
                _ssMacroDraft = draft;

            ImGui.BeginDisabled(_ssMacroDraft == null || string.IsNullOrWhiteSpace(_ssMacroDraft));
            if (new TrainTheme(TrainButtonTone.Accent).Button("保存前置模板") && _ssMacroDraft is { } saved)
            {
                try
                {
                    SSMinionCatalog.ParseLines(saved, forceEcho: false);
                    config.SaveSSMinionMacro(saved);
                    _ssMacroDraft = null;
                    _ssLocalStatus = "已保存 SS 前置播报宏模板。";
                }
                catch (Exception ex) { _ssLocalStatus = $"模板格式错误：{ex.Message}"; }
            }
            ImGui.EndDisabled();

            ImGui.SameLine(0, 8f * scale);
            if (new TrainTheme(TrainButtonTone.Ghost).Button("恢复默认##ResetMinion"))
            {
                try
                {
                    config.SaveSSMinionMacro(SSMinionCatalog.DefaultMacro);
                    _ssMacroDraft = null;
                    _ssLocalStatus = "已恢复默认 SS 前置播报宏模板。";
                }
                catch (Exception ex) { _ssLocalStatus = $"恢复失败：{ex.Message}"; }
            }

            ImGui.SameLine(0, 8f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("支持 <flag1>~<flag4> <flag> <地图> <名字> <wait.N>");
        }

        var displayStatus = _ssLocalStatus.Length > 0 ? _ssLocalStatus : ssMinion.LastStatus;
        if (displayStatus.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Warning, displayStatus);
        }
    }

    private void DrawSSMinionMap(SSMinionZone zone, uint mapId, string displayZone, string bossName, float side, float scale)
    {
        var (origin, draw, hovered, mouse) = BeginSpotMapCanvas("##SSMapCanvas", zone.TerritoryId, side, 41f, scale);

        int hoveredIdx = -1;
        float bestDistSq = MathF.Pow(18f * scale, 2f);
        var pinR = 9.5f * scale;

        for (int i = 0; i < zone.Points.Count; i++)
        {
            var pt = zone.Points[i];
            var c = SpotToScreen(origin, side, 41f, pt.X, pt.Y);
            if (hovered)
            {
                var dSq = Vector2.DistanceSquared(mouse, c);
                if (dSq < bestDistSq) { bestDistSq = dSq; hoveredIdx = i; }
            }

            draw.AddCircleFilled(c, pinR + 2.2f * scale, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)));
            draw.AddCircleFilled(c, pinR, ImGui.GetColorU32(new Vector4(0.88f, 0.32f, 0.20f, 0.96f)));
            draw.AddCircle(c, pinR, ImGui.GetColorU32(Vector4.One), 0, 1.7f * scale);

            var label = (i + 1).ToString();
            var sz = ImGui.CalcTextSize(label);
            draw.AddText(c - sz * 0.5f, ImGui.GetColorU32(Vector4.One), label);
        }

        var bc = SpotToScreen(origin, side, 41f, zone.BossPoint.X, zone.BossPoint.Y);
        if (hovered)
        {
            var dSq = Vector2.DistanceSquared(mouse, bc);
            if (dSq < bestDistSq) { bestDistSq = dSq; hoveredIdx = 99; }
        }
        var dR = 13f * scale;
        var pTop = bc + new Vector2(0, -dR);
        var pRight = bc + new Vector2(dR, 0);
        var pBot = bc + new Vector2(0, dR);
        var pLeft = bc + new Vector2(-dR, 0);
        draw.AddQuadFilled(pTop, pRight, pBot, pLeft, ImGui.GetColorU32(new Vector4(0.58f, 0.18f, 0.92f, 0.98f)));
        draw.AddQuad(pTop, pRight, pBot, pLeft, ImGui.GetColorU32(new Vector4(1f, 0.88f, 0.36f, 1f)), 2f * scale);
        var ssSz = ImGui.CalcTextSize("SS");
        draw.AddText(bc - ssSz * 0.5f, ImGui.GetColorU32(Vector4.One), "SS");

        if (hoveredIdx == 99)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _ssLocalStatus = ssMinion.SetMapFlag(zone.TerritoryId, mapId, zone.BossPoint)
                    ? $"已在地图标记 SS：{bossName} {displayZone} ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0})"
                    : "地图标点失败，请稍后重试。";
            }
            ImGui.BeginTooltip();
            ImGui.TextColored(new Vector4(0.86f, 0.68f, 1f, 1f), $"SS 本体 · {bossName} ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0})");
            ImGui.TextDisabled("左键点击直接在游戏地图上插旗标点");
            ImGui.EndTooltip();
        }
        else if (hoveredIdx >= 0)
        {
            var pt = zone.Points[hoveredIdx];
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _ssLocalStatus = ssMinion.SetMapFlag(zone.TerritoryId, mapId, pt)
                    ? $"已在地图标记 {displayZone} {hoveredIdx + 1}号点 ({pt.X:0.0}, {pt.Y:0.0})"
                    : "地图标点失败，请稍后重试。";
            }
            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"{displayZone} · {hoveredIdx + 1}号前置点 ({pt.X:0.0}, {pt.Y:0.0})");
            ImGui.TextDisabled("左键点击直接在游戏地图上插旗标点");
            ImGui.EndTooltip();
        }
    }
}
