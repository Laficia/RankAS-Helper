using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;
using System;
using System.Numerics;
using System.Collections.Generic;

namespace HuntHelper
{
    [Serializable]
    public class Configuration : HuntTrainSettings, IPluginConfiguration
    {
        public int Version { get; set; } = 0;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public bool UseNativeHuntWindows { get; private set; }
        public Vector2 NativeFinderWindowSize { get; set; } = new(610, 640);
        public Vector2 NativeMacroWindowSize { get; set; } = new(508, 612);
        public Utilities.HuntPointMacroSettings PointMacros { get; set; } = new();
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<Utilities.HuntRiftStop> RiftStops { get; set; } = new();
        public const string DefaultRiftMacro = HuntHelper.Utilities.HuntPointMacroSettings.DefaultRiftMacro;
        public string RiftMacro { get; set; } = DefaultRiftMacro;
        public bool RiftMacroDefaultMigrated { get; set; }

        public bool UpgradeRiftMacroDefault()
        {
            if (RiftMacroDefaultMigrated) return false;
            // A missing field already gets DefaultRiftMacro. Honor explicitly saved text, including blanks.
            RiftMacroDefaultMigrated = true;
            return true;
        }

        public void SaveRiftMacro(string text)
        {
            var previous = RiftMacro;
            RiftMacro = text;
            try { Save(); }
            catch { RiftMacro = previous; throw; }
        }
        public bool SSMinionListenEnabled { get; set; } = true;
        public bool SSMinionAutoBroadcast { get; set; } = false;
        public string SSMinionMacro { get; set; } = Utilities.SSMinionCatalog.DefaultMacro;
        public bool SSBossAutoBroadcast { get; set; } = true;
        public string SSBossMacro { get; set; } = Utilities.SSMinionCatalog.DefaultBossMacro;
        public string RiftDcFilter { get; set; } = string.Empty;
        public string AfkSpotDcFilter { get; set; } = string.Empty;
        public bool AfkSpotIncludeSoon { get; set; } = true;
        public string KirlirgerDcFilter { get; set; } = string.Empty;
        public bool PointCenterDcInitialized { get; set; }
        public bool ShowSTriggerOverlay { get; set; } = false;
        public bool STriggerOverlayAutoCount { get; set; } = true;
        public bool STriggerOverlayActionMapsOnly { get; set; } = false;
        public Vector2 STriggerOverlayPos { get; set; } = new(240, 180);
        public Vector2 STriggerOverlaySize { get; set; } = Vector2.Zero;
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<uint> PointCenterTabOrder { get; set; } = new();
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<Utilities.WorldTravelQueueSample> WorldTravelQueueSamples { get; set; } = new();

        public void SaveSSMinionMacro(string text)
        {
            var previous = SSMinionMacro;
            SSMinionMacro = text;
            try { Save(); }
            catch { SSMinionMacro = previous; throw; }
        }

        public void SaveSSBossMacro(string text)
        {
            var previous = SSBossMacro;
            SSBossMacro = text;
            try { Save(); }
            catch { SSBossMacro = previous; throw; }
        }
        public bool ConvertTextMapCoordinates { get; set; } = true;
        public bool ConvertEtToLocalTime { get; set; } = false;
        public bool SonarSyncAKills { get; set; } = true;
        public bool SonarSyncSKills { get; set; } = true;
        public bool HuntDeathMonitoring { get; set; } = true;
        public bool HuntFinderSmartTeleport { get; set; } = true;
        // Persist explicit single-world mode, DR travel and preset routes even when zero values are omitted globally.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public Managers.Automation.PatrolRouteMode HuntFinderRouteMode { get; set; } = Managers.Automation.PatrolRouteMode.DRCoverage;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public Managers.Automation.HuntWorldTravelProvider HuntFinderTravelProvider { get; set; } = Managers.Automation.HuntWorldTravelProvider.Lifestream;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public bool HuntFinderMultiWorld { get; set; } = true;
        public List<uint> HuntFinderWorlds { get; set; } = new();
        public float HuntFinderTeleportSeconds { get; set; } = 25;
        public bool HuntFinderAdaptiveDetection { get; set; } = true;
        public bool HuntFinderUseRecordedHunts { get; set; } = true;
        public bool HuntFinderRecheckMissingOnce { get; set; } = true;
        public bool HuntFinderKeepPreviewOpen { get; set; }

        #region Main Map Window

        [JsonIgnore]
        public bool MapWindowVisible { get; set; } = false;

        //initial window position
        public Vector2 MapWindowPos { get; set; } = new Vector2(25, 25);
        //window sizes
        public int CurrentWindowSize { get; set; } = 512;
        public float MapImageOpacityAsPercentage { get; set; } = 100f;
        public bool MapImageVisibilityRepairApplied { get; set; }

        //defaults to using client lang file
        public string Language { get; set; } = string.Empty;


        #region icon stuff
        public Vector4 SpawnPointColour { get; set; } = new Vector4(0.24706f, 0.309804f, 0.741176f, 1); //purty blue
        public Vector4 MobColour { get; set; } = new Vector4(0.4f, 1f, 0.567f, 1f); //green (legacy single-colour fallback)
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public bool UseRankMobColours { get; set; } = true;
        public Vector4 BMobColour { get; set; } = Utilities.HuntMobMarkerPalette.DefaultBMobColour;
        public Vector4 AMobColour { get; set; } = Utilities.HuntMobMarkerPalette.DefaultAMobColour;
        public Vector4 SMobColour { get; set; } = Utilities.HuntMobMarkerPalette.DefaultSMobColour;
        public Vector4 SSMobColour { get; set; } = Utilities.HuntMobMarkerPalette.DefaultSSMobColour;
        public Vector4 SSMinionMobColour { get; set; } = Utilities.HuntMobMarkerPalette.DefaultSSMinionMobColour;
        public Vector4 PlayerIconColour { get; set; } = new Vector4(0f, 0f, 0f, 1f); //black
        public Vector4 PlayerIconBackgroundColour { get; set; } = new Vector4(0.117647f, 0.5647f, 1f, 0.7f); //blue
        public Vector4 DirectionLineColour { get; set; } = new Vector4(1f, 0.3f, 0.3f, 1f); //redish
        public Vector4 DetectionCircleColour { get; set; } = new Vector4(1f, 1f, 0f, 1f); //goldish

        public Vector4 PlayerPathColour = new Vector4(0.117647f, 0.5647f, 1f, 0.4f); //blue
        // icon radius sizes
        public float AllRadiusModifier { get; set; } = 1.0f;
        public float MobIconRadiusModifier { get; set; } = 2f;
        public float SpawnPointRadiusModifier { get; set; } = 1.0f;
        public float PlayerIconRadiusModifier { get; set; } = 1f;
        public float DetectionCircleModifier { get; set; } = 1.0f;
        // mouseover distance modifier for mob icon tooltips
        public float MouseOverDistanceModifier { get; set; } = 2.5f;
        // icon-related thickness
        public float DetectionCircleThickness { get; set; } = 3f;
        public float DirectionLineThickness { get; set; } = 3f;
        #endregion

        #region on-screen text position and colour stuff
        public float ZoneInfoPosXPercentage { get; set; } = 3.5f;
        public float ZoneInfoPosYPercentage { get; set; } = 11.1f;
        public float WorldInfoPosXPercentage { get; set; } = 0.45f;
        public float WorldInfoPosYPercentage { get; set; } = 8.3f;
        public float PriorityMobInfoPosXPercentage { get; set; } = 35f;
        public float PriorityMobInfoPosYPercentage { get; set; } = 2.5f;
        public float NearbyMobListPosXPercentage { get; set; } = .42f;
        public float NearbyMobListPosYPercentage { get; set; } = 69f;
        // text colour
        public Vector4 ZoneTextColour { get; set; } = new Vector4(0.282353f, 0.76863f, 0.69412f, 1f); //blue-greenish
        public Vector4 ZoneTextColourAlt { get; set; } = new Vector4(0, 0.4353f, 0.36863f, 1f); //same but darker
        public Vector4 WorldTextColour { get; set; } = new Vector4(0.77255f, 0.3412f, 0.612f, 1f); //purply
        public Vector4 WorldTextColourAlt = new Vector4(0.51765f, 0, 0.3294f, 1f); //same but darker
        public Vector4 PriorityMobTextColour { get; set; } = Vector4.One;
        public Vector4 PriorityMobTextColourAlt { get; set; } = Vector4.One;
        public Vector4 NearbyMobListColour { get; set; } = Vector4.One;
        public Vector4 NearbyMobListColourAlt { get; set; } = Vector4.One;
        public Vector4 PriorityMobColourBackground { get; set; } = new Vector4(1f, 0.43529411764705883f, 0.5137254901960784f, 0f); //nicely pink :D
        public Vector4 NearbyMobListColourBackground { get; set; } = new Vector4(1f, 0.43529411764705883f, 0.5137254901960784f, 0f); //nicely pink :D
        #endregion

        public Vector4 MapWindowColour { get; set; } = new Vector4(0f, 0f, 0f, .2f); //alpha / w value isn't used
        public float MapWindowOpacityAsPercentage { get; set; } = 20f;

        #region map ui bools
        public bool PriorityMobEnabled { get; set; } = true;
        public bool NearbyMobListEnabled { get; set; } = true;
        public bool ShowZoneName { get; set; } = true;
        public bool ShowWorldName { get; set; } = true;
        public bool SaveSpawnData { get; set; } = true;
        public bool UseMapImages { get; set; } = true;
        public bool AutoMapImagesInitialized { get; set; } = false;
        public bool EnableBackgroundScan { get; set; } = false;
        public bool ShowOptionsWindow { get; set; } = false;
        public bool DisplayA { get; set; } = true;
        public bool DisplayB { get; set; } = true;
        public bool DisplayS { get; set; } = true;

        public bool ughresetdisplaypls = false;
        #endregion

        #region TTS
        public string TTSVoiceName { get; set; } = string.Empty;
        public int TTSVolume { get; set; } = 50;
        public string TTSAMessage { get; set; } = "<rank> Nearby";
        public string TTSBMessage { get; set; } = "<rank> Nearby";
        public string TTSSMessage { get; set; } = "<rank> in zone";
        public string ChatAMessage { get; set; } = "FOUND: <name> @ <flag> ---  <rank>  --  <hpp>";
        public string ChatBMessage { get; set; } = "FOUND: <name> @ <flag> ---  <rank>  --  <hpp>";
        public string ChatSMessage { get; set; } = "FOUND: <name> @ <flag> ---  <rank>  --  <hpp>";
        public bool TTSAEnabled { get; set; } = false;
        public bool TTSBEnabled { get; set; } = false;
        public bool TTSSEnabled { get; set; } = true;
        #endregion

        #region chat notif
        public bool ChatAEnabled { get; set; } = false;
        public bool ChatBEnabled { get; set; } = false;
        public bool ChatSEnabled { get; set; } = true;
        public bool FlyTextAEnabled { get; set; } = false;
        public bool FlyTextBEnabled { get; set; } = false;
        public bool FlyTextSEnabled { get; set; } = true;

        #endregion

        public bool PointToARank { get; set; } = false;
        public bool PointToBRank { get; set; } = false;
        public bool PointToSRank { get; set; } = false;
        public float PointerDiamondSizeModifier { get; set; } = 1f;

        public int SFoundCount { get; set; } = 0;
        public int AFoundCount { get; set; } = 0;
        public int BFoundCount { get; set; } = 0;

        public Preset PresetOne { get; set; } = new Preset() { MapOpacity = 100, UseMap = true, WindowOpacity = 20, WindowSize = 512 };
        public Preset PresetTwo { get; set; } = new Preset() { MapOpacity = 100, UseMap = true, WindowOpacity = 20, WindowSize = 512 };

        #endregion

        public HuntTrainSettings SRankTrain { get; set; } = new();
        public bool HuntSDeathMonitoring { get; set; } = true;


        #region Counter Window

        #region spawn point refinement window

        public bool SpawnPointRecordAll { get; set; } = false;

        #endregion
        public Vector2 CounterWindowPos { get; set; } = new Vector2(50, 50);
        public Vector2 CounterWindowSize { get; set; } = new Vector2(250, 50);

        public bool CountInBackground { get; set; } = false;
        #endregion


        //Hunt Window Flag - used for toggling title bar
        public int HuntWindowFlag { get; set; } = (int)(ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoTitleBar);

        public string MapImagesVer { get; set; } = "0\n"; //uhh newline cause it's just there by default in github idk idc


        #region dawntrail prompt stuff. idk reminder for future expansion

        //todo rename/resuse this stuff in 5 years when the next expansion comes out if i'm still playing
        public bool DawntrailSubmitPositionsData = false;
        public bool DawntrailAlreadyPrompted = false;
        #endregion

        [NonSerialized]
        private IDalamudPluginInterface? _pluginInterface;

        public void Initialize(IDalamudPluginInterface pluginInterface)
        {
            this._pluginInterface = pluginInterface;
        }

        public bool RepairLegacyMapImageVisibility()
        {
            if (MapImageVisibilityRepairApplied) return false;
            // Old presets stored 1 as full opacity, but rendering uses a 0..100 percentage.
            if (MapImageOpacityAsPercentage is >= 0 and <= 1) MapImageOpacityAsPercentage = 100;
            if (PresetOne.MapOpacity is >= 0 and <= 1) PresetOne.MapOpacity = 100;
            if (PresetTwo.MapOpacity is >= 0 and <= 1) PresetTwo.MapOpacity = 100;
            MapImageVisibilityRepairApplied = true;
            return true;
        }

        public void Save()
        {
            this._pluginInterface!.SavePluginConfig(this);
        }

        internal void SetNativeHuntWindows(bool useNative)
        {
            if (UseNativeHuntWindows == useNative) return;
            UseNativeHuntWindows = useNative;
            Save();
        }

        public void SaveMainMapPreset(int windowSize, float windowOpacity, float mapOpacity, bool useMap, Vector2 winPos, int presetNumber)
        {
            if (presetNumber is < 1 or > 2) return;
            var toUpdate = presetNumber == 1 ? PresetOne : PresetTwo;
            toUpdate.WindowOpacity = windowOpacity;
            toUpdate.MapOpacity = mapOpacity;
            toUpdate.UseMap = useMap;
            toUpdate.WindowSize = windowSize;
            toUpdate.WindowPosition = winPos;
        }
    }
}
