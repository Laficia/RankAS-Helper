using System.Collections.Generic;
using System.Numerics;
using System.Runtime.Serialization;
using Newtonsoft.Json;
namespace HuntHelper;
public class HuntTrainSettings
{
        #region Hunt Train Window
        public Vector2 HuntTrainWindowSize { get; set; } = new Vector2(520, 300);
        public float CompactMonsterColumnWidth { get; set; } = 120f;
        public bool CompactShowLocationColumn { get; set; } = true;
        public bool CompactLayoutMode { get; set; } = true;
        public float CompactLocationColumnWidth { get; set; } = 128f;
        public List<uint> HuntTrainToolbarOrder { get; set; } = new();
        public Vector2 NativeTrainWindowSize { get; set; } = new Vector2(540, 520);
        public bool NativeVersionOrderInitialized { get; set; } = false;
        public Vector2 HuntTrainWindowPos { get; set; } = new Vector2(150, 150);
        public bool HuntTrainShowLastSeen { get; set; } = false;
        public bool HuntTrainUseBorder { get; set; } = false;
        public bool HuntTrainNextOpensMap { get; set; } = false;
        public bool HuntTrainNextTeleportMe { get; set; } = false;
        public bool HuntTrainNextTeleportMeOnCommand { get; set; } = true;

        // Older profiles routed command teleportation exclusively through /hhna.
        // Removing that route must not enable an unexpected teleport on /hhn.
        private bool _legacyCrystalCommandTeleport;
        [JsonProperty("HuntTrainTeleportToAetheryte")]
        private bool LegacyCrystalCommandTeleport { set => _legacyCrystalCommandTeleport = value; }

        [OnDeserialized]
        private void MigrateCommandTeleport(StreamingContext _)
        {
            if (_legacyCrystalCommandTeleport) HuntTrainNextTeleportMeOnCommand = false;
        }

        public bool HuntTrainShowTeleportButtons { get; set; } = true;
        public bool HuntTrainShowUIDuringIPCImport { get; set; } = true;

        public bool HuntTrainShowMapName { get; set; } = false;
        public bool HuntTrainShowMissingRoster { get; set; } = false;
        public bool STrainLeaderEnabled { get; set; } = false;
        public bool ATrainAutoBroadcast { get; set; } = false;
        public bool ATrainAutoTeleportOnZoneClear { get; set; } = false;
        public bool EnableTrafficMacro { get; set; } = false;
        public bool ClickCoordOpensMap { get; set; } = true;
        // Session-only: never persist or auto-open the quick bar on game/plugin restart.
        [JsonIgnore]
        public bool ShowQuickBar { get; set; } = false;
        public float WindowBgOpacity { get; set; } = 0.94f;
        public float QuickBarOpacity { get; set; } = 0.88f;
        public Vector2 QuickBarPos { get; set; } = new(180, 120);
        public Vector2 QuickBarSize { get; set; } = Vector2.Zero;
        public bool QuickBarCollapsed { get; set; } = false;
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> QuickBarMacroIds { get; set; } = new();
        public bool QuickBarMacrosSeeded { get; set; } = false;
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public HashSet<uint> ManuallyOrderedWorlds { get; set; } = new();
        public Dictionary<uint, List<uint>> HuntTrainVersionTabOrders { get; set; } = new();
        public List<uint> HuntTrainWorldTabOrder { get; set; } = new();

        #endregion
    public bool HuntTrainCaptureSonar { get; set; } = true;
    public bool HuntTrainCaptureNest { get; set; } = true;
}
