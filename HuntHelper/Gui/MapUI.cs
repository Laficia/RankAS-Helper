using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;
using HuntHelper.Managers.MapData.Models;
using HuntHelper.Managers.NewExpansion;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui
{
    partial class MapUI : IDisposable
    {
        private readonly Configuration _configuration;

        private readonly IClientState _clientState;
        private readonly IPlayerState _playerState;
        private readonly IObjectTable _objectTable;
        private readonly List<IBattleNpc> _nearbyMobs = new();
        private long _nextMapTextureKeepAliveMs;
        private long _nextMobScanMs;
        private string[]? _cachedVoiceNames;
        private bool _voiceListLoaded;
        private readonly HuntManager _huntManager;
        private readonly MapDataManager _mapDataManager;
        private readonly IGameGui _gameGui;

        private string _territoryName;
        private string WorldName => _playerState.CurrentWorld.ValueNullable?.Name.ToString() ?? "未知服务器";
        private uint _territoryId;

        //used for combo box for language selection window
        private string _guiLanguage = GuiResources.Language;
        private static bool IsChineseUi => GuiResources.Language == "simplified chinese";

        private float _bottomPanelHeight = 200f * ImGuiHelpers.GlobalScale;

        //base icon sizes - based on coord size? - not customizable
        private float _mobIconRadius;
        private float _playerIconRadius;
        private float _spawnPointIconRadius;

        #region  User Customisable stuff - load and save to config

        //map opacity - should be between 0-100f;
        private float _mapImageOpacityAsPercentage = 100f;

        // icon colours
        private Vector4 _spawnPointColour = new Vector4(0.24706f, 0.309804f, 0.741176f, 1); //purty blue
        private static Vector4 HighConstrastRedPurple = new Vector4(1f, 0f, 127f / 255f, 1f); // high contrast recommended colour for spawn points
        private Vector4 _mobColour = new Vector4(0.4f, 1f, 0.567f, 1f); //green (legacy fallback)
        private bool _useRankMobColours = true;
        private Vector4 _bMobColour = HuntMobMarkerPalette.DefaultBMobColour;
        private Vector4 _aMobColour = HuntMobMarkerPalette.DefaultAMobColour;
        private Vector4 _sMobColour = HuntMobMarkerPalette.DefaultSMobColour;
        private Vector4 _ssMobColour = HuntMobMarkerPalette.DefaultSSMobColour;
        private Vector4 _ssMinionMobColour = HuntMobMarkerPalette.DefaultSSMinionMobColour;
        private Vector4 _playerIconColour = new Vector4(0f, 0f, 0f, 1f); //black
        private Vector4 _playerIconBackgroundColour = new Vector4(0.117647f, 0.5647f, 1f, 0.7f); //blue
        private Vector4 _directionLineColour = new Vector4(1f, 0.3f, 0.3f, 1f); //redish
        private Vector4 _detectionCircleColour = new Vector4(1f, 1f, 0f, 1f); //goldish
        private Vector4 _playerPathColour = new Vector4(0.117647f, 0.5647f, 1f, 0.4f); //blue
        // icon radius sizes
        private float _allRadiusModifier = 1.0f;
        private float _mobIconRadiusModifier = 2f;
        private float _spawnPointRadiusModifier = 1.0f;
        private float _playerIconRadiusModifier = 1f;
        private float _detectionCircleModifier = 1.0f;
        // mouseover distance modifier for mob icon tooltips
        private float _mouseOverDistanceModifier = 2.5f;
        // icon-related thickness
        private float _detectionCircleThickness = 3f;
        private float _directionLineThickness = 3f;

        // on-screen text positions and colours
        private float _zoneInfoPosXPercentage = 3.5f;
        private float _zoneInfoPosYPercentage = 11.1f;
        private float _worldInfoPosXPercentage = 0.45f;
        private float _worldInfoPosYPercentage = 8.3f;
        // text colour
        private Vector4 _zoneTextColour = new Vector4(0.282353f, 0.76863f, 0.69412f, 1f); //blue-greenish
        private Vector4 _zoneTextColourAlt = new Vector4(0, 0.4353f, 0.36863f, 1f); //same but darker
        private Vector4 _worldTextColour = new Vector4(0.77255f, 0.3412f, 0.612f, 1f); //purply
        private Vector4 _worldTextColourAlt = new Vector4(0.51765f, 0, 0.3294f, 1f); //same but darker

        //checkbox bools
        private bool _showZoneName = true;
        private bool _showWorldName = true;
        private bool _saveSpawnData = true;
        private bool _useMapImages = true;
        private bool _hasMapImage;
        private bool _mapImagesRequested;
        private bool _showMapImageStatus;
        private bool _mobTooltipShownThisFrame;
        private bool _disposed;

        //initial window position
        private Vector2 _mapWindowPos = new Vector2(25, 25);
        private Vector4 _mapWindowColour = new Vector4(0f, 0f, 0f, 0.2f); //alpha / w value isn't used
        private float _mapWindowOpacityAsPercentage = 20f;
        //window sizes
        private int _currentWindowSize = 512;
        private int _presetOneWindowSize = 512;
        private int _presetTwoWindowSize = 1024;

        //Hunt Window Flag - used for toggling title bar
        private int _huntWindowFlag = (int)(ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoTitleBar);

        //notification stuff
        private string _ttsVoiceName = string.Empty;
        private int _ttsVoiceVolume;
        private string _ttsAMessage = "<rank> Nearby";
        private string _ttsBMessage = "<rank> Nearby";
        private string _ttsSMessage = "<rank> in zone";
        private string _chatAMessage = "FOUND: <name> @ <flag> ---  <rank>  --  <hpp>";
        private string _chatBMessage = "FOUND: <name> @ <flag> ---  <rank>  --  <hpp>";
        private string _chatSMessage = "FOUND: <name> @ <flag> ---  <rank>  --  <hpp>";
        private bool _ttsAEnabled = false;
        private bool _ttsBEnabled = false;
        private bool _ttsSEnabled = true;
        private bool _chatAEnabled = false;
        private bool _chatBEnabled = false;
        private bool _chatSEnabled = true;
        private bool _flyTxtAEnabled = true;
        private bool _flyTxtBEnabled = true;
        private bool _flyTxtSEnabled = true;
        private bool _pointToARank = true;
        private bool _pointToBRank = true;
        private bool _pointToSRank = true;

        private float _diamondModifier = 2f;


        private bool _enableBackgroundScan = false;

        //window bools
        private bool _showOptionsWindow = true;
        private bool _displayA = true;
        private bool _displayB = true;
        private bool _displayS = true;
        #endregion

        private float _mapZoneScale = 100; //default to 100 as thats most common for hunt zones

        public float MapZoneMaxCoord => MapHelpers.MapScaleToMaxCoord(_mapZoneScale);
        
        private uint Instance => MapHelpers.CurrentInstance;

        public float SingleCoordSize => ImGui.GetWindowSize().X / MapZoneMaxCoord;
        //message input lengths
        private uint _inputTextMaxLength = 300;
        private readonly Vector4 _defaultTextColour = Vector4.One; //white

        //window bools      
        private bool _showDatabaseListWindow = false;

        private bool _focusMapOnOpen;
        internal bool MapVisible
        {
            get => _configuration.MapWindowVisible;
            set
            {
                _configuration.MapWindowVisible = value;
                _focusMapOnOpen = value;
            }
        }

        internal void ToggleWindow() => MapVisible = !MapVisible;

        internal Action? ToggleCounterWindow { get; set; }
        internal Action? ToggleSpawnPointWindow { get; set; }

        public MapUI(Configuration configuration, IClientState clientState, IPlayerState playerState,
            IObjectTable objectTable, HuntManager huntManager,
            MapDataManager mapDataManager, IGameGui gameGui)
        {
            _configuration = configuration;
            MapVisible = false;

            _clientState = clientState;
            _playerState = playerState;
            _objectTable = objectTable;
            _huntManager = huntManager;
            _mapDataManager = mapDataManager;
            _gameGui = gameGui;
            _territoryName = string.Empty;

            ClientState_TerritoryChanged(0);
            _clientState.TerritoryChanged += ClientState_TerritoryChanged;

            LoadSettings();
            CheckMapImageVer();

            if (!_configuration.ughresetdisplaypls)
            {
                _configuration.DisplayA = true;
                _configuration.DisplayB = true;
                _configuration.DisplayS = true;

                _displayA = true;
                _displayB = true;
                _displayS = true;

                _configuration.ughresetdisplaypls = true;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _huntManager.CancelImageDownloads();
            _clientState.TerritoryChanged -= ClientState_TerritoryChanged;
            //_backgroundLoopCancelTokenSource.Cancel();
            //while (!_backgroundLoop.IsCompleted) ;
            //_backgroundLoopCancelTokenSource.Dispose();
            SaveSettings();
        }

        public void Draw()
        {
            if (_disposed) return;
            var imageVersion = _huntManager.UpdateImageDownloads();
            if (imageVersion != null)
            {
                _configuration.MapImagesVer = imageVersion;
                _configuration.Save();
            }
            CheckMapImageVer();
            DrawHuntMapWindow();
            if (MapVisible && _useMapImages && _showMapImageStatus) MapImageDownloadWindow();
        }

        private void DrawMapImage(IDalamudTextureWrap? map)
        {

            ImGui.SetCursorPos(Vector2.Zero);
            if (map == null) return;
            ImGui.Image(map.Handle, ImGui.GetWindowSize(), default,
                new Vector2(1f, 1f), new Vector4(1f, 1f, 1f, _mapImageOpacityAsPercentage / 100));
            ImGui.SetCursorPos(Vector2.Zero);
        }
        private IDalamudTextureWrap? GetMapTexture()
        {
            // These names already match the resource filenames, including on the CN client.
            var map = _mapDataManager.FindMap(_territoryId);
            return map == null ? null : _huntManager.GetMapImage(map.MapName);
        }

        public void DrawHuntMapWindow()
        {
            // load and keep in use regardless of visibility, otherwise ugly flashes black for a fraction when reloading 
            // because it gets disposed internally after 2 secs
            // https://github.com/goatcorp/Dalamud/blob/ee362acf70d47dd30c46da931f55958010fbf502/Dalamud/Interface/Internal/TextureManager.cs#L425
            
            var nowMs = Environment.TickCount64;
            if (!MapVisible)
            {
                // Keep texture warm at most once per second while hidden to prevent black flash on reopen
                // without calling GetMapImage 60-144 times every second.
                if (_useMapImages && nowMs >= _nextMapTextureKeepAliveMs)
                {
                    _nextMapTextureKeepAliveMs = nowMs + 1000;
                    _hasMapImage = GetMapTexture() != null;
                }
                if (_enableBackgroundScan || _huntManager.IsRecordingTrain) UpdateMobInfo(nowMs);
                return;
            }
            var mapImage = _useMapImages ? GetMapTexture() : null;
            _hasMapImage = mapImage != null;
            _nextMapTextureKeepAliveMs = nowMs + 1000;

            var scale = ImGuiHelpers.GlobalScale;
            using var surface = TrainTheme.NativeSurface(scale);
            using var polish = TrainTheme.Polish(scale);
            ImGui.SetNextWindowSize(new Vector2(_currentWindowSize, _currentWindowSize), ImGuiCond.Always);
            ImGui.SetNextWindowSizeConstraints(new Vector2(512, -1), new Vector2(float.MaxValue, -1)); //disable manual resize vertical
            ImGui.SetNextWindowPos(_mapWindowPos, _focusMapOnOpen ? ImGuiCond.Always : ImGuiCond.Appearing);
            if (_focusMapOnOpen)
            {
                ImGui.SetNextWindowCollapsed(false);
                ImGui.SetNextWindowFocus();
                _focusMapOnOpen = false;
            }
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(0, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(_mapWindowColour.X, _mapWindowColour.Y, _mapWindowColour.Z, _mapWindowOpacityAsPercentage / 100f));
            var open = MapVisible;
            var drawOptions = false;
            Vector2 optionsAnchorPos = default;
            Vector2 optionsAnchorSize = default;
            if (ImGui.Begin("狩猎地图###Hunt Helper", ref open, (ImGuiWindowFlags)_huntWindowFlag))
            {
                _currentWindowSize = (int)ImGui.GetWindowSize().X;
                _mapWindowPos = ImGui.GetWindowPos();

                //if custom size not used, use these default sizes - resize with window size
                //radius for mob / spawn point circles - equal to half a map coord size
                _spawnPointIconRadius = _allRadiusModifier * _spawnPointRadiusModifier * (0.25f * SingleCoordSize);
                _mobIconRadius = _allRadiusModifier * _mobIconRadiusModifier * (0.25f * SingleCoordSize);
                _playerIconRadius = _allRadiusModifier * _playerIconRadiusModifier * (0.125f * SingleCoordSize); //default half of mob icon size

                //change height as width changes, to maintain 1:1 ratio. 
                var width = ImGui.GetWindowSize().X;
                ImGui.SetWindowSize(new Vector2(width));
                optionsAnchorPos = ImGui.GetWindowPos();
                optionsAnchorSize = new Vector2(width);

                //=========================================
                //if using images
                //draw images first so they are at the bottom.
                //=========================================
                _mobTooltipShownThisFrame = false;
                if (_useMapImages)
                {
                    DrawMapImage(mapImage);
                }

                //draw player icon and info
                UpdatePlayerInfo();

                //draw spawn points for the current map, if applicable.
                DrawSpawnPoints(_territoryId);

                UpdateMobInfo(nowMs);

                // Compact floating gear toggle in bottom-left corner.
                DrawMapOptionsToggleButton(scale);

                drawOptions = _showOptionsWindow;

                if (_huntManager.ErrorPopUpVisible || _mapDataManager.ErrorPopUpVisible)
                {
                    ImGui.Begin(GuiResources.MapGuiText["ErrorLoadingDataMessage"]);
                    ImGui.TextUnformatted(_huntManager.ErrorMessage);
                    ImGui.TextUnformatted(_mapDataManager.ErrorMessage);
                    ImGui.End();
                }

                // World & zone header capsules (clamped below title bar and prevented from overlapping each other).
                DrawMapLocationBadges(scale);

                // Show map coordinates when mouse is over empty map area (never clashes with mob/button tooltips).
                ShowCoordOnMouseOver();
            }
            ImGui.PopStyleColor();
            ImGui.End();
            ImGui.PopStyleVar(2);

            if (drawOptions)
            {
                DrawOptionsWindow(optionsAnchorPos, optionsAnchorSize);
            }

            if (!open) MapVisible = false;
        }

        private float GetMapContentTop() =>
            (_huntWindowFlag & (int)ImGuiWindowFlags.NoTitleBar) == 0 ? ImGui.GetFrameHeight() : 0f;

        private void DrawMapOptionsToggleButton(float scale)
        {
            var winSize = ImGui.GetWindowSize();
            var buttonSize = new Vector2(28f, 26f) * scale;
            var cursorPos = new Vector2(8f * scale, MathF.Max(GetMapContentTop() + 8f * scale, winSize.Y - buttonSize.Y - 10f * scale));
            ImGui.SetCursorPos(cursorPos);

            var lightNative = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface;
            var bg = _showOptionsWindow
                ? TrainTheme.Color(ImGuiCol.Button) with { W = 0.94f }
                : lightNative ? new Vector4(0.92f, 0.93f, 0.95f, 0.90f) : new Vector4(0.11f, 0.13f, 0.18f, 0.86f);
            var hovered = _showOptionsWindow
                ? TrainTheme.Color(ImGuiCol.ButtonHovered) with { W = 0.98f }
                : lightNative ? new Vector4(0.84f, 0.85f, 0.88f, 0.96f) : new Vector4(0.18f, 0.22f, 0.30f, 0.94f);
            var active = TrainTheme.Color(ImGuiCol.ButtonActive) with { W = 0.98f };
            var border = lightNative && !_showOptionsWindow
                ? new Vector4(0.36f, 0.38f, 0.42f, 0.58f)
                : new Vector4(1f, 1f, 1f, 0.24f);
            var text = lightNative && !_showOptionsWindow
                ? new Vector4(0.24f, 0.19f, 0.15f, 1f)
                : Vector4.One;

            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.PushStyleColor(ImGuiCol.Button, bg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
            ImGui.PushStyleColor(ImGuiCol.Border, border);
            ImGui.PushStyleColor(ImGuiCol.Text, text);
            ImGui.PushFont(UiBuilder.IconFont);
            if (ImGui.Button($"{FontAwesomeIcon.Cog.ToIconString()}##ToggleMapOptions", buttonSize))
            {
                _showOptionsWindow = !_showOptionsWindow;
                SaveSettings();
            }
            ImGui.PopFont();
            ImGui.PopStyleColor(5);
            ImGui.PopStyleVar(2);

            ImGuiUtil.ImGui_HoveredToolTip(IsChineseUi
                ? (_showOptionsWindow ? "收起地图设置" : "展开地图设置")
                : (_showOptionsWindow ? "Hide map options" : "Show map options"));
        }

        private void DrawMapLocationBadges(float scale)
        {
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            var contentTop = GetMapContentTop();
            var margin = 8f * scale;
            var pad = new Vector2(8f, 3.5f) * scale;
            var drawList = ImGui.GetWindowDrawList();

            var showWorld = _showWorldName && !string.IsNullOrWhiteSpace(WorldName);
            var showZone = _showZoneName && !string.IsNullOrWhiteSpace(_territoryName);
            var displayZone = showZone ? $"{_territoryName}{LocInstance()}" : "";

            // When both labels sit together near the same X/Y anchor, render one unified sleek pill.
            if (showWorld && showZone &&
                MathF.Abs(_worldInfoPosXPercentage - _zoneInfoPosXPercentage) <= 3.5f &&
                MathF.Abs(_worldInfoPosYPercentage - _zoneInfoPosYPercentage) <= 6.5f)
            {
                var worldCol = _hasMapImage ? _worldTextColourAlt : _worldTextColour;
                var zoneCol = _hasMapImage ? _zoneTextColourAlt : _zoneTextColour;
                const string sep = " · ";
                var worldSize = ImGui.CalcTextSize(WorldName);
                var sepSize = ImGui.CalcTextSize(sep);
                var zoneSize = ImGui.CalcTextSize(displayZone);
                var boxSize = new Vector2(worldSize.X + sepSize.X + zoneSize.X, MathF.Max(worldSize.Y, zoneSize.Y)) + pad * 2f;
                var localPos = HuntMobMarkerPalette.ClampOverlayPosition(
                    winSize, contentTop, _worldInfoPosXPercentage, MathF.Min(_worldInfoPosYPercentage, _zoneInfoPosYPercentage), boxSize, margin);
                var screenMin = winPos + localPos;
                var screenMax = screenMin + boxSize;
                DrawAdaptivePill(drawList, screenMin, screenMax, worldCol, scale);
                var cursor = screenMin + pad;
                drawList.AddText(cursor, ImGui.ColorConvertFloat4ToU32(worldCol), WorldName);
                cursor.X += worldSize.X;
                var sepCol = (0.2126f * worldCol.X + 0.7152f * worldCol.Y + 0.0722f * worldCol.Z < 0.42f)
                    ? new Vector4(0.32f, 0.29f, 0.26f, 0.80f)
                    : new Vector4(0.75f, 0.78f, 0.85f, 0.60f);
                drawList.AddText(cursor, ImGui.ColorConvertFloat4ToU32(sepCol), sep);
                cursor.X += sepSize.X;
                drawList.AddText(cursor, ImGui.ColorConvertFloat4ToU32(zoneCol), displayZone);
                return;
            }

            Vector2? worldMin = null;
            Vector2? worldMax = null;

            if (showWorld)
            {
                var colour = _hasMapImage ? _worldTextColourAlt : _worldTextColour;
                var textSize = ImGui.CalcTextSize(WorldName);
                var boxSize = textSize + pad * 2f;
                var localPos = HuntMobMarkerPalette.ClampOverlayPosition(
                    winSize, contentTop, _worldInfoPosXPercentage, _worldInfoPosYPercentage, boxSize, margin);
                var screenMin = winPos + localPos;
                var screenMax = screenMin + boxSize;
                DrawAdaptivePill(drawList, screenMin, screenMax, colour, scale);
                drawList.AddText(screenMin + pad, ImGui.ColorConvertFloat4ToU32(colour), WorldName);
                worldMin = localPos;
                worldMax = localPos + boxSize;
            }

            if (showZone)
            {
                var colour = _hasMapImage ? _zoneTextColourAlt : _zoneTextColour;
                var textSize = ImGui.CalcTextSize(displayZone);
                var boxSize = textSize + pad * 2f;
                var localPos = HuntMobMarkerPalette.ClampOverlayPosition(
                    winSize, contentTop, _zoneInfoPosXPercentage, _zoneInfoPosYPercentage, boxSize, margin);

                if (worldMin.HasValue && worldMax.HasValue)
                {
                    var overlapX = localPos.X < worldMax.Value.X + 2f * scale && localPos.X + boxSize.X > worldMin.Value.X - 2f * scale;
                    var overlapY = localPos.Y < worldMax.Value.Y + 3f * scale && localPos.Y + boxSize.Y > worldMin.Value.Y - 3f * scale;
                    if (overlapX && overlapY)
                    {
                        var shiftedY = MathF.Min(worldMax.Value.Y + 4f * scale, winSize.Y - boxSize.Y - margin);
                        localPos = new Vector2(localPos.X, shiftedY);
                    }
                }

                var screenMin = winPos + localPos;
                var screenMax = screenMin + boxSize;
                DrawAdaptivePill(drawList, screenMin, screenMax, colour, scale);
                drawList.AddText(screenMin + pad, ImGui.ColorConvertFloat4ToU32(colour), displayZone);
            }
        }

        private static void DrawAdaptivePill(ImDrawListPtr drawList, Vector2 min, Vector2 max, Vector4 textColour, float scale, Vector4? accentBar = null)
        {
            var luminance = 0.2126f * textColour.X + 0.7152f * textColour.Y + 0.0722f * textColour.Z;
            var darkText = luminance < 0.42f;
            var fill = darkText
                ? (TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface
                    ? new Vector4(0.95f, 0.96f, 0.98f, 0.90f)
                    : new Vector4(0.97f, 0.95f, 0.90f, 0.88f))
                : new Vector4(0.09f, 0.11f, 0.17f, 0.86f);
            var border = darkText
                ? new Vector4(0.32f, 0.34f, 0.38f, 0.36f)
                : new Vector4(1f, 1f, 1f, 0.20f);
            var rounding = 5.5f * scale;
            drawList.AddRectFilled(min + new Vector2(0, 1.5f * scale), max + new Vector2(0, 1.5f * scale),
                ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.22f)), rounding);
            drawList.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(fill), rounding);
            if (accentBar.HasValue)
            {
                var barW = 3f * scale;
                drawList.AddRectFilled(
                    min,
                    new Vector2(min.X + barW, max.Y),
                    ImGui.ColorConvertFloat4ToU32(accentBar.Value),
                    rounding,
                    ImDrawFlags.RoundCornersLeft);
            }
            drawList.AddRect(min, max, ImGui.ColorConvertFloat4ToU32(border), rounding, ImDrawFlags.None, 1f);
        }

        private Vector4 ResolveMobColour(HuntMobVisualKind kind) =>
            HuntMobMarkerPalette.ResolveColour(
                kind,
                _useRankMobColours,
                _mobColour,
                _bMobColour,
                _aMobColour,
                _sMobColour,
                _ssMobColour,
                _ssMinionMobColour);

        private void ResetMobRankColours()
        {
            _useRankMobColours = true;
            _bMobColour = HuntMobMarkerPalette.DefaultBMobColour;
            _aMobColour = HuntMobMarkerPalette.DefaultAMobColour;
            _sMobColour = HuntMobMarkerPalette.DefaultSMobColour;
            _ssMobColour = HuntMobMarkerPalette.DefaultSSMobColour;
            _ssMinionMobColour = HuntMobMarkerPalette.DefaultSSMinionMobColour;
        }


        public void SavePreset(int presetNumber)
        {
            if (presetNumber is <= 0 or > 2) return;
            var winSize = presetNumber == 1 ? _presetOneWindowSize : _presetTwoWindowSize;
            _configuration.SaveMainMapPreset(winSize, _mapWindowOpacityAsPercentage, _mapImageOpacityAsPercentage, _useMapImages, _mapWindowPos, presetNumber);
        }
        public void SavePresetByCommand(int presetNumber)
        {
            var winSize = _currentWindowSize;
            if (presetNumber == 1) _presetOneWindowSize = winSize;
            else if (presetNumber == 2) _presetTwoWindowSize = winSize;
            else return;
            _configuration.SaveMainMapPreset(winSize, _mapWindowOpacityAsPercentage, _mapImageOpacityAsPercentage, _useMapImages, _mapWindowPos, presetNumber);
        }

        public void ApplyPreset(int presetNumber)
        {
            if (presetNumber is < 0 or > 2) return;
            var toApply = presetNumber == 1 ? _configuration.PresetOne : _configuration.PresetTwo;
            _currentWindowSize = toApply.WindowSize;
            _mapImageOpacityAsPercentage = toApply.MapOpacity;
            _mapWindowOpacityAsPercentage = toApply.WindowOpacity;
            _useMapImages = toApply.UseMap;
            _mapWindowPos = toApply.WindowPosition;
            MapVisible = true;
        }

        private void SaveSettings()
        {
            _configuration.ShowZoneName = _showZoneName;
            _configuration.ShowWorldName = _showWorldName;
            _configuration.SaveSpawnData = _saveSpawnData;
            _configuration.UseMapImages = _useMapImages;
            _configuration.MapWindowPos = _mapWindowPos;
            _configuration.CurrentWindowSize = _currentWindowSize;
            _configuration.MapImageOpacityAsPercentage = _mapImageOpacityAsPercentage;
            _configuration.SpawnPointColour = _spawnPointColour;
            _configuration.MobColour = _mobColour;
            _configuration.UseRankMobColours = _useRankMobColours;
            _configuration.BMobColour = _bMobColour;
            _configuration.AMobColour = _aMobColour;
            _configuration.SMobColour = _sMobColour;
            _configuration.SSMobColour = _ssMobColour;
            _configuration.SSMinionMobColour = _ssMinionMobColour;
            _configuration.PlayerIconColour = _playerIconColour;
            _configuration.PlayerIconBackgroundColour = _playerIconBackgroundColour;
            _configuration.DirectionLineColour = _directionLineColour;
            _configuration.DetectionCircleColour = _detectionCircleColour;
            _configuration.AllRadiusModifier = _allRadiusModifier;
            _configuration.MobIconRadiusModifier = _mobIconRadiusModifier;
            _configuration.SpawnPointRadiusModifier = _spawnPointRadiusModifier;
            _configuration.PlayerIconRadiusModifier = _playerIconRadiusModifier;
            _configuration.DetectionCircleModifier = _detectionCircleModifier;
            _configuration.MouseOverDistanceModifier = _mouseOverDistanceModifier;
            _configuration.DetectionCircleThickness = _detectionCircleThickness;
            _configuration.DirectionLineThickness = _directionLineThickness;
            _configuration.ZoneInfoPosXPercentage = _zoneInfoPosXPercentage;
            _configuration.ZoneInfoPosYPercentage = _zoneInfoPosYPercentage;
            _configuration.WorldInfoPosXPercentage = _worldInfoPosXPercentage;
            _configuration.WorldInfoPosYPercentage = _worldInfoPosYPercentage;
            _configuration.ZoneTextColour = _zoneTextColour;
            _configuration.ZoneTextColourAlt = _zoneTextColourAlt;
            _configuration.WorldTextColour = _worldTextColour;
            _configuration.WorldTextColourAlt = _worldTextColourAlt;
            _configuration.HuntWindowFlag = _huntWindowFlag;
            _configuration.MapWindowColour = _mapWindowColour;
            _configuration.MapWindowOpacityAsPercentage = _mapWindowOpacityAsPercentage;
            _configuration.TTSVoiceName = _ttsVoiceName;
            _configuration.TTSVolume = _ttsVoiceVolume;
            _configuration.TTSAMessage = _ttsAMessage;
            _configuration.TTSBMessage = _ttsBMessage;
            _configuration.TTSSMessage = _ttsSMessage;
            _configuration.ChatAMessage = _chatAMessage;
            _configuration.ChatBMessage = _chatBMessage;
            _configuration.ChatSMessage = _chatSMessage;
            _configuration.TTSAEnabled = _ttsAEnabled;
            _configuration.TTSBEnabled = _ttsBEnabled;
            _configuration.TTSSEnabled = _ttsSEnabled;
            _configuration.ChatAEnabled = _chatAEnabled;
            _configuration.ChatBEnabled = _chatBEnabled;
            _configuration.ChatSEnabled = _chatSEnabled;
            _configuration.EnableBackgroundScan = _enableBackgroundScan;
            _configuration.ShowOptionsWindow = _showOptionsWindow;
            _configuration.FlyTextAEnabled = _flyTxtAEnabled;
            _configuration.FlyTextBEnabled = _flyTxtBEnabled;
            _configuration.FlyTextSEnabled = _flyTxtSEnabled;
            _configuration.PointToARank = _pointToARank;
            _configuration.PointToBRank = _pointToBRank;
            _configuration.PointToSRank = _pointToSRank;
            _configuration.PointerDiamondSizeModifier = _diamondModifier;
            _configuration.PlayerPathColour = _playerPathColour;
            _configuration.DisplayA = _displayA;
            _configuration.DisplayB = _displayB;
            _configuration.DisplayS = _displayS;


            _configuration.Language = GuiResources.Language;

            _configuration.Save();
        }

        private void LoadSettings()
        {
            _showZoneName = _configuration.ShowZoneName;
            _showWorldName = _configuration.ShowWorldName;
            _saveSpawnData = _configuration.SaveSpawnData;
            _useMapImages = _configuration.UseMapImages;
            _mapWindowPos = _configuration.MapWindowPos;
            _currentWindowSize = _configuration.CurrentWindowSize;
            _presetOneWindowSize = _configuration.PresetOne.WindowSize;
            _presetTwoWindowSize = _configuration.PresetTwo.WindowSize;
            _mapImageOpacityAsPercentage = _configuration.MapImageOpacityAsPercentage;
            _spawnPointColour = _configuration.SpawnPointColour;
            _mobColour = _configuration.MobColour;
            _useRankMobColours = _configuration.UseRankMobColours;
            _bMobColour = _configuration.BMobColour;
            _aMobColour = _configuration.AMobColour;
            _sMobColour = _configuration.SMobColour;
            _ssMobColour = _configuration.SSMobColour;
            _ssMinionMobColour = _configuration.SSMinionMobColour;
            _playerIconColour = _configuration.PlayerIconColour;
            _playerIconBackgroundColour = _configuration.PlayerIconBackgroundColour;
            _directionLineColour = _configuration.DirectionLineColour;
            _detectionCircleColour = _configuration.DetectionCircleColour;
            _allRadiusModifier = _configuration.AllRadiusModifier;
            _mobIconRadiusModifier = _configuration.MobIconRadiusModifier;
            _spawnPointRadiusModifier = _configuration.SpawnPointRadiusModifier;
            _playerIconRadiusModifier = _configuration.PlayerIconRadiusModifier;
            _detectionCircleModifier = _configuration.DetectionCircleModifier;
            _mouseOverDistanceModifier = _configuration.MouseOverDistanceModifier;
            _detectionCircleThickness = _configuration.DetectionCircleThickness;
            _directionLineThickness = _configuration.DirectionLineThickness;
            _zoneInfoPosXPercentage = _configuration.ZoneInfoPosXPercentage;
            _zoneInfoPosYPercentage = _configuration.ZoneInfoPosYPercentage;
            _worldInfoPosXPercentage = _configuration.WorldInfoPosXPercentage;
            _worldInfoPosYPercentage = _configuration.WorldInfoPosYPercentage;
            _zoneTextColour = _configuration.ZoneTextColour;
            _zoneTextColourAlt = _configuration.ZoneTextColourAlt;
            _worldTextColour = _configuration.WorldTextColour;
            _worldTextColourAlt = _configuration.WorldTextColourAlt;
            _huntWindowFlag = _configuration.HuntWindowFlag;
            _mapWindowColour = _configuration.MapWindowColour;
            _mapWindowOpacityAsPercentage = _configuration.MapWindowOpacityAsPercentage;
            _ttsVoiceVolume = _configuration.TTSVolume;
            _ttsAMessage = _configuration.TTSAMessage;
            _ttsBMessage = _configuration.TTSBMessage;
            _ttsSMessage = _configuration.TTSSMessage;
            _chatAMessage = _configuration.ChatAMessage;
            _chatBMessage = _configuration.ChatBMessage;
            _chatSMessage = _configuration.ChatSMessage;
            _ttsAEnabled = _configuration.TTSAEnabled;
            _ttsBEnabled = _configuration.TTSBEnabled;
            _ttsSEnabled = _configuration.TTSSEnabled;
            _chatAEnabled = _configuration.ChatAEnabled;
            _chatBEnabled = _configuration.ChatBEnabled;
            _chatSEnabled = _configuration.ChatSEnabled;
            _enableBackgroundScan = _configuration.EnableBackgroundScan;
            _showOptionsWindow = _configuration.ShowOptionsWindow;
            _flyTxtAEnabled = _configuration.FlyTextAEnabled;
            _flyTxtBEnabled = _configuration.FlyTextBEnabled;
            _flyTxtSEnabled = _configuration.FlyTextSEnabled;
            _pointToARank = _configuration.PointToARank;
            _pointToBRank = _configuration.PointToBRank;
            _pointToSRank = _configuration.PointToSRank;
            _diamondModifier = _configuration.PointerDiamondSizeModifier;
            _playerPathColour = _configuration.PlayerPathColour;
            _displayA = _configuration.DisplayA;
            _displayB = _configuration.DisplayB;
            _displayS = _configuration.DisplayS;

            // Defer SpeechSynthesizer initialization until notification settings open or TTS actually fires.
            _ttsVoiceName = _configuration.TTSVoiceName;
            _huntManager.TTSName = _ttsVoiceName;

            _huntManager.ACount = _configuration.AFoundCount;
            _huntManager.BCount = _configuration.BFoundCount;
            _huntManager.SCount = _configuration.SFoundCount;

            //gui language loading 
            //if missing file, default config lang back to client lang
            if (!GuiResources.GetAvailableLanguages().Contains(_configuration.Language))
            {
                _configuration.Language = GuiResources.Language;
            } //redundant
            if (_configuration.Language == string.Empty)
            {
                _guiLanguage = GuiResources.Language;
            }
            //if language in config differs from client language, reload correct text
            else if (_configuration.Language != GuiResources.Language)
            {
                GuiResources.LoadGuiText(_configuration.Language);
                _guiLanguage = _configuration.Language;
            }
        }


        private unsafe void ClientState_TerritoryChanged(uint e)
        {
            _territoryName = MapHelpers.GetMapName(_clientState.TerritoryType);
            //_worldName = _clientState.LocalPlayer?.CurrentWorld?.GameData?.Name.ToString() ?? "Not Found";
            _territoryId = _clientState.TerritoryType;
            _mapZoneScale = _huntManager.GetMapZoneScale(_territoryId);
            _nextMobScanMs = 0;
            _nextMapTextureKeepAliveMs = 0;
            _huntManager.CurrentMobs.Clear();
        }

        #region Draw Sub Windows

        private void DrawDataBaseWindow()
        {
            if (!_showDatabaseListWindow) return;

            ImGui.SetNextWindowSize(new Vector2(450, 800));
            ImGui.Begin(GuiResources.MapGuiText["LoadedHuntDataWindowTitle"], ref _showDatabaseListWindow);
            if (ImGui.BeginTabBar("info"))
            {
                if (ImGui.BeginTabItem(GuiResources.MapGuiText["LoadedHuntDataDatabaseTab"]))
                {
                    ImGuiUtil.DoStuffWithMonoFont(() => ImGuiUtil.ImGui_CentreText(_huntManager.GetDatabaseAsString()));
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem(GuiResources.MapGuiText["LoadedHuntDataSpawnPointsTab"]))
                {
                    ImGuiUtil.DoStuffWithMonoFont(() => ImGuiUtil.ImGui_CentreText(_mapDataManager.ToString()));
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }

            ImGui.End();
        }

        #endregion

        #region DrawList Stuff - Mob Icon, Player Icon
        public void DrawSpawnPoints(uint mapID)
        {
            var map = _mapDataManager.FindMap(mapID);
            if (map?.Positions is not { Count: > 0 } spawnPoints) return;
            var drawList = ImGui.GetWindowDrawList();
            var origin = ImGui.GetWindowPos();
            var scale = SingleCoordSize;
            var normal = ImGui.ColorConvertFloat4ToU32(_spawnPointColour);
            var dimmed = ImGui.ColorConvertFloat4ToU32(_hasMapImage
                ? new Vector4(0.7843f, 0.7843f, 0.7843f, _mapImageOpacityAsPercentage / 100f)
                : Vector4.Zero);
            var taken = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0f, 0f, 1f));
            var canToggle = ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) &&
                _mapDataManager.IsRecording(_clientState.TerritoryType);
            var mouse = canToggle ? ImGui.GetMousePos() : default;

            foreach (var sp in spawnPoints)
            {
                var matches = (_displayA && sp.A) || (_displayB && sp.B) || (_displayS && sp.S);
                var color = sp.Taken && map.Recording ? taken : matches ? normal : dimmed;
                var drawPos = CoordinateToPositionInWindow(sp.Position, scale, origin);
                drawList.AddCircleFilled(drawPos, _spawnPointIconRadius, color);
                if (canToggle && Vector2.Distance(mouse, drawPos) < _spawnPointIconRadius)
                    sp.Taken = !sp.Taken;
            }
        }

        #region Mob


        private void UpdateMobInfo(long nowMs)
        {
            if (nowMs >= _nextMobScanMs)
            {
                _nextMobScanMs = nowMs + 200;
                try
                {
                    foreach (var obj in _objectTable)
                        if (obj is IBattleNpc mob && _huntManager.IsHunt(mob.NameId))
                            _nearbyMobs.Add(mob);

                    if (_nearbyMobs.Count == 0)
                    {
                        _huntManager.CurrentMobs.Clear();
                        return;
                    }

                    _huntManager.AddNearbyMobs(_nearbyMobs, _mapZoneScale, _territoryId, MapHelpers.GetMapID(_territoryId),
                        _ttsAEnabled, _ttsBEnabled, _ttsSEnabled, _ttsAMessage, _ttsBMessage, _ttsSMessage,
                        _chatAEnabled, _chatBEnabled, _chatSEnabled, _chatAMessage, _chatBMessage, _chatSMessage,
                        _flyTxtAEnabled, _flyTxtBEnabled, _flyTxtSEnabled, Instance);
                }
                finally
                {
                    // Reuse the buffer without retaining game object references between scans.
                    _nearbyMobs.Clear();
                }
                UpdateStats();
            }

            if (!MapVisible) return;

            var current = _huntManager.CurrentMobs;
            for (var i = 0; i < current.Count; i++)
            {
                var mob = current[i].Mob;
                if (mob.IsValid()) DrawMobIcon(mob);
            }
        }


        private void DrawMobIcon(IBattleNpc mob)
        {
            var scale = ImGuiHelpers.GlobalScale;
            var mobInGamePos = new Vector2(ConvertPosToCoordinate(mob.Position.X), ConvertPosToCoordinate(mob.Position.Z));
            var mobWindowPos = CoordinateToPositionInWindow(mobInGamePos);
            var drawlist = ImGui.GetWindowDrawList();
            var kind = _huntManager.GetMobVisualKind(mob.NameId);
            var mobColour = ResolveMobColour(kind);
            var outlineColour = ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.07f, 0.11f, 0.88f));

            // Place an invisible hit target over the dot so hovering shows full details and clicking sends the flag
            // without dragging the map window.
            var hitRadius = MathF.Max(_mobIconRadius * _mouseOverDistanceModifier, _mobIconRadius + 4f * scale);
            var savedCursor = ImGui.GetCursorPos();
            ImGui.SetCursorScreenPos(mobWindowPos - new Vector2(hitRadius));
            var clicked = ImGui.InvisibleButton($"##MobDot_{mob.EntityId}_{mob.NameId}", new Vector2(hitRadius * 2f),
                ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
            var hovered = ImGui.IsItemHovered();
            ImGui.SetCursorPos(savedCursor);

            if (hovered)
            {
                drawlist.AddCircleFilled(mobWindowPos, _mobIconRadius + 5f * scale, ImGui.ColorConvertFloat4ToU32(mobColour with { W = 0.24f }));
                drawlist.AddCircle(mobWindowPos, _mobIconRadius + 3.2f * scale, ImGui.ColorConvertFloat4ToU32(mobColour with { W = 0.92f }), 24, 1.8f * scale);
            }
            else if (kind is HuntMobVisualKind.S or HuntMobVisualKind.SS or HuntMobVisualKind.SSMinion)
            {
                // Subtle halo for S / SS / SS-Minion so rare targets stand out immediately.
                drawlist.AddCircle(mobWindowPos, _mobIconRadius + 2.6f * scale, ImGui.ColorConvertFloat4ToU32(mobColour with { W = 0.65f }), 24, 1.4f * scale);
            }

            drawlist.AddCircleFilled(mobWindowPos, _mobIconRadius + 1.5f * scale, outlineColour);
            drawlist.AddCircleFilled(mobWindowPos, _mobIconRadius, ImGui.ColorConvertFloat4ToU32(mobColour));

            if (_mapDataManager.IsRecording(_territoryId) && !HuntMobMarkerPalette.IsSSOrMinion(mob.NameId))
                ConfirmTakenSpawnPoint(mobInGamePos);

            if (hovered)
            {
                _mobTooltipShownThisFrame = true;
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                DrawMobIconToolTip(mob, kind);
            }
            if (clicked)
            {
                _huntManager.SendChatMessage(true,
                    "<exclamationrectangle> <name> <flag> -- <rank> <exclamationrectangle>",
                    _territoryId, MapHelpers.GetMapID(_territoryId), Instance,
                    mob, _mapZoneScale);
            }
        }

        private void ConfirmTakenSpawnPoint(Vector2 position)
        {
            var spawnPoints = _mapDataManager.SpawnPointsList.First(msp => msp.MapID == _territoryId);
            SpawnPointPosition? takenSp = null;
            var smallestDistance = 1f;
            foreach (var sp in spawnPoints.Positions)
            {
                var dist = Vector2.Distance(sp.Position, position);
                if (!(dist < smallestDistance)) continue;
                smallestDistance = dist;
                takenSp = sp;
            }
            var index = spawnPoints.Positions.IndexOf(takenSp!);
            if (index < 0) return;
            spawnPoints.Positions[index].Taken = true;

        }

        private void DrawMobIconToolTip(IBattleNpc mob, HuntMobVisualKind kind)
        {
            var scale = ImGuiHelpers.GlobalScale;
            var rankTag = HuntMobMarkerPalette.ShortLabel(kind, IsChineseUi);
            var hp = HuntMobMarkerPalette.FormatHpPercent(_huntManager.GetHPP(mob), twoDecimals: true);
            var mobColor = ResolveMobColour(kind);
            var coordText = $"({ConvertPosToCoordinate(mob.Position.X):0.0}, {ConvertPosToCoordinate(mob.Position.Z):0.0})";
            using var surface = TrainTheme.NativeSurface(scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 7f) * scale);
            ImGui.PushStyleColor(ImGuiCol.Border, mobColor with { W = 0.65f });
            ImGui.BeginTooltip();
            var draw = ImGui.GetWindowDrawList();
            var pos = ImGui.GetCursorScreenPos();
            var badgeSize = ImGui.CalcTextSize(rankTag) + new Vector2(10f, 2f) * scale;
            draw.AddRectFilled(pos, pos + badgeSize, ImGui.ColorConvertFloat4ToU32(mobColor with { W = 0.24f }), 3f * scale);
            draw.AddRect(pos, pos + badgeSize, ImGui.ColorConvertFloat4ToU32(mobColor with { W = 0.72f }), 3f * scale);
            draw.AddText(pos + new Vector2(5f, 1f) * scale, ImGui.ColorConvertFloat4ToU32(mobColor with { W = 1f }), rankTag);
            ImGui.Dummy(badgeSize);
            ImGui.SameLine(0, 6f * scale);
            ImGui.TextUnformatted($"{mob.Name} · {hp}");
            ImGui.TextDisabled($"{coordText} · {GuiResources.MapGuiText["NearbyMobListFlagToolTip"]}");
            ImGui.EndTooltip();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }
        #endregion



        #region Player
        private void UpdatePlayerInfo()
        {
            //if this stuff ain't null, draw player position
            if (_objectTable?.LocalPlayer?.Position != null)
            {
                var playerPos = CoordinateToPositionInWindow(
                    new Vector2(ConvertPosToCoordinate(_objectTable!.LocalPlayer.Position.X),
                        ConvertPosToCoordinate(_objectTable.LocalPlayer.Position.Z)));

                var detectionRadius = 2 * SingleCoordSize * _detectionCircleModifier;
                var rotation = Math.Abs(_objectTable.LocalPlayer.Rotation - Math.PI);
                var lineEnding =
                    new Vector2(
                        playerPos.X + (float)(detectionRadius * Math.Sin(rotation)),
                        playerPos.Y - (float)(detectionRadius * Math.Cos(rotation)));
                var projectedPathEnd =
                    new Vector2(
                        playerPos.X + (float)(ImGui.GetContentRegionAvail().X * Math.Sin(rotation)),
                        playerPos.Y - (float)(ImGui.GetContentRegionAvail().Y * Math.Cos(rotation)));
                #region Player Icon Drawing - order: direction, detection, player

                var drawlist = ImGui.GetWindowDrawList();
                DrawPlayerIcon(drawlist, playerPos, detectionRadius, lineEnding, projectedPathEnd);
                #endregion
            }

        }

        private void DrawPlayerIcon(ImDrawListPtr drawlist, Vector2 playerPos, float detectionRadius, Vector2 lineEnding, Vector2 projectedPathEnd)
        {
            //projected path            )
            drawlist.AddLine(playerPos, projectedPathEnd, ImGui.ColorConvertFloat4ToU32(_playerPathColour), detectionRadius * 2f);
            //player icon background circle
            drawlist.AddCircleFilled(playerPos, detectionRadius, ImGui.ColorConvertFloat4ToU32(_playerIconBackgroundColour));
            //direction line
            drawlist.AddLine(playerPos, lineEnding, ImGui.ColorConvertFloat4ToU32(_directionLineColour), _directionLineThickness);
            //player filled circle
            drawlist.AddCircleFilled(playerPos, _playerIconRadius, ImGui.ColorConvertFloat4ToU32(_playerIconColour));
            //detection circle
            drawlist.AddCircle(playerPos, detectionRadius, ImGui.ColorConvertFloat4ToU32(_detectionCircleColour), 0, _detectionCircleThickness);
        }

        #endregion

        #endregion

        private void ShowCoordOnMouseOver()
        {
            if (_mobTooltipShownThisFrame || !ImGui.IsWindowHovered() || ImGui.IsAnyItemHovered()) return;
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            var mousePos = ImGui.GetMousePos();
            var contentTop = GetMapContentTop();

            if (mousePos.X > winPos.X && mousePos.Y > winPos.Y + contentTop &&
                mousePos.X < winPos.X + winSize.X && mousePos.Y < winPos.Y + winSize.Y)
            {
                var coord = MouseOverPositionToGameCoordinate();
                var text = new string[] { $"({Math.Round(coord.X, 2):0.0}, {Math.Round(coord.Y, 2):0.0})" };
                ImGui_ToolTip(text);
            }
        }

        private void ImGui_ToolTip(string[] text)
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 50.0f);
            foreach (var s in text)
            {
                ImGui.TextUnformatted(s);
            }
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }


        //=================================================================

        private Vector2 MouseOverPositionToGameCoordinate()
        {
            var mousePos = ImGui.GetMousePos() - ImGui.GetWindowPos();
            var coord = mousePos / SingleCoordSize + Vector2.One;
            return coord;
        }

        private float ConvertPosToCoordinate(float pos)
        {
            return MapHelpers.ConvertToMapCoordinate(pos, _mapZoneScale);
        }

        private Vector2 CoordinateToPositionInWindow(Vector2 pos) =>
            CoordinateToPositionInWindow(pos, SingleCoordSize, ImGui.GetWindowPos());

        private static Vector2 CoordinateToPositionInWindow(Vector2 pos, float scale, Vector2 origin) =>
            new((pos.X - 1) * scale + origin.X, (pos.Y - 1) * scale + origin.Y);

        private void MapImageDownloadWindow()
        {
            ImGui.SetNextWindowSize(new Vector2(620, 300) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver);
            if (ImGui.Begin(GuiResources.MapGuiText["ImageDownloadWindowTitle"], ref _showMapImageStatus))
            {
                var url = "https://github.com/img02/HuntHelper-Resources/";
                var imageDir = _huntManager.ImageFolderPath;
                if (_huntManager.DownloadingImages)
                {
                    var done = _huntManager.CompletedImageDownloads;
                    var total = _huntManager.TotalImageDownloads;
                    ImGui.TextUnformatted(MapImageText("正在自动下载缺少的地图图片，雷达可以继续使用。", "Preparing missing map images. The radar remains usable."));
                    ImGui.ProgressBar(total == 0 ? 0 : (float)done / total, new Vector2(-1, 0), $"{done} / {total}");
                }
                else
                {
                    if (_huntManager.HasDownloadErrors)
                    {
                        ImGui.TextWrapped(MapImageText("部分地图图片未能下载。已缓存的图片会保留，其他地区继续显示无底图雷达。", "Some map images could not be downloaded. Cached images are kept; other zones use the radar without a background."));
                        if (ImGui.BeginChild("MapImageDownloadErrors", new Vector2(0, 90 * ImGuiHelpers.GlobalScale), true))
                            foreach (var error in _huntManager.DownloadErrors) ImGui.TextWrapped(error);
                        ImGui.EndChild();
                    }
                    else
                    {
                        ImGui.TextUnformatted(_huntManager.NotAllImagesFound
                            ? MapImageText("仍有地图图片缺失。", "Some map images are missing.")
                            : MapImageText($"已缓存 {_huntManager.CachedMapImageCount} 张地图图片。", $"Cached {_huntManager.CachedMapImageCount} map images."));
                    }
                    var currentMap = _mapDataManager.FindMap(_territoryId);
                    if (currentMap == null)
                        ImGui.TextWrapped(MapImageText($"当前地区「{_territoryName}」没有配套狩猎底图，请前往野外狩猎地区查看。", $"No hunt background is available for {_territoryName}. Visit a supported hunt zone."));
                    else if (_huntManager.MapTextureError is { } textureError)
                        ImGui.TextWrapped(MapImageText($"当前地图纹理加载失败：{textureError}", $"Map texture loading failed: {textureError}"));
                    else
                        ImGui.TextWrapped(_hasMapImage
                            ? MapImageText($"当前地图底图已加载，不透明度 {_mapImageOpacityAsPercentage:0}%。", $"Map background loaded; opacity {_mapImageOpacityAsPercentage:0}%.")
                            : MapImageText("正在加载当前地图底图；文件缺失时请重试下载。", "Loading the current map background; retry downloads if its file is missing."));
                    if (ImGui.Button(MapImageText("恢复地图显示", "Restore map display")))
                    {
                        _useMapImages = true;
                        _mapImageOpacityAsPercentage = 100;
                        _configuration.UseMapImages = true;
                        _configuration.MapImageOpacityAsPercentage = 100;
                        _configuration.Save();
                    }
                    if (ImGui.Button(MapImageText("重试缺少的图片", "Retry missing images")))
                        _huntManager.DownloadImages(_mapDataManager.SpawnPointsList);
                    ImGui.SameLine();
                    if (ImGui.Button(MapImageText("更新全部地图图片", "Refresh all map images")))
                        _huntManager.DownloadImages(_mapDataManager.SpawnPointsList, true);
                }

                ImGui.Spacing();
                ImGui.TextUnformatted(MapImageText("图片来源（也可手动下载）：", "Image source (also available for manual download):"));
                ImGui.InputText("##map image source", ref url, 512, ImGuiInputTextFlags.ReadOnly);
                ImGui.TextUnformatted(MapImageText("本地缓存目录：", "Local cache folder:"));
                ImGui.InputText("##map image cache", ref imageDir, 1024, ImGuiInputTextFlags.ReadOnly);
            }
            ImGui.End();
        }

        private static string MapImageText(string chinese, string english) =>
            GuiResources.Language == "simplified chinese" ? chinese : english;

        private void UpdateStats()
        {
            _configuration.AFoundCount = _huntManager.ACount;
            _configuration.BFoundCount = _huntManager.BCount;
            _configuration.SFoundCount = _huntManager.SCount;
        }

        private string LocInstance() => Instance.GetInstanceGlyph();



        private void CheckMapImageVer()
        {
            if (_disposed || !_useMapImages || !MapVisible || _mapImagesRequested) return;
            _mapImagesRequested = true;
            _huntManager.EnsureMapImages(_mapDataManager.SpawnPointsList);
            _showMapImageStatus = _huntManager.DownloadingImages || _huntManager.HasDownloadErrors;
        }

    }
}
