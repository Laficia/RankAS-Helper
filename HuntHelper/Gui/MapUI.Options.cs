using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using HuntHelper.Gui.Resource;
using HuntHelper.Utilities;
using System;
using System.Diagnostics;
using System.Numerics;
using System.Speech.Synthesis;
using System.Threading.Tasks;

namespace HuntHelper.Gui
{
    partial class MapUI
    {
        private int _activeOptionsTab;

        private void DrawOptionsWindow(Vector2 mapPos, Vector2 mapSize)
        {
            var scale = ImGuiHelpers.GlobalScale;
            var viewport = ImGui.GetMainViewport();
            var desiredHeight = MathF.Max(_bottomPanelHeight, 130f * scale);
            var dockBelowY = mapPos.Y + mapSize.Y + 3f * scale;
            var viewportBottom = viewport.WorkPos.Y + viewport.WorkSize.Y;
            var dockPos = dockBelowY + desiredHeight <= viewportBottom
                ? new Vector2(mapPos.X, dockBelowY)
                : new Vector2(mapPos.X, MathF.Max(viewport.WorkPos.Y, MathF.Min(dockBelowY, viewportBottom - desiredHeight)));

            ImGui.SetNextWindowSize(new Vector2(mapSize.X, desiredHeight), ImGuiCond.Always);
            ImGui.SetNextWindowPos(dockPos, ImGuiCond.Always);

            using var surface = TrainTheme.NativeSurface(scale);
            using var polish = TrainTheme.Polish(scale);
            var themeBg = TrainTheme.Color(ImGuiCol.WindowBg);
            var panelBg = themeBg with { W = MathF.Max(themeBg.W, 0.94f) };
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 8) * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 5) * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 3.5f) * scale);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, panelBg);
            ImGui.PushStyleColor(ImGuiCol.ResizeGrip, 0);

            const ImGuiWindowFlags optionsFlags =
                ImGuiWindowFlags.NoTitleBar |
                ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoResize |
                ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.NoScrollWithMouse;

            if (ImGui.Begin("地图选项###Options Window", optionsFlags))
            {
                var startY = ImGui.GetCursorPosY();
                DrawOptionsQuickBar(scale);
                ImGui.Separator();
                DrawOptionsTabs(scale);
                var usedHeight = ImGui.GetCursorPosY() - startY + 18f * scale;
                _bottomPanelHeight = MathF.Max(115f * scale, MathF.Ceiling(usedHeight));
            }

            ImGui.End();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(4);

            DrawDataBaseWindow();
        }

        private void DrawOptionsQuickBar(float scale)
        {
            var zh = IsChineseUi;
            if (ImGui.Checkbox(zh ? "底图" : GuiResources.MapGuiText["MapImageCheckbox"], ref _useMapImages))
                SaveSettings();
            ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["MapImageCheckboxToolTip"]);

            if (_useMapImages)
            {
                ImGui.SameLine(0, 3f * scale);
                ImGui.PushFont(UiBuilder.IconFont);
                var openDownload = new TrainTheme(TrainButtonTone.Ghost).Button(
                    $"{FontAwesomeIcon.CloudDownloadAlt.ToIconString()}##MapImgStatusBtn",
                    new Vector2(22f * scale, ImGui.GetFrameHeight()));
                ImGui.PopFont();
                if (openDownload) _showMapImageStatus = true;
                ImGuiUtil.ImGui_HoveredToolTip(MapImageText("地图底图下载状态 / 重试", "Map image download status / retry"));
            }

            ImGui.SameLine(0, 8f * scale);
            if (ImGui.CheckboxFlags(zh ? "隐藏标题" : GuiResources.MapGuiText["TitleBarCheckbox"], ref _huntWindowFlag, (int)ImGuiWindowFlags.NoTitleBar))
                SaveSettings();
            ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["TitleBarCheckbox"]);

            ImGui.SameLine(0, 8f * scale);
            if (ImGui.Checkbox(GuiResources.MapGuiText["BackgroundScanCheckbox"], ref _enableBackgroundScan))
            {
                _configuration.EnableBackgroundScan = _enableBackgroundScan;
                SaveSettings();
            }
            ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["BackgroundScanCheckboxToolTip"]);

            // Spawn point rank filter pills with colored dots on the right side of the quick bar.
            var filterLabel = zh ? "刷新点" : "Spawns";
            var pillW = 34f * scale;
            var groupWidth = ImGui.CalcTextSize(filterLabel).X + 6f * scale + pillW * 3f + 8f * scale;
            ImGui.SameLine(0, 8f * scale);
            var rightEdge = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var rightStart = rightEdge - groupWidth;
            if (rightStart > ImGui.GetCursorPosX())
                ImGui.SetCursorPosX(rightStart);

            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(filterLabel);
            ImGui.SameLine(0, 5f * scale);
            if (DrawRankDotToggle("A", ref _displayA, _aMobColour, pillW, scale)) SaveSettings();
            ImGui.SameLine(0, 4f * scale);
            if (DrawRankDotToggle("B", ref _displayB, _bMobColour, pillW, scale)) SaveSettings();
            ImGui.SameLine(0, 4f * scale);
            if (DrawRankDotToggle("S", ref _displayS, _sMobColour, pillW, scale)) SaveSettings();
            ImGuiUtil.ImGui_HoveredToolTip(zh ? "点击切换地图上显示的 A / B / S 刷新点" : "Toggle spawn point visibility by rank");
        }

        private static bool DrawRankDotToggle(string rank, ref bool enabled, Vector4 dotColor, float width, float scale)
        {
            var h = MathF.Max(20f * scale, ImGui.GetFrameHeight() - 2f * scale);
            var clicked = new TrainTheme(enabled ? TrainButtonTone.Action : TrainButtonTone.Ghost).Button($"##SpPill{rank}", new Vector2(width, h));
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var draw = ImGui.GetWindowDrawList();
            if (enabled)
                draw.AddRect(min, max, ImGui.ColorConvertFloat4ToU32(dotColor with { W = 0.72f }), 4f * scale);
            var cy = (min.Y + max.Y) * 0.5f;
            var dotCol = enabled ? dotColor with { W = 1f } : TrainTheme.Color(ImGuiCol.TextDisabled) with { W = 0.55f };
            draw.AddCircleFilled(new Vector2(min.X + 9f * scale, cy), 3.3f * scale, ImGui.ColorConvertFloat4ToU32(dotCol));
            var textSize = ImGui.CalcTextSize(rank);
            var textCol = enabled ? TrainTheme.Color(ImGuiCol.Text) : TrainTheme.Color(ImGuiCol.TextDisabled);
            draw.AddText(new Vector2(min.X + 16f * scale, cy - textSize.Y * 0.5f), ImGui.ColorConvertFloat4ToU32(textCol), rank);
            if (clicked) enabled = !enabled;
            return clicked;
        }

        private void DrawOptionsTabs(float scale)
        {
            var zh = IsChineseUi;
            var tabs = new (int Id, string Label)[]
            {
                (0, GuiResources.MapGuiText["GeneralTab"]),
                (1, zh ? "外观" : GuiResources.MapGuiText["VisualsTab"]),
                (2, GuiResources.MapGuiText["NotificationTab"]),
                (3, GuiResources.MapGuiText["StatsTab"]),
                (4, zh ? "更多" : "More"),
            };

            for (int i = 0; i < tabs.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, 6f * scale);
                if (TrainTheme.UnderlineTab(tabs[i].Label, _activeOptionsTab == tabs[i].Id, scale))
                    _activeOptionsTab = tabs[i].Id;
            }
            ImGui.Separator();

            switch (_activeOptionsTab)
            {
                case 1:
                    DrawVisualsOptionsTab(scale, zh);
                    break;
                case 2:
                    DrawNotificationOptionsTab(scale, zh);
                    break;
                case 3:
                    DrawStatsOptionsTab(scale, zh);
                    break;
                case 4:
                    DrawMoreOptionsTab(scale, zh);
                    break;
                default:
                    DrawGeneralOptionsTab(scale, zh);
                    break;
            }
        }

        private void DrawGeneralOptionsTab(float scale, bool zh)
        {
            // Section 1: Zone & World text overlay controls (2 clean, non-clipped rows).
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 3) * scale);
            if (ImGui.BeginTable("##GeneralOverlayLabels", 5, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH))
            {
                ImGui.TableSetupColumn("Toggle", ImGuiTableColumnFlags.WidthFixed, 92f * scale);
                ImGui.TableSetupColumn("PosX", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("PosY", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("MainCol", ImGuiTableColumnFlags.WidthFixed, 66f * scale);
                ImGui.TableSetupColumn("AltCol", ImGuiTableColumnFlags.WidthFixed, 96f * scale);

                // Row 1: Zone Name
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Checkbox(GuiResources.MapGuiText["ZoneNameCheckbox"], ref _showZoneName);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["ZoneNameCheckboxToolTip"]);

                ImGui.TableSetColumnIndex(1);
                ImGui.SetNextItemWidth(-1f);
                ImGui.DragFloat("##ZoneX", ref _zoneInfoPosXPercentage, 0.1f, 0f, 100f, "X %.1f%%", ImGuiSliderFlags.NoRoundToFormat);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["DragWidgetToolTip"]);

                ImGui.TableSetColumnIndex(2);
                ImGui.SetNextItemWidth(-1f);
                ImGui.DragFloat("##ZoneY", ref _zoneInfoPosYPercentage, 0.1f, 0f, 100f, "Y %.1f%%", ImGuiSliderFlags.NoRoundToFormat);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["DragWidgetToolTip"]);

                ImGui.TableSetColumnIndex(3);
                ImGui.ColorEdit4($"{GuiResources.MapGuiText["ColourLabel"]}##Zone", ref _zoneTextColour,
                    ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel);

                ImGui.TableSetColumnIndex(4);
                ImGui.ColorEdit4($"{(zh ? "替换" : GuiResources.MapGuiText["AlternateColourLabel"])}##Zone", ref _zoneTextColourAlt,
                    ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel);
                ImGui.SameLine(0, 3f * scale);
                ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["AlternateColourToolTip"]);

                // Row 2: World Name
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Checkbox(GuiResources.MapGuiText["WorldNameCheckbox"], ref _showWorldName);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["WorldNameCheckboxToolTip"]);

                ImGui.TableSetColumnIndex(1);
                ImGui.SetNextItemWidth(-1f);
                ImGui.DragFloat("##WorldX", ref _worldInfoPosXPercentage, 0.1f, 0f, 100f, "X %.1f%%", ImGuiSliderFlags.NoRoundToFormat);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["DragWidgetToolTip"]);

                ImGui.TableSetColumnIndex(2);
                ImGui.SetNextItemWidth(-1f);
                ImGui.DragFloat("##WorldY", ref _worldInfoPosYPercentage, 0.1f, 0f, 100f, "Y %.1f%%", ImGuiSliderFlags.NoRoundToFormat);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["DragWidgetToolTip"]);

                ImGui.TableSetColumnIndex(3);
                ImGui.ColorEdit4($"{GuiResources.MapGuiText["ColourLabel"]}##World", ref _worldTextColour,
                    ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel);

                ImGui.TableSetColumnIndex(4);
                ImGui.ColorEdit4($"{(zh ? "替换" : GuiResources.MapGuiText["AlternateColourLabel"])}##World", ref _worldTextColourAlt,
                    ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel);
                ImGui.SameLine(0, 3f * scale);
                ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["AlternateColourToolTip"]);

                ImGui.EndTable();
            }
            ImGui.PopStyleVar();

            ImGui.Separator();

            // Section 2: Compact single-row window size + bg color + opacity sliders (Presets live cleanly in "More").
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(6, 3) * scale);
            if (ImGui.BeginTable("##GeneralWindowSection", 2, ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("Sizes", ImGuiTableColumnFlags.WidthStretch, 0.85f);
                ImGui.TableSetupColumn("Opacity", ImGuiTableColumnFlags.WidthStretch, 1.15f);
                ImGui.TableNextRow();

                ImGui.TableSetColumnIndex(0);
                var inputW = 54f * scale;
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(GuiResources.MapGuiText["WindowSize"]);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["WindowSizeToolTip"]);
                ImGui.SameLine(0, 6f * scale);
                ImGui.SetNextItemWidth(inputW);
                if (ImGui.InputInt("##CurrentWinSize", ref _currentWindowSize, 0))
                    _currentWindowSize = Math.Clamp(_currentWindowSize, 512, 2048);
                ImGui.SameLine(0, 6f * scale);
                ImGui.ColorEdit4(zh ? "底色##WindowColour" : "Bg##WindowColour", ref _mapWindowColour,
                    ImGuiColorEditFlags.PickerHueWheel | ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha);
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["WindowColourToolTip"]);

                ImGui.TableSetColumnIndex(1);
                var sliderW = MathF.Max(70f * scale, (ImGui.GetContentRegionAvail().X - 6f * scale) * 0.5f);
                ImGui.SetNextItemWidth(sliderW);
                ImGui.SliderFloat("##MapOpacitySlider", ref _mapImageOpacityAsPercentage, 0f, 100f,
                    $"{(zh ? "底图" : GuiResources.MapGuiText["MapOpacityLabel"])} %.0f%%");
                ImGui.SameLine(0, 6f * scale);
                ImGui.SetNextItemWidth(sliderW);
                ImGui.SliderFloat("##WinOpacitySlider", ref _mapWindowOpacityAsPercentage, 0f, 100f,
                    $"{(zh ? "窗口" : GuiResources.MapGuiText["WindowOpacity"])} %.0f%%");

                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
        }

        private void DrawVisualsOptionsTab(float scale, bool zh)
        {
            if (!ImGui.BeginTabBar("VisualsSubBar")) return;

            if (ImGui.BeginTabItem(GuiResources.MapGuiText["ColoursTab"]))
            {
                DrawVisualColoursSubTab(scale, zh);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(GuiResources.MapGuiText["SizingTab"]))
            {
                DrawVisualSizingSubTab(scale, zh);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        private void DrawVisualColoursSubTab(float scale, bool zh)
        {
            const ImGuiColorEditFlags pickerFlags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel;

            // Group 1: Per-rank mob marker colors (B blue, A green, S yellow, SS purple, SS minion light purple).
            if (ImGui.Checkbox(zh ? "找怪按等级分色（默认）" : "Color mobs by rank (default)", ref _useRankMobColours))
                SaveSettings();
            ImGuiUtil.ImGui_HoveredToolTip(zh
                ? "默认：B怪蓝色、A怪绿色、S怪黄色、SS怪紫色、SS前置淡紫色；取消勾选则全部使用统一颜色。"
                : "Default: B blue, A green, S yellow, SS purple, SS minion light purple.");

            var resetLabel = zh ? "恢复默认配色" : "Reset Palette";
            var resetWidth = ImGui.CalcTextSize(resetLabel).X + 16f * scale;
            ImGui.SameLine(0, 8f * scale);
            var resetRight = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            if (resetRight - resetWidth > ImGui.GetCursorPosX())
                ImGui.SetCursorPosX(resetRight - resetWidth);
            if (new TrainTheme(TrainButtonTone.Neutral).Button($"{resetLabel}##ResetRankColours"))
            {
                ResetMobRankColours();
                SaveSettings();
            }

            if (_useRankMobColours)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(3, 2) * scale);
                if (ImGui.BeginTable("##RankMobColourRow", 5, ImGuiTableFlags.SizingStretchSame))
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    if (ImGui.ColorEdit4(zh ? "B怪##RankBCol" : "B##RankBCol", ref _bMobColour, pickerFlags)) SaveSettings();

                    ImGui.TableSetColumnIndex(1);
                    if (ImGui.ColorEdit4(zh ? "A怪##RankACol" : "A##RankACol", ref _aMobColour, pickerFlags)) SaveSettings();

                    ImGui.TableSetColumnIndex(2);
                    if (ImGui.ColorEdit4(zh ? "S怪##RankSCol" : "S##RankSCol", ref _sMobColour, pickerFlags)) SaveSettings();

                    ImGui.TableSetColumnIndex(3);
                    if (ImGui.ColorEdit4(zh ? "SS怪##RankSSCol" : "SS##RankSSCol", ref _ssMobColour, pickerFlags)) SaveSettings();

                    ImGui.TableSetColumnIndex(4);
                    if (ImGui.ColorEdit4(zh ? "SS前置##RankSSMinionCol" : "SS-M##RankSSMinionCol", ref _ssMinionMobColour, pickerFlags)) SaveSettings();

                    ImGui.EndTable();
                }
                ImGui.PopStyleVar();
            }
            else
            {
                if (ImGui.ColorEdit4(GuiResources.MapGuiText["MobIcon"], ref _mobColour, pickerFlags)) SaveSettings();
            }

            ImGui.Separator();

            // Group 2: Radar & map elements (3 evenly balanced columns, 2 rows).
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 3) * scale);
            if (ImGui.BeginTable("##RadarElementColours", 3, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.ColorEdit4(zh ? "刷新点##SpawnPointCol" : GuiResources.MapGuiText["SpawnPoint"], ref _spawnPointColour, pickerFlags)) SaveSettings();
                if (_spawnPointColour != HighConstrastRedPurple)
                {
                    ImGui.SameLine(0, 4f * scale);
                    if (new TrainTheme(TrainButtonTone.Ghost).Button(zh ? "高对比##HighContrastSp" : "Hi-C##HighContrastSp"))
                    {
                        _spawnPointColour = HighConstrastRedPurple;
                        SaveSettings();
                    }
                    ImGuiUtil.ImGui_HoveredToolTip(zh ? "将刷新点切换为高对比度玫红色" : "Switch spawn points to high-contrast magenta");
                }

                ImGui.TableSetColumnIndex(1);
                if (ImGui.ColorEdit4(GuiResources.MapGuiText["PlayerIcon"], ref _playerIconColour, pickerFlags)) SaveSettings();

                ImGui.TableSetColumnIndex(2);
                if (ImGui.ColorEdit4(GuiResources.MapGuiText["PlayerBackground"], ref _playerIconBackgroundColour, pickerFlags)) SaveSettings();
                ImGui.SameLine(0, 3f * scale);
                ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["PlayerBackgroundToolTip"]);

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.ColorEdit4(GuiResources.MapGuiText["DetectionCircleColourPicker"], ref _detectionCircleColour, pickerFlags)) SaveSettings();

                ImGui.TableSetColumnIndex(1);
                if (ImGui.ColorEdit4(GuiResources.MapGuiText["DirectionLineColourPicker"], ref _directionLineColour, pickerFlags)) SaveSettings();

                ImGui.TableSetColumnIndex(2);
                if (ImGui.ColorEdit4(zh ? "移动轨迹" : "Player Path", ref _playerPathColour, pickerFlags)) SaveSettings();
                ImGui.SameLine(0, 3f * scale);
                ImGuiUtil.ImGui_HelpMarker(zh ? "将不透明度（A）设为 0 即可隐藏。" : "Set alpha (A) to 0 to hide.");

                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
        }

        private void DrawVisualSizingSubTab(float scale, bool zh)
        {
            var numW = 54f * scale;
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 3) * scale);
            if (ImGui.BeginTable("##VisualSizingTable", 3, ImGuiTableFlags.SizingStretchSame))
            {
                void Metric(string label, ref float value, float min, float max, string tooltip, string id)
                {
                    ImGui.SetNextItemWidth(numW);
                    ImGui.DragFloat($"##{id}", ref value, 0.05f, min, max, "%.2f");
                    ImGui.SameLine(0, 5f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(label);
                    ImGuiUtil.ImGui_HoveredToolTip(tooltip);
                }

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                Metric(GuiResources.MapGuiText["AllModifier"], ref _allRadiusModifier, 0.2f, 5f, GuiResources.MapGuiText["AllModifierToolTip"], "AllMod");
                ImGui.TableSetColumnIndex(1);
                Metric(GuiResources.MapGuiText["MobModifier"], ref _mobIconRadiusModifier, 0.3f, 6f, GuiResources.MapGuiText["MobModifierToolTip"], "MobMod");
                ImGui.TableSetColumnIndex(2);
                Metric(GuiResources.MapGuiText["SpawnPointModifier"], ref _spawnPointRadiusModifier, 0.2f, 5f, GuiResources.MapGuiText["SpawnPointToolTip"], "SpMod");

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                Metric(GuiResources.MapGuiText["PlayerModifier"], ref _playerIconRadiusModifier, 0.2f, 5f, GuiResources.MapGuiText["PlayerModifierToolTip"], "PlayerMod");
                ImGui.TableSetColumnIndex(1);
                Metric(GuiResources.MapGuiText["DetectionCircleModifier"], ref _detectionCircleModifier, 0.2f, 5f, GuiResources.MapGuiText["DetectionCircleModifierToolTip"], "DetMod");
                ImGui.TableSetColumnIndex(2);
                Metric(GuiResources.MapGuiText["DetectionCircleThickness"], ref _detectionCircleThickness, 0.5f, 10f, GuiResources.MapGuiText["DetectionCircleThicknessToolTip"], "DetThick");

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                Metric(GuiResources.MapGuiText["DirectionLineThickness"], ref _directionLineThickness, 0.5f, 10f, GuiResources.MapGuiText["DirectionLineThicknessToolTip"], "DirThick");
                ImGui.TableSetColumnIndex(1);
                ImGui.TextDisabled(zh ? "拖拽或双击输入" : "Drag / double-click");
                ImGui.TableSetColumnIndex(2);
                if (new TrainTheme(TrainButtonTone.Neutral).Button($"{GuiResources.MapGuiText["ResetButton"]}##ResetSizing", new Vector2(-1, 0)))
                {
                    _allRadiusModifier = 1.0f;
                    _mobIconRadiusModifier = 2f;
                    _spawnPointRadiusModifier = 1.0f;
                    _playerIconRadiusModifier = 1f;
                    _detectionCircleModifier = 1.0f;
                    _detectionCircleThickness = 3f;
                    _directionLineThickness = 3f;
                    SaveSettings();
                }
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["ResetButtonToolTip"]);

                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
        }

        private void DrawNotificationOptionsTab(float scale, bool zh)
        {
            if (!ImGui.BeginTabBar("NotificationsSubBar")) return;

            if (ImGui.BeginTabItem(" A "))
            {
                DrawRankNotificationSubTab(scale, zh, "A", ref _chatAMessage, ref _chatAEnabled, ref _ttsAMessage, ref _ttsAEnabled, ref _flyTxtAEnabled, ref _pointToARank);
                _configuration.PointToARank = _pointToARank;
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(" B "))
            {
                DrawRankNotificationSubTab(scale, zh, "B", ref _chatBMessage, ref _chatBEnabled, ref _ttsBMessage, ref _ttsBEnabled, ref _flyTxtBEnabled, ref _pointToBRank);
                _configuration.PointToBRank = _pointToBRank;
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(" S / SS "))
            {
                DrawRankNotificationSubTab(scale, zh, "S", ref _chatSMessage, ref _chatSEnabled, ref _ttsSMessage, ref _ttsSEnabled, ref _flyTxtSEnabled, ref _pointToSRank);
                _configuration.PointToSRank = _pointToSRank;
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(zh ? "语音与指针" : GuiResources.MapGuiText["SettingsTab"]))
            {
                DrawNotificationSettingsSubTab(scale, zh);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(GuiResources.MapGuiText["AvailableTagsTab"]))
            {
                ImGui.TextDisabled($"{GuiResources.MapGuiText["AvailableTagsTab"]}");
                ImGui.SameLine(0, 4f * scale);
                ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["AvailableTagsToolTip"]);
                var tags =
                    "狩猎标签：<flag> <name> <rank> <hpp>\n" +
                    "图标标签：<goldstar> <silverstar> <warning> <nocircle> <controllerbutton0> <controllerbutton1> " +
                    "<priorityworld> <elementallevel> <exclamationrectangle> <notoriousmonster> <alarm> <fanfestival>";
                ImGui.InputTextMultiline("##CosmeticTagInfo", ref tags, 500,
                    new Vector2(-1f, 68f * scale), ImGuiInputTextFlags.ReadOnly);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        private void DrawRankNotificationSubTab(
            float scale,
            bool zh,
            string rankId,
            ref string chatMessage,
            ref bool chatEnabled,
            ref string ttsMessage,
            ref bool ttsEnabled,
            ref bool flyTextEnabled,
            ref bool pointerEnabled)
        {
            var labelW = 66f * scale;
            var rightReserve = ImGui.GetFrameHeight() + 26f * scale;
            var inputW = MathF.Max(120f * scale, ImGui.GetContentRegionAvail().X - labelW - rightReserve);

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(zh ? "聊天播报" : GuiResources.MapGuiText["ChatMessageLabel"]);
            ImGui.SameLine(labelW);
            ImGui.SetNextItemWidth(inputW);
            ImGui.InputText($"##ChatMsg{rankId}", ref chatMessage, (int)_inputTextMaxLength);
            ImGui.SameLine(0, 5f * scale);
            ImGui.Checkbox($"##ChatEn{rankId}", ref chatEnabled);
            ImGui.SameLine(0, 4f * scale);
            ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["ChatMessageLabelToolTip"]);

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(zh ? "语音播报" : GuiResources.MapGuiText["TTSMessageLabel"]);
            ImGui.SameLine(labelW);
            ImGui.SetNextItemWidth(inputW);
            ImGui.InputText($"##TtsMsg{rankId}", ref ttsMessage, (int)_inputTextMaxLength);
            ImGui.SameLine(0, 5f * scale);
            ImGui.Checkbox($"##TtsEn{rankId}", ref ttsEnabled);
            ImGui.SameLine(0, 4f * scale);
            ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["TTSMessageLabelToolTip"]);

            ImGui.Checkbox($"{(zh ? "屏幕浮动通知" : "FlyText")}##Fly{rankId}", ref flyTextEnabled);
            ImGui.SameLine(0, 4f * scale);
            ImGuiUtil.ImGui_HelpMarker(GuiResources.MapGuiText["FlyTextToolTip"]);
            ImGui.SameLine(0, 14f * scale);
            ImGui.Checkbox($"{GuiResources.MapGuiText["VisualHelpLabel"]}##Ptr{rankId}", ref pointerEnabled);
            ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["VisualHelpToolTip"]);
        }

        private void DrawNotificationSettingsSubTab(float scale, bool zh)
        {
            if (ImGui.BeginTable("##NotifSettingsTbl", 2, ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, 84f * scale);
                ImGui.TableSetupColumn("Control", ImGuiTableColumnFlags.WidthStretch);

                var tts = _huntManager.EnsureTts();
                if (tts != null)
                {
                    if (!_voiceListLoaded)
                    {
                        _voiceListLoaded = true;
                        try
                        {
                            var voiceList = tts.GetInstalledVoices();
                            _cachedVoiceNames = new string[voiceList.Count];
                            for (int i = 0; i < voiceList.Count; i++)
                                _cachedVoiceNames[i] = voiceList[i].VoiceInfo.Name;
                            if (string.IsNullOrEmpty(_ttsVoiceName) || Array.IndexOf(_cachedVoiceNames, _ttsVoiceName) < 0)
                            {
                                _ttsVoiceName = tts.Voice.Name;
                                _huntManager.TTSName = _ttsVoiceName;
                            }
                            else
                            {
                                tts.SelectVoice(_ttsVoiceName);
                            }
                        }
                        catch
                        {
                            _cachedVoiceNames = Array.Empty<string>();
                        }
                    }
                    var listOfVoiceNames = _cachedVoiceNames ?? Array.Empty<string>();
                    var itemPos = Array.IndexOf(listOfVoiceNames, _ttsVoiceName);

                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(GuiResources.MapGuiText["SelectVoiceLabel"]);
                    ImGui.TableSetColumnIndex(1);
                    ImGui.SetNextItemWidth(-1f);
                    if (listOfVoiceNames.Length > 0 &&
                        ImGui.Combo("##TTSVoiceCombo", ref itemPos, listOfVoiceNames, listOfVoiceNames.Length) && itemPos >= 0)
                    {
                        tts.SelectVoice(listOfVoiceNames[itemPos]);
                        _ttsVoiceName = listOfVoiceNames[itemPos];
                        _huntManager.TTSName = _ttsVoiceName;
                    }

                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(GuiResources.MapGuiText["VoiceVolumeLabel"]);
                    ImGui.TableSetColumnIndex(1);
                    var testLabel = GuiResources.MapGuiText["VoiceTestButton"];
                    var testW = ImGui.CalcTextSize(testLabel).X + 16f * scale;
                    ImGui.SetNextItemWidth(MathF.Max(80f * scale, ImGui.GetContentRegionAvail().X - testW - 6f * scale));
                    if (ImGui.SliderInt("##TTSVoiceVol", ref _ttsVoiceVolume, 0, 100, "%d%%"))
                    {
                        _ttsVoiceVolume = Math.Clamp(_ttsVoiceVolume, 0, 100);
                        tts.Volume = _ttsVoiceVolume;
                        _huntManager.TTSVolume = _ttsVoiceVolume;
                    }
                    ImGui.SameLine(0, 6f * scale);
                    if (new TrainTheme(TrainButtonTone.Row).Button(testLabel, new Vector2(testW, 0)))
                    {
                        try
                        {
                            var tempTTS = new SpeechSynthesizer();
                            if (!string.IsNullOrWhiteSpace(_huntManager.TTSName))
                            {
                                try { tempTTS.SelectVoice(_huntManager.TTSName); }
                                catch (ArgumentException) { _huntManager.TTSName = _ttsVoiceName = tempTTS.Voice.Name; }
                            }
                            tempTTS.Volume = Math.Clamp(_huntManager.TTSVolume, 0, 100);
                            tempTTS.SpeakCompleted += (_, _) => tempTTS.Dispose();
                            tempTTS.SpeakAsync($"{tempTTS.Voice.Name}");
                        }
                        catch (Exception ex)
                        {
                            PluginLog.Warning(ex, "Could not preview TTS voice");
                        }
                    }
                }

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(GuiResources.MapGuiText["PointerSizeLabel"]);
                ImGui.TableSetColumnIndex(1);
                ImGui.SetNextItemWidth(110f * scale);
                if (ImGui.DragFloat("##DiamondPtrSize", ref _diamondModifier, 0.02f, 0.5f, 10f, "%.2f"))
                    _configuration.PointerDiamondSizeModifier = _diamondModifier;
                ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["PointerSizeToolTip"]);

                ImGui.EndTable();
            }
        }

        private void DrawStatsOptionsTab(float scale, bool zh)
        {
            ImGui.TextDisabled(GuiResources.MapGuiText["StatsTabMessage"]);
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(5, 4) * scale);
            if (ImGui.BeginTable("##HuntStatsGrid", 3, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow();
                DrawStatCell(0, "S / SS", _configuration.SFoundCount, _sMobColour, scale);
                DrawStatCell(1, "A 怪", _configuration.AFoundCount, _aMobColour, scale);
                DrawStatCell(2, "B 怪", _configuration.BFoundCount, _bMobColour, scale);
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
        }

        private static void DrawStatCell(int column, string rankLabel, int count, Vector4 accent, float scale)
        {
            ImGui.TableSetColumnIndex(column);
            var cardW = ImGui.GetContentRegionAvail().X;
            var cardH = 40f * scale;
            var min = ImGui.GetCursorScreenPos();
            var max = min + new Vector2(cardW, cardH);
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(min, max, ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.ChildBg) with { W = 0.72f }), 5f * scale);
            draw.AddRect(min, max, ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.Border) with { W = 0.45f }), 5f * scale);
            var dotCenter = new Vector2(min.X + 12f * scale, (min.Y + max.Y) * 0.5f);
            draw.AddCircleFilled(dotCenter, 4.5f * scale, ImGui.ColorConvertFloat4ToU32(accent with { W = 1f }));
            draw.AddText(new Vector2(min.X + 22f * scale, min.Y + 4f * scale), ImGui.GetColorU32(ImGuiCol.TextDisabled), rankLabel);
            draw.AddText(new Vector2(min.X + 22f * scale, min.Y + 19f * scale), ImGui.GetColorU32(ImGuiCol.Text), $"{count:N0}");
            ImGui.Dummy(new Vector2(cardW, cardH));
        }

        private void DrawMoreOptionsTab(float scale, bool zh)
        {
            var neutral = new TrainTheme(TrainButtonTone.Neutral);
            var rowBtn = new TrainTheme(TrainButtonTone.Row);

            // Section 1: Window Presets (relocated from General to keep the main panel compact)
            TrainTheme.DrawSectionHeader(zh ? "窗口预设" : "Window Presets", scale, "/hh1 · /hh2");
            var inputW = 54f * scale;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(GuiResources.MapGuiText["PresetOne"]);
            ImGui.SameLine(0, 6f * scale);
            ImGui.SetNextItemWidth(inputW);
            if (ImGui.InputInt("##Preset1Size", ref _presetOneWindowSize, 0))
                _presetOneWindowSize = Math.Clamp(_presetOneWindowSize, 512, 2048);
            ImGui.SameLine(0, 4f * scale);
            if (rowBtn.Button($"{GuiResources.MapGuiText["SaveButton"]}##SaveP1")) SavePreset(1);
            ImGui.SameLine(0, 4f * scale);
            if (neutral.Button(zh ? "应用##ApplyP1" : "Use##ApplyP1")) ApplyPreset(1);

            ImGui.SameLine(0, 12f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(GuiResources.MapGuiText["PresetTwo"]);
            ImGui.SameLine(0, 6f * scale);
            ImGui.SetNextItemWidth(inputW);
            if (ImGui.InputInt("##Preset2Size", ref _presetTwoWindowSize, 0))
                _presetTwoWindowSize = Math.Clamp(_presetTwoWindowSize, 512, 2048);
            ImGui.SameLine(0, 4f * scale);
            if (rowBtn.Button($"{GuiResources.MapGuiText["SaveButton"]}##SaveP2")) SavePreset(2);
            ImGui.SameLine(0, 4f * scale);
            if (neutral.Button(zh ? "应用##ApplyP2" : "Use##ApplyP2")) ApplyPreset(2);

            ImGui.Spacing();

            // Section 2: Advanced / auxiliary tools
            TrainTheme.DrawSectionHeader(zh ? "进阶工具与数据" : "Advanced Tools & Data", scale);
            if (ToggleCounterWindow != null)
            {
                if (neutral.Button(zh ? "计数窗 (/hhc)" : "Counter (/hhc)")) ToggleCounterWindow();
                ImGui.SameLine(0, 6f * scale);
            }
            if (ToggleSpawnPointWindow != null)
            {
                if (neutral.Button(zh ? "刷新点采集 (/hhr)" : "Spawn Recorder (/hhr)")) ToggleSpawnPointWindow();
                ImGui.SameLine(0, 6f * scale);
            }
            if (neutral.Button(GuiResources.MapGuiText["LoadedHuntDataButton"]))
                _showDatabaseListWindow = !_showDatabaseListWindow;
            ImGuiUtil.ImGui_HoveredToolTip(GuiResources.MapGuiText["LoadedHuntDataButtonToolTip"]);

            ImGui.SameLine(0, 6f * scale);
            if (neutral.Button(MapImageText("底图缓存", "Map Cache")))
                _showMapImageStatus = true;

            ImGui.Spacing();

            // Section 3: Language & links
            var languages = GuiResources.GetAvailableLanguages();
            var languageNames = Array.ConvertAll(languages, GuiResources.LanguageDisplayName);
            var index = Array.IndexOf(languages, _guiLanguage);

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(zh ? "语言" : "Lang");
            ImGui.SameLine(0, 6f * scale);
            ImGui.SetNextItemWidth(116f * scale);
            if (ImGui.Combo("##LanguageSelection", ref index, languageNames, languageNames.Length) && index >= 0)
                _guiLanguage = languages[index];
            ImGui.SameLine(0, 4f * scale);
            if (rowBtn.Button(zh ? "应用##ApplyLang" : "Apply##ApplyLang"))
                GuiResources.LoadGuiText(_guiLanguage);

            ImGui.SameLine(0, 10f * scale);
            GimmeMoney.GimmeMoney.drawDonoButton();
            ImGui.SameLine(0, 4f * scale);
            if (new TrainTheme(TrainButtonTone.Ghost).Button(zh ? "GitHub 翻译" : "Translate"))
                OpenExternalUrl(Constants.translateUrl);
            ImGui.SameLine(0, 4f * scale);
            if (new TrainTheme(TrainButtonTone.Ghost).Button("Crowdin"))
                OpenExternalUrl(Constants.translateUrlCrowdIn);
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                PluginLog.Warning(ex, "Could not open external url: {Url}", url);
            }
        }
    }
}
