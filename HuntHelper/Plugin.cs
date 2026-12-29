using Dalamud.Game.Chat;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Utility;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.IoC;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using HuntHelper.Gui;
using HuntHelper.Gui.Native;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers;
using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;
using HuntHelper.Managers.NewExpansion;
using HuntHelper.Utilities;
using System;
using System.IO;
using System.Linq;
using System.Numerics;

namespace HuntHelper
{
    public sealed class Plugin : IDalamudPlugin
    {
        public string Name => PluginInterface.Manifest.Name;

        private const string MapWindowCommand = "/hh";
        private const string MapWindowPresetOne = "/hh1";
        private const string MapWindowPresetTwo = "/hh2";
        private const string MapWindowPresetOneSave = "/hh1save";
        private const string MapWindowPresetTwoSave = "/hh2save";
        private const string HuntTrainWindowCommand = "/hht";
        private const string SRankWindowCommand = "/hhs";
        private const string NextHuntInTrainCommand = "/hhn";
        private const string NextHuntInTrainAetheryteCommand = "/hhna";
        private const string CounterCommand = "/hhc";
        private const string SpawnPointCommand = "/hhr";
        private const string AfkSpotCommand = "/hhafk";
        private const string KirlirgerCommand = "/hhos";
        private const string SSMinionCommand = "/hhss";
        private const string TriggerPresetsCommand = "/hhtrigger";
        private const string QuickBarCommand = "/hhbar";
        private const string DebugCommand = "/hhdebug";
        [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
        private ICommandManager CommandManager { get; init; }
        private IDalamudPluginInterface PluginInterface { get; init; }
        private IClientState ClientState { get; init; }
        private IObjectTable ObjectTable { get; init; }
        private readonly NearbyPlayerCounter _nearbyPlayers;
        private readonly WorldTravelQueueEstimator _queueEstimator;
        private long _nextTrainScan;
        private long _nextSSMinionSightScan;
        private long _nextNativeSnapshot;
        private bool _lastNativeEnabled;
        private readonly Action<string, Vector2> _saveNativeSize;
        private string? _lastTrainScanError;
        private Configuration Configuration { get; init; }
        private MapUI MapUi { get; init; }
        private HuntTrainUI HuntTrainUI { get; init; }
        private HuntTrainUI SRankUI { get; init; }
        private readonly IFontHandle? _copyLabelFont;
        private NativeTrainRuntime NativeTrains { get; init; }
        private TrainManager SRankManager { get; init; }
        private HuntPointMacroManager PointMacros { get; init; }
        private HuntPointMacroUI PointMacroUI { get; init; }
        private BucketFeedCache BucketCache { get; init; }
        private NarrowRiftBucketClient RiftBucket { get; init; }
        private AfkSpotClient AfkSpots { get; init; }
        private KirlirgerClient Kirlirger { get; init; }
        private SSMinionBroadcastManager SSMinionBroadcast { get; init; }
        private BearSKillClient BearSKills { get; init; }
        private STrainKillVerifier SKillVerifier { get; init; }
        private ATrainAutoBroadcaster AAutoBroadcaster { get; init; }
        private readonly System.Collections.Generic.List<LiveAMobState> _liveAMobsBuffer = new();
        private IChatGui ChatGui { get; init; }
        private IPlayerState PlayerState { get; init; }
        private SonarChatRecorder SonarRecorder { get; init; }
        private EorzeaChatClock EorzeaClock { get; init; }
        private HuntAutomationManager Automation { get; init; }
        private HuntFinderUI HuntFinderUI { get; init; }
        private HuntFinderPreviewUI HuntFinderPreviewUI { get; } = new();
        private CounterUI CounterUI { get; init; }
        private PointerUI PointerUI { get; init; }
        private SpawnPointFinderUI SpawnPointFinderUI { get; init; }

        private HuntManager HuntManager { get; init; }
        private TrainManager TrainManager { get; init; }
        private MapDataManager MapDataManager { get; init; }
        private IpcSystem IpcSystem { get; init; }
        private NavigationStopCommandObserver StopCommandObserver { get; init; }
        private NavigationManager NavigationManager { get; init; }

        public static ICallGateSubscriber<uint, byte, bool> TeleportIpc { get; private set; } = null!;
        public static string PluginDir { get; set; } = string.Empty;

        private DebugUI DebugUI { get; set; } = null!;


        public Plugin(
            IDalamudPluginInterface pluginInterface,
            IFramework framework,
            ICommandManager commandManager,
            IClientState clientState,
            IPlayerState playerState,
            ICondition condition,
            IObjectTable objectTable,
            IDataManager dataManager,
            IChatGui chatGui,
            IFlyTextGui flyTextGui,
            IGameGui gameGui,
            IFateTable fateTable,
            IPluginLog pluginLog,
            IAetheryteList aeth,
            IGameConfig gameConfig,
            IGameInteropProvider gameInterop,
            ISigScanner scanner,
            ITargetManager targets,
            INotificationManager notificationManager)
        {
            this.CommandManager = commandManager;
            PluginInterface = pluginInterface;
            ClientState = clientState;
            PlayerState = playerState;
            ObjectTable = objectTable;
            _nearbyPlayers = new(clientState, playerState, condition, objectTable);

            PluginLog.Logger = pluginLog;

            if (pluginInterface.InstalledPlugins.Any(plugin => plugin.InternalName == "HuntHelperCN" && plugin.IsLoaded))
                throw new InvalidOperationException("请先在卫月停用旧版 HuntHelperCN，再启用 RankA/S Helper。");

            PluginDir = pluginInterface.AssemblyLocation.Directory?.FullName!;

            if (!GuiResources.LoadGuiText(clientState.ClientLanguage))
            {
                PluginLog.Error("Unable to find localisation file. What did you do?! gonna crash ok");
            }

            MapHelpers.SetUp(dataManager, clientState);

            Constants.SetCounterLanguage(clientState.ClientLanguage);

            PluginIdentityMigration.CopyIfNeeded(pluginInterface.ConfigFile, pluginInterface.ConfigDirectory);
            var loadedConfig = pluginInterface.GetPluginConfig() as Configuration ?? LegacyDataMigration.TryLoadConfiguration(pluginInterface);
            var freshConfig = loadedConfig == null;
            Configuration = loadedConfig ?? new Configuration();
            Configuration.Initialize(pluginInterface);
            _queueEstimator = new(clientState, playerState, condition, Configuration, _nearbyPlayers, gameGui);
            if (Configuration.RepairLegacyMapImageVisibility()) Configuration.Save();
            if (!Configuration.AutoMapImagesInitialized)
            {
                Configuration.UseMapImages = true;
                Configuration.HuntTrainShowTeleportButtons = true;
                Configuration.AutoMapImagesInitialized = true;
                Configuration.Save();
            }

            var trainPath = Path.Combine(pluginInterface.ConfigDirectory.FullName, "HuntTrain.json");
            LegacyDataMigration.CopyTrainIfMissing(trainPath, PluginDir);
            TrainManager = new TrainManager(chatGui, gameGui, trainPath, playerState, defaultARankMapOrder: true)
            {
                ManualOrderWorlds = Configuration.ManuallyOrderedWorlds ??= new(),
                ManualOrderChanged = Configuration.Save,
                RouteCrystalPoints = territory =>
                {
                    var all = TeleportManager.GetPatrolCrystals(territory).Where(c => c.Position.X > 0.5f && c.Position.Y > 0.5f).ToList();
                    if (all.Count == 0) return Array.Empty<Vector2>();
                    var unlocked = aeth.Select(x => x.AetheryteId).ToHashSet();
                    var list = all.Where(c => unlocked.Contains(c.AetheryteID)).Select(c => c.Position).ToArray();
                    return list.Length > 0 ? list : all.Select(c => c.Position).ToArray();
                },
            };
            MapDataManager = new MapDataManager(Path.Combine(pluginInterface.AssemblyLocation.Directory?.FullName!, @"Data\SpawnPointData.json"));
            HuntManager = new HuntManager(pluginInterface, TrainManager, chatGui, flyTextGui, Configuration.TTSVolume,
                MapHelpers.GetHuntTerritories(MapDataManager.SpawnPointsList.Select(m => (uint)m.MapID)));
            TrainManager.ImportOrderEligible = mob => HuntManager.GetARankVersion(mob.MobID).HasValue;
            TrainManager.ImportEntryPoints = mob =>
            {
                if (clientState.IsLoggedIn && playerState.IsLoaded && objectTable.LocalPlayer is { } player &&
                    playerState.CurrentWorld.RowId == mob.WorldID && clientState.TerritoryType == mob.TerritoryID &&
                    clientState.MapId == mob.MapID && MapHelpers.CurrentInstance == mob.Instance)
                    return new[] { MapHelpers.ConvertToMapCoordinate(player.Position, HuntManager.GetMapZoneScale(mob.TerritoryID)) };
                var unlocked = aeth.Select(a => a.AetheryteId).ToHashSet();
                return TeleportManager.GetPatrolCrystals(mob.TerritoryID)
                    .Where(a => unlocked.Contains(a.AetheryteID)).Select(a => a.Position).ToArray();
            };
            SRankManager = new TrainManager(chatGui, gameGui, Path.Combine(pluginInterface.ConfigDirectory.FullName,"SRankTrain.json"),
                playerState, mob => HuntManager.GetSRankVersion(mob.MobID).HasValue)
            {
                WorldTabOrder = () => Configuration.SRankTrain.HuntTrainWorldTabOrder ??= new(),
            };
            EorzeaClock = new EorzeaChatClock(chatGui, () => Configuration.ConvertEtToLocalTime);

            MapUi = new MapUI(this.Configuration, clientState, playerState, objectTable, HuntManager, MapDataManager, gameGui);
            var stopCompatibility = new VnavmeshStopCompatibility(commandManager);
            NavigationManager = new NavigationManager(pluginInterface, clientState, playerState, objectTable, dataManager, framework,
                () => condition[ConditionFlag.InFlight], stopCompatibility.Resolve, IsFlightUnlocked,
                () => condition[ConditionFlag.Mounted] && Control.GetFlightAllowedStatus() == Control.FlightAllowedStatus.CanFly,
                () => RequestHuntMount(condition));
            StopCommandObserver = new NavigationStopCommandObserver(gameInterop, NavigationManager,
                new TextCoordinateChat(new ChatCoordinateMaps(dataManager, clientState)),
                () => Configuration.ConvertTextMapCoordinates && clientState.IsLoggedIn, gameGui);
            Automation = new HuntAutomationManager(clientState, playerState, objectTable, condition, aeth, dataManager,
                TrainManager, HuntManager, NavigationManager, MapDataManager, Configuration, pluginInterface, gameConfig, framework, commandManager, gameGui, SRankManager);
            var sonarReader = new SonarLiveReader(commandManager);
            BucketCache = new BucketFeedCache(
                diskCachePath: Path.Combine(pluginInterface.ConfigDirectory.FullName, "point-center-cache.json"));
            BucketCache.LocalSKillsProvider = () =>
            {
                if (!sonarReader.TryReadSKills(out var kills, out _) || kills.Count == 0) return [];
                var list = new System.Collections.Generic.List<(uint MobId, string WorldName, uint Instance, long KilledMs)>(kills.Count);
                for (var i = 0; i < kills.Count; i++)
                {
                    var k = kills[i];
                    if (k.KilledUtc is not { } kt) continue;
                    var wName = CnWorldCatalog.ResolveWorldName(k.WorldId);
                    if (string.IsNullOrEmpty(wName)) continue;
                    list.Add((k.MobId, wName, k.Instance, new DateTimeOffset(DateTime.SpecifyKind(kt, DateTimeKind.Utc)).ToUnixTimeMilliseconds()));
                }
                return list;
            };
            BucketCache.LocalObservationsProvider = territoryId =>
            {
                var merged = new System.Collections.Generic.List<NestDirectSpotService.ParsedObservation>();
                if (sonarReader.TryReadABObservations(
                    territoryId,
                    wid => CnWorldCatalog.ResolveWorldName(wid),
                    tid =>
                    {
                        var zone = dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(tid);
                        if (zone == null || zone.Value.Map.ValueNullable is not { } map || map.TerritoryType.RowId != tid)
                            return 0f;
                        return map.SizeFactor;
                    },
                    out var sonarObs) && sonarObs.Count > 0)
                {
                    merged.AddRange(sonarObs);
                }
                // Feed locally recorded/observed A-rank hunts from TrainManager (0 HTTP requests)
                var localRecords = TrainManager.GetAllTrainRecords();
                for (var i = 0; i < localRecords.Count; i++)
                {
                    var m = localRecords[i];
                    if (m.TerritoryID != territoryId || string.IsNullOrEmpty(m.WorldName)) continue;
                    if (!float.IsFinite(m.Position.X) || !float.IsFinite(m.Position.Y) ||
                        m.Position.X is < 1f or > 45f || m.Position.Y is < 1f or > 45f) continue;
                    var ts = m.Dead
                        ? (m.LatestKillUtc ?? m.LastSeenUTC)
                        : (m.LastObservedUtc ?? m.LastSeenUTC);
                    if (ts == default) continue;
                    var utc = ts.Kind == DateTimeKind.Utc ? ts : DateTime.SpecifyKind(ts, DateTimeKind.Utc);
                    var ms = new DateTimeOffset(utc).ToUnixTimeMilliseconds();
                    if (ms <= 0) continue;
                    merged.Add(new NestDirectSpotService.ParsedObservation(
                        m.WorldName, m.TerritoryID, m.Instance > 9 ? 0u : m.Instance, m.Position.X, m.Position.Y, ms, "A"));
                }
                return merged;
            };
            var nestReader = new NestLiveReader(BucketCache);
            SonarRecorder = new SonarChatRecorder(chatGui, clientState, dataManager, HuntManager, TrainManager, SRankManager,
                Configuration, Automation.GetMapInstances)
            {
                ReadSnapshot = sonarReader.TryRead,
                ReadLocalAKills = () => sonarReader.TryReadAKills(out var ak, out _) ? ak : [],
                ReadLocalSKills = () => sonarReader.TryReadSKills(out var sk, out _) ? sk : [],
                RequestRelayData = sonarReader.TryRequestRelayData,
                NestReader = nestReader,
                ResolveMap = territory =>
                {
                    var zone = dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
                    if (zone == null || zone.Value.Map.ValueNullable is not { } map || map.TerritoryType.RowId != territory)
                        return default;
                    return new(zone.Value.Map.RowId, map.SizeFactor, (int)zone.Value.ExVersion.RowId, MapHelpers.GetMapName(territory));
                },
                SaveWorldOrder = Configuration.Save,
                AcceptPatrolA = (world, territory, map, expansion) => !Automation.Session.Active ||
                    Automation.Session.AcceptsSonarA(world, territory, map, expansion),
            };
            Automation.PreloadSonarA = SonarRecorder.PreloadA;
            HuntFinderUI = new HuntFinderUI(Automation, Configuration);
            Configuration.PointMacros ??= new();
            var macroDefaultsChanged = Configuration.PointMacros.UpgradeLegacyDefaults(isFreshInstall: freshConfig);
            macroDefaultsChanged |= Configuration.UpgradeRiftMacroDefault();
            if (macroDefaultsChanged) Configuration.Save();
            PointMacros = new HuntPointMacroManager(Configuration, playerState, clientState, framework)
            {
                FormatName = GameHuntNameMask.Create(scanner, clientState, pluginLog),
                IsCurrentTarget = mob => targets.Target is IBattleNpc npc &&
                    npc.NameId == mob.MobID && npc.Name.TextValue == mob.Name,
                ResolveNearestCrystal = (territory, mobPos) =>
                {
                    var all = TeleportManager.GetPatrolCrystals(territory).Where(c => c.Position.X > 0.5f && c.Position.Y > 0.5f).ToList();
                    if (all.Count == 0) return null;
                    var unlocked = aeth.Select(x => x.AetheryteId).ToHashSet();
                    var candidates = all.Where(c => unlocked.Contains(c.AetheryteID)).ToList();
                    if (candidates.Count == 0) candidates = all;
                    var best = candidates[0].Position;
                    var bestDist = Vector2.DistanceSquared(mobPos, best);
                    for (int i = 1; i < candidates.Count; i++)
                    {
                        var d = Vector2.DistanceSquared(mobPos, candidates[i].Position);
                        if (d < bestDist) { bestDist = d; best = candidates[i].Position; }
                    }
                    return best;
                },
            };
            PointMacroUI = new HuntPointMacroUI(Configuration.PointMacros, Configuration.Save, () => PointMacros.Busy, () => PointMacros.Status, PointMacros.Cancel,
                (text, rank) => PointMacros.SendTemplate(text, (rank == "S" ? SRankUI : HuntTrainUI)?.SelectedMacroMob, rank),
                selectedSMob: () => SRankUI?.SelectedMacroMob, currentWorld: () => playerState.CurrentWorld.RowId);
            PointMacroUI.SendSavedEntry = (entry, rank) =>
            {
                if (rank == "A" && entry.Id == HuntPointMacroSettings.DefaultTransferMacroId)
                {
                    var transferTarget = HuntTrainUI?.ResolveTransferTarget();
                    if (transferTarget == null)
                    {
                        HuntTrainUI?.SetActionMessage("暂无下一个有存活 A 怪的服务器");
                        return;
                    }
                    PointMacros.SendTemplate(entry.SendText, transferTarget, rank);
                    return;
                }
                PointMacros.SendTemplate(entry.SendText, (rank == "S" ? SRankUI : HuntTrainUI)?.SelectedMacroMob, rank);
            };
            PointMacroUI.FormatHuntName = PointMacros.DisplayName;
            PointMacroUI.TargetPlayer = () =>
            {
                if (targets.Target is not IPlayerCharacter player) return null;
                var home = player.HomeWorld;
                if (home.RowId == 0 || home.ValueNullable is not { } world) return null;
                return (player.Name.TextValue, home.RowId, world.Name.ToString());
            };
            PointMacroUI.ThanksWorlds = () =>
            {
                var worlds = MapHelpers.GetImportableWorlds(playerState.CurrentWorld.RowId, out var chineseRegion);
                return HuntFinderWorldCatalog.ForTriggerThanks(worlds, chineseRegion);
            };
            PointMacroUI.ReadRiftMacro = () => Configuration.RiftMacro;
            PointMacroUI.WriteRiftMacro = Configuration.SaveRiftMacro;
            PointMacroUI.GetClickCoordOpensMap = () => Configuration.ClickCoordOpensMap;
            PointMacroUI.SetClickCoordOpensMap = value => { Configuration.ClickCoordOpensMap = value; Configuration.Save(); };
            PointMacroUI.GetShowQuickBar = rank => (rank == "S" ? Configuration.SRankTrain : Configuration).ShowQuickBar;
            PointMacroUI.SetShowQuickBar = (rank, value) => { (rank == "S" ? Configuration.SRankTrain : Configuration).ShowQuickBar = value; Configuration.Save(); };
            PointMacroUI.GetQuickBarOpacity = _ => Configuration.WindowBgOpacity;
            PointMacroUI.SetQuickBarOpacity = (_, value) => { Configuration.WindowBgOpacity = Math.Clamp(value, 0.15f, 1.0f); Configuration.Save(); };
            PointMacroUI.GetEnableTrafficMacro = () => Configuration.EnableTrafficMacro;
            PointMacroUI.SetEnableTrafficMacro = value => { Configuration.EnableTrafficMacro = value; Configuration.Save(); };
            AAutoBroadcaster = new ATrainAutoBroadcaster(
                () => Configuration.ATrainAutoBroadcast,
                () => PointMacros.Busy,
                () => clientState.IsLoggedIn && playerState.IsLoaded && objectTable.LocalPlayer != null &&
                      !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51] && !condition[ConditionFlag.LoggingOut],
                () => (playerState.CurrentWorld.RowId, (uint)clientState.TerritoryType, MapHelpers.CurrentInstance),
                () => TrainManager.GetTrainRecords(playerState.CurrentWorld.RowId),
                () =>
                {
                    if (!Configuration.ATrainAutoBroadcast && !Configuration.ATrainAutoTeleportOnZoneClear &&
                        !Configuration.ShowQuickBar && !TrainManager.CanRecord)
                        return Array.Empty<LiveAMobState>();
                    _liveAMobsBuffer.Clear();
                    foreach (var obj in objectTable)
                    {
                        if (obj is IBattleNpc npc && HuntManager.GetARankVersion(npc.NameId).HasValue && npc.MaxHp > 1)
                            _liveAMobsBuffer.Add(new LiveAMobState(npc.NameId, npc.CurrentHp * 100.0 / npc.MaxHp, npc.IsDead || npc.CurrentHp == 0));
                    }
                    return _liveAMobsBuffer;
                },
                () => targets.Target is IBattleNpc targetNpc ? targetNpc.NameId : 0u,
                (mob, hp, isTarget) => PointMacros.SendAAuto80Call(mob, hp, isTarget),
                next => PointMacros.Send(next, "A"),
                deadMob => TrainManager.SetDead(deadMob, true),
                next => HuntTrainUI?.SelectMobAndOpenMap(next),
                () => Configuration.ATrainAutoTeleportOnZoneClear,
                next =>
                {
                    if (Automation.IsTravelTarget(next)) return;
                    if (Automation.CrystalTravelPending && !Automation.InCombat) return;
                    if (Automation.TryHuntTeleport(next, isA: true, out var error))
                        HuntTrainUI?.SetActionMessage(Automation.InCombat
                            ? $"本图已清完，已预存下一站「{next.Name}」，脱战后自动传送"
                            : $"本图已清完，正在自动传送至下一站「{next.Name}」");
                    else if (!string.IsNullOrWhiteSpace(error))
                        HuntTrainUI?.SetActionMessage($"整图打完自动传送未发起：{error}");
                });
            ChatGui = chatGui;
            ChatGui.ChatMessage += OnAutoBroadcastChat;
            HuntTrainUI = new HuntTrainUI(TrainManager, Configuration, NavigationManager, Automation, HuntFinderUI.ToggleWindow, MapUi.ToggleWindow, () => Automation.Session.Active,
                () => Automation.Session.Stop(), mob => HuntManager.GetARankVersion(mob.MobID), HuntManager.ARankRoster,
                relayStatus: () => SonarRecorder.CombinedAStatus, toggleOther: () => SRankUI?.ToggleWindow(), macros: PointMacros, toggleMacros: () => PointMacroUI.ToggleWindow("A"));
            HuntTrainUI.ReadALiveHp = (territory, mobId) => AAutoBroadcaster.GetLiveHp(territory, mobId);
            HuntTrainUI.MacroLibrary = PointMacroUI.Library;
            HuntTrainUI.UseQuickBarMacro = (entry, targetMob) =>
            {
                if (entry.CopyOnly)
                {
                    if (HuntPointMacro.TryRenderNativeText(entry.Text, targetMob, "A", playerState.CurrentWorld.RowId, out var text, PointMacros.DisplayName))
                    {
                        try { Dalamud.Bindings.ImGui.ImGui.SetClipboardText(text); HuntTrainUI.SetActionMessage($"已复制「{entry.Name}」"); }
                        catch { HuntTrainUI.SetActionMessage("剪贴板写入失败"); }
                    }
                    return;
                }
                if (PointMacros.Busy) return;
                var effectiveTarget = entry.Id == HuntPointMacroSettings.DefaultTransferMacroId
                    ? HuntTrainUI.ResolveTransferTarget(targetMob)
                    : (targetMob ?? HuntTrainUI.SelectedMacroMob);
                if (entry.Id == HuntPointMacroSettings.DefaultTransferMacroId && effectiveTarget == null)
                {
                    HuntTrainUI.SetActionMessage("暂无下一个有存活 A 怪的服务器");
                    return;
                }
                PointMacros.SendTemplate(entry.SendText, effectiveTarget, entry.SendRank("A"));
            };
            HuntTrainUI.OpenARecording = () => HuntFinderUI.OpenRecording(
                (worlds, version) => TrainManager.StartManualARecording(worlds, version, HuntManager.GetARankVersion));
            HuntTrainUI.CompactRelayStatus = () => SonarRecorder.CompactAStatus;
            SRankUI = new HuntTrainUI(SRankManager,Configuration,NavigationManager,Automation,()=>{},MapUi.ToggleWindow,()=>Automation.Session.Active,
                ()=>Automation.Session.Stop(),mob=>HuntManager.GetSRankVersion(mob.MobID),HuntManager.SRankRoster, "S",
                () => SonarRecorder.CombinedSStatus, HuntTrainUI.ToggleWindow, PointMacros, () => PointMacroUI.ToggleWindow("S"));
            SRankUI.RequestLiveSync = () => SonarRecorder.TriggerManualSync(sRank: true, Environment.TickCount64);
            SRankUI.CompactRelayStatus = () => SonarRecorder.CompactSStatus;
            SRankUI.MacroLibrary = PointMacroUI.Library;
            SRankUI.UseQuickBarMacro = (entry, targetMob) =>
            {
                if (entry.CopyOnly)
                {
                    if (HuntPointMacro.TryRenderNativeText(entry.Text, targetMob, "S", playerState.CurrentWorld.RowId, out var text, PointMacros.DisplayName))
                    {
                        try { Dalamud.Bindings.ImGui.ImGui.SetClipboardText(text); SRankUI.SetActionMessage($"已复制「{entry.Name}」"); }
                        catch { SRankUI.SetActionMessage("剪贴板写入失败"); }
                    }
                    return;
                }
                if (PointMacros.Busy) return;
                PointMacros.SendTemplate(entry.SendText, targetMob ?? SRankUI.SelectedMacroMob, entry.SendRank("S"));
            };
            BearSKills = new BearSKillClient(BucketCache);
            SKillVerifier = new STrainKillVerifier(
                SRankManager,
                () => HuntManager.RelaySpecies,
                Automation.GetMapInstances,
                () => sonarReader.TryReadSKills(out var kills, out _) ? (true, kills) : (false, new System.Collections.Generic.List<SonarLiveEntry>()),
                (sWorlds, ssWorlds, token) => nestReader.ReadSKillsAsync(sWorlds, ssWorlds, token),
                (worldNames, mobByEnglish, token) => BearSKills.QueryKillsAsync(worldNames, mobByEnglish, token),
                SonarRecorder.RememberSKill);
            SRankUI.ConsumeVerifiedDeadOverlap = SKillVerifier.ConsumeVerifiedDeadOverlap;
            SRankUI.StartSKillVerify = removedBefore =>
            {
                SKillVerifier.TryStartVerify(removedBefore, Environment.TickCount64, out var msg);
                return msg;
            };
            SRankUI.IsSKillVerifyBusy = () => SKillVerifier.Busy;
            SRankUI.ReadQueueEstimate = (targetId, targetName) => _queueEstimator.Read(true, targetId, targetName, Environment.TickCount64);
            SRankUI.SetQueueTailPosition = (pos, targetId, targetName) => _queueEstimator.SetManualTail(pos, targetId, targetName, Environment.TickCount64);
            SRankUI.ClearQueueTail = _queueEstimator.ClearManualTail;
            SRankUI.ReadQueueTailPosition = () => _queueEstimator.ManualTailPosition;
            SRankUI.ResetQueueSamples = _queueEstimator.ResetSamples;
            EorzeaClock.PublicEtAnnounced += minute =>
            {
                if (!clientState.IsLoggedIn || !playerState.IsLoaded || condition[ConditionFlag.BetweenAreas] ||
                    condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.LoggingOut]) return;
                SRankUI.AcceptPublicEt(minute, playerState.CurrentWorld.RowId, clientState.TerritoryType, MapHelpers.CurrentInstance);
            };
            PointMacroUI.SendBoundThanks = (line, guard) =>
            {
                PointMacros.SendTemplate(line, null, "S", () =>
                {
                    if (!guard()) throw new InvalidOperationException("触发人已变更，已取消感谢");
                    return true;
                });
                return PointMacros.Status;
            };
            SRankUI.EditTrigger = PointMacroUI.OpenTriggerEditor;
            SRankUI.LeaderThanksState = PointMacroUI.LeaderThanksState;
            SRankUI.ThankLeader = PointMacroUI.ThankLeader;
            SRankUI.ChooseThanks = PointMacroUI.OpenThanksChoices;
            PointMacroUI.SaveTrigger = (mob, people) =>
                SRankUI.SelectedMacroMob == mob && SRankManager.SaveTrigger(mob, people);
            RiftBucket = new NarrowRiftBucketClient(BucketCache);
            AfkSpots = new AfkSpotClient(sharedCache: BucketCache);
            Kirlirger = new KirlirgerClient(sharedCache: BucketCache);
            SSMinionBroadcast = new SSMinionBroadcastManager(chatGui, gameGui, clientState, playerState, dataManager, notificationManager, Configuration, PointMacros);
            var riftStops = new HuntRiftStore(Configuration.RiftStops ??= new(), Configuration.Save);
            SRankUI.RiftWindow = new NarrowRiftUI(
                riftStops, RiftBucket, AfkSpots, Kirlirger, SSMinionBroadcast, Automation, SRankManager, Configuration,
                () => PointMacros.Busy, PointMacros.Cancel,
                (stop, _) =>
                {
                    PointMacros.SendRiftPointDirect(stop);
                    return PointMacros.Status;
                },
                () => Configuration.RiftMacro, Configuration.SaveRiftMacro,
                () => playerState.CurrentWorld.RowId, () => clientState.TerritoryType)
            {
                FocusSTrainRecord = SRankUI.FocusRecord,
                PrepareLocalSonarSnapshot = () =>
                {
                    BucketCache.RefreshLocalSKillsFromProvider();
                    BucketCache.RefreshLocalObservationsOnGameThread([
                        NarrowRiftBucketClient.TerritoryId,
                        KirlirgerClient.TerritoryId,
                        1188u, 956u, 816u,
                    ]);
                },
            };
            SonarRecorder.SKillObservedTimed += OnPointCenterSKillTimed;
            SRankManager.ManualDeadStateChanged += OnSRankManualDeadChanged;
            SSMinionBroadcast.MinionAlertTriggered += territoryId =>
                SRankUI.RiftWindow?.OpenFromSSAlert(territoryId, playerState.CurrentWorld.RowId);
            SSMinionBroadcast.BossAlertTriggered += territoryId =>
            {
                SRankUI.RiftWindow?.OpenFromSSAlert(territoryId, playerState.CurrentWorld.RowId);
                if (SRankManager.RecordTrain && SSMinionCatalog.TryGetZone(territoryId, out var zone))
                {
                    var currentWorld = SRankManager.GetCurrentWorld();
                    var (mapId, placeName, _) = SSMinionBroadcast.GetZoneMeta(territoryId);
                    if (currentWorld.WorldID != 0 && mapId != 0)
                    {
                        var bossName = SSMinionBroadcast.ResolveBossName(zone);
                        var displayZone = string.IsNullOrWhiteSpace(placeName) ? zone.ZoneName : placeName;
                        SRankManager.AddManualLiveMob(new HuntHelper.Managers.Hunts.Models.HuntTrainMob(
                            bossName, zone.BossNameId, territoryId, mapId, MapHelpers.CurrentInstance, displayZone,
                            zone.BossPoint, DateTime.UtcNow, worldId: currentWorld.WorldID,
                            worldName: currentWorld.WorldName, dataCenterName: currentWorld.DataCenterName));
                    }
                }
            };
            SSMinionBroadcast.ZoneChanged += () => SRankUI.RiftWindow?.OnZoneChanged();
            PointMacroUI.OpenNativeUi = () => Configuration.SetNativeHuntWindows(true);
            PointMacroUI.OpenLegacyUi = () => Configuration.SetNativeHuntWindows(false);
            bool GameReadyForWindows() => clientState.IsLoggedIn && playerState.IsLoaded && objectTable.LocalPlayer != null &&
                playerState.CurrentWorld.RowId != 0 && clientState.TerritoryType != 0 && !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51] &&
                !condition[ConditionFlag.LoggingOut] && !gameGui.GameUiHidden;
            _saveNativeSize = SaveNativeSize;
            NativeTrains = new NativeTrainRuntime(pluginInterface, framework, pluginLog,
                Configuration.NativeTrainWindowSize, Configuration.SRankTrain.NativeTrainWindowSize,
                Configuration.NativeFinderWindowSize, Configuration.NativeMacroWindowSize,
                GameReadyForWindows, () => GameReadyForWindows() && !condition[ConditionFlag.ReadyingVisitOtherWorld] &&
                    !condition[ConditionFlag.WaitingToVisitOtherWorld] ? playerState.CurrentWorld.RowId : 0, () => Automation.Session.Active);
            CounterUI = new CounterUI(clientState, chatGui, gameGui, Configuration, objectTable, fateTable);
            // S-rank trigger overlay removed.
            SpawnPointFinderUI = new SpawnPointFinderUI(MapDataManager, Configuration);
            MapUi.ToggleCounterWindow = () => CounterUI.WindowVisible = !CounterUI.WindowVisible;
            MapUi.ToggleSpawnPointWindow = () => SpawnPointFinderUI.WindowVisible = !SpawnPointFinderUI.WindowVisible;
            PointerUI = new PointerUI(HuntManager, Configuration, gameGui);
#if DEBUG
            DebugUI = new DebugUI(aeth, dataManager, clientState, HuntManager, objectTable);
#endif

            IpcSystem = new IpcSystem(pluginInterface, framework, TrainManager, HuntManager);
            TeleportIpc = pluginInterface.GetIpcSubscriber<uint, byte, bool>("Teleport");

            CommandManager.AddHandler(MapWindowCommand, new CommandInfo(HuntMapCommand) { HelpMessage = GuiResources.PluginText["/hh helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetOne, new CommandInfo(ApplyPresetOneCommand) { HelpMessage = GuiResources.PluginText["/hh1 helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetTwo, new CommandInfo(ApplyPresetTwoCommand) { HelpMessage = GuiResources.PluginText["/hh2 helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetOneSave, new CommandInfo(SavePresetOneCommand) { HelpMessage = GuiResources.PluginText["/hh1save helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetTwoSave, new CommandInfo(SavePresetTwoCommand) { HelpMessage = GuiResources.PluginText["/hh2save helpmessage"] });
            CommandManager.AddHandler(HuntTrainWindowCommand, new CommandInfo(HuntTrainCommand) { HelpMessage = GuiResources.PluginText["/hht helpmessage"] });
            CommandManager.AddHandler(SRankWindowCommand, new CommandInfo((_, _) => ToggleHuntTrainUI(SRankUI, sRank: true)) { HelpMessage = "打开独立S怪记录窗口" });
            CommandManager.AddHandler("/hhsn", new CommandInfo((_, __) => SRankUI.GetNextMobCommand()) { HelpMessage = "发送当前S怪标签中的下一只坐标到聊天" });
            CommandManager.AddHandler("/hhsna", new CommandInfo((_, __) => SRankUI.GetNextMobNearestAetheryte()) { HelpMessage = "发送下一只S怪的最近水晶坐标到聊天" });
            CommandManager.AddHandler(NextHuntInTrainCommand, new CommandInfo(GetNextMobCommand) { HelpMessage = GuiResources.PluginText["/hhn helpmessage"] });
            CommandManager.AddHandler(NextHuntInTrainAetheryteCommand, new CommandInfo(GetNextMobAetheryteCommand) { HelpMessage = GuiResources.PluginText["/hhna helpmessage"] }); //todo replace msg
#if DEBUG
            CommandManager.AddHandler(DebugCommand, new CommandInfo(DebugWindowCommand) { HelpMessage = "显示调试数据" });
#endif
            CommandManager.AddHandler(CounterCommand, new CommandInfo(CounterWindowCommand) { HelpMessage = GuiResources.PluginText["/hhc helpmessage"] });
            CommandManager.AddHandler(SpawnPointCommand, new CommandInfo(SpawnPointWindowCommand) { HelpMessage = GuiResources.PluginText["/hhr helpmessage"] });
            CommandManager.AddHandler(AfkSpotCommand, new CommandInfo((_, _) => SRankUI.RiftWindow?.OpenTab(PointCenterTab.Afk, playerState.CurrentWorld.RowId, toggleIfSameOpen: true)) { HelpMessage = "打开国服挂机 S 怪点位图（湿地/迷津/伊尔美格）" });
            CommandManager.AddHandler(KirlirgerCommand, new CommandInfo((_, _) => SRankUI.RiftWindow?.OpenTab(PointCenterTab.Kirlirger, playerState.CurrentWorld.RowId, toggleIfSameOpen: true)) { HelpMessage = "打开奥山奇里格全服进度与共享薄雾天气窗口" });
            CommandManager.AddHandler(SSMinionCommand, new CommandInfo((_, _) => SRankUI.RiftWindow?.OpenTab(PointCenterTab.SSMinion, playerState.CurrentWorld.RowId, toggleIfSameOpen: true)) { HelpMessage = "打开 SS 前置小怪与 SS 本体固定位置播报面板" });
            CommandManager.AddHandler(TriggerPresetsCommand, new CommandInfo((_, _) => PointMacroUI.ToggleTriggerPresetsWindow()) { HelpMessage = "打开触发人预填排序与历史记录管理模块" });
            CommandManager.AddHandler(QuickBarCommand, new CommandInfo(ToggleQuickBarCommand) { HelpMessage = "切换 A/S 车快捷悬浮条（/hhbar、/hhbar a、/hhbar s）" });

            // Some CN font atlases trim the first stroke of 复. Load only these four
            // glyphs for the S conductor button. Push falls back to the active font if unavailable.
            var chinese = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyhbd.ttc");
            if (File.Exists(chinese))
            {
                _copyLabelFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(step => step.OnPreBuild(tk =>
                    tk.AddFontFromFile(chinese, new SafeFontConfig
                    {
                        SizePx = Dalamud.Interface.UiBuilder.DefaultFontSizePx,
                        GlyphRanges = ['制', '制', '复', '复', '序', '序', '车', '车', 0],
                    })));
                SRankUI.CopyLabelFont = () => _copyLabelFont.Push();
            }
            pluginInterface.UiBuilder.Draw += DrawUI;
            pluginInterface.UiBuilder.OpenConfigUi += OpenMapUI;
            pluginInterface.UiBuilder.OpenMainUi += OpenHuntTrainUI;
        }

        private static unsafe bool IsFlightUnlocked()
        {
            var player = GamePlayerState.Instance();
            return player != null && player->CanFly;
        }

        private static unsafe void RequestHuntMount(ICondition conditions)
        {
            if (conditions[ConditionFlag.Casting] || conditions[ConditionFlag.InCombat] ||
                conditions[ConditionFlag.Mounted] || conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51]) return;
            var actions = ActionManager.Instance();
            if (actions != null) actions->UseAction(ActionType.GeneralAction, 9);
        }

        private void OnAutoBroadcastChat(IHandleableChatMessage message)
        {
            if (!AAutoBroadcaster.HasPendingKillReward) return;
            var type = message.LogKind;
            if (type is not (XivChatType.SystemMessage or XivChatType.SystemError or (XivChatType)2110 or (XivChatType)62 or (XivChatType)61 or (XivChatType)57)) return;
            if (ATrainAutoBroadcaster.IsHuntRewardMessage(message.OriginalMessage.ToDalamudString().TextValue))
                AAutoBroadcaster.NotifyKillReward(Environment.TickCount64);
        }

        private void OnSRankManualDeadChanged(HuntHelper.Managers.Hunts.Models.HuntTrainMob mob)
        {
            if (mob.Dead && !string.IsNullOrWhiteSpace(mob.WorldName))
            {
                var killedUtc = mob.LatestKillUtc ?? DateTime.UtcNow;
                OnPointCenterSKillTimed(mob.MobID, mob.TerritoryID, mob.WorldName, mob.Instance, killedUtc);
            }
        }

        private void OnPointCenterSKillTimed(uint mobId, uint territoryId, string worldName, uint instance, DateTime killedUtc)
        {
            var utc = killedUtc.Kind == DateTimeKind.Utc ? killedUtc : DateTime.SpecifyKind(killedUtc, DateTimeKind.Utc);
            if (!TryResolvePointCenterMob(mobId, out var resolvedTerritory, out var huntKey)) return;
            var targetTerritory = resolvedTerritory != 0 ? resolvedTerritory : territoryId;
            var worldLabel = CnWorldCatalog.WorldToNestLabel.TryGetValue(worldName, out var lbl) ? lbl : "";
            BucketCache.RecordLocalSKill(mobId, worldName, instance, new DateTimeOffset(utc).ToUnixTimeMilliseconds());
            // Evict only that world/instance's Bear cache locally; never force an immediate Nest refetch storm on every connected client.
            BucketCache.InvalidateMobDeath(mobId, targetTerritory, huntKey, worldName, worldLabel, invalidateTimers: false, displayInst: instance);
        }

        private static bool TryResolvePointCenterMob(uint mobId, out uint territoryId, out string huntKey)
        {
            if (mobId == NarrowRiftBucketClient.MobId)
            {
                territoryId = NarrowRiftBucketClient.TerritoryId;
                huntKey = NarrowRiftBucketClient.HuntKey;
                return true;
            }
            if (mobId == KirlirgerClient.MobId)
            {
                territoryId = KirlirgerClient.TerritoryId;
                huntKey = KirlirgerClient.HuntKey;
                return true;
            }
            for (int i = 0; i < AfkSpotClient.AfkHunts.Count; i++)
            {
                var h = AfkSpotClient.AfkHunts[i];
                if (h.MobId == mobId)
                {
                    territoryId = h.TerritoryId;
                    huntKey = h.HuntKey;
                    return true;
                }
            }
            territoryId = 0;
            huntKey = "";
            return false;
        }

        public void Dispose()
        {
            ChatGui.ChatMessage -= OnAutoBroadcastChat;
            SonarRecorder.SKillObservedTimed -= OnPointCenterSKillTimed;
            SRankManager.ManualDeadStateChanged -= OnSRankManualDeadChanged;
            PluginInterface.UiBuilder.Draw -= DrawUI;
            _copyLabelFont?.Dispose();
            PluginInterface.UiBuilder.OpenConfigUi -= OpenMapUI;
            PluginInterface.UiBuilder.OpenMainUi -= OpenHuntTrainUI;
            NativeTrains.Dispose();
            //save hunttrainui config first
            HuntTrainUI.SaveSettings();
            SRankUI.SaveSettings();
            CounterUI.SaveSettings();
            SpawnPointFinderUI.SaveSettings();

            IpcSystem.Dispose();
            SKillVerifier.Dispose();
            BearSKills.Dispose();
            SonarRecorder.Dispose();
            EorzeaClock.Dispose();
            SSMinionBroadcast.Dispose();
            Kirlirger.Dispose();
            AfkSpots.Dispose();
            RiftBucket.Dispose();
            BucketCache.Dispose();
            PointMacros.Dispose();
            Automation.Dispose();
            StopCommandObserver.Dispose();
            NavigationManager.Dispose();
            HuntTrainUI.Dispose();
            SRankUI.Dispose();
            SRankManager.Dispose();
            SpawnPointFinderUI.Dispose();
            CounterUI.Dispose();
            MapUi.Dispose();
#if DEBUG
            CommandManager.RemoveHandler(DebugCommand);
#endif
            CommandManager.RemoveHandler(MapWindowCommand);
            CommandManager.RemoveHandler(MapWindowPresetOne);
            CommandManager.RemoveHandler(MapWindowPresetTwo);
            CommandManager.RemoveHandler(MapWindowPresetOneSave);
            CommandManager.RemoveHandler(MapWindowPresetTwoSave);
            CommandManager.RemoveHandler(HuntTrainWindowCommand);
            CommandManager.RemoveHandler(SRankWindowCommand);
            CommandManager.RemoveHandler("/hhsn");
            CommandManager.RemoveHandler("/hhsna");
            CommandManager.RemoveHandler(NextHuntInTrainCommand);
            CommandManager.RemoveHandler(NextHuntInTrainAetheryteCommand);
            CommandManager.RemoveHandler(CounterCommand);
            CommandManager.RemoveHandler(SpawnPointCommand);
            CommandManager.RemoveHandler(AfkSpotCommand);
            CommandManager.RemoveHandler(KirlirgerCommand);
            CommandManager.RemoveHandler(SSMinionCommand);
            CommandManager.RemoveHandler(TriggerPresetsCommand);
            CommandManager.RemoveHandler(QuickBarCommand);

            HuntManager.Dispose();
            TrainManager.Dispose();
            MapHelpers.ClearCaches();
        }

        private void DebugWindowCommand(string command, string args) => DebugUI.RandomDebugWindowVisisble = !DebugUI.RandomDebugWindowVisisble;
        private void HuntMapCommand(string command, string args) => MapUi.ToggleWindow();
        private void OpenMapUI() => MapUi.MapVisible = true;

        private void OpenHuntTrainUI() => HuntTrainUI.HuntTrainWindowVisible = true;

        private void ToggleHuntTrainUI(HuntTrainUI window, bool sRank = false)
        {
            if (window.HuntTrainWindowVisible && Configuration.UseNativeHuntWindows && NativeTrains.IsTrainCloseLocked(sRank)) return;
            window.ToggleWindow();
        }

        private void ScanHuntTrain()
        {
            var scanPreRecordedS = SRankManager.HasPreRecordedLiving;
            if (!TrainManager.CanRecord && !SRankManager.RecordTrain && !scanPreRecordedS) return;
            var now = Environment.TickCount64;
            if (now < _nextTrainScan) return;
            _nextTrainScan = now + 250;
            if (!ClientState.IsLoggedIn || ClientState.TerritoryType == 0 || ClientState.MapId == 0 || ObjectTable.LocalPlayer == null) return;
            try
            {
                var territory = (uint)ClientState.TerritoryType;
                var scale = HuntManager.GetMapZoneScale(territory);
                var name = MapHelpers.GetMapName(territory);
                var instance = MapHelpers.CurrentInstance;
                foreach (var obj in ObjectTable)
                    if (obj is IBattleNpc mob && HuntManager.IsHunt(mob.NameId))
                    {
                        if (TrainManager.CanRecord) HuntManager.AddToTrain(mob, territory, ClientState.MapId, instance, name, scale);
                        if (!mob.IsDead && mob.CurrentHp > 0 && mob.MaxHp > 1 && HuntManager.GetSRankVersion(mob.NameId).HasValue)
                        {
                            if (SRankManager.RecordTrain)
                                SRankManager.ObserveMob(mob, true, territory, ClientState.MapId, instance, name, scale);
                            else if (scanPreRecordedS)
                                SRankManager.PromoteExistingPreRecordedScan(mob, territory, instance, scale);
                        }
                    }
                _lastTrainScanError = null;
            }
            catch (Exception ex)
            {
                if (_lastTrainScanError != ex.Message) PluginLog.Warning(ex, "Could not scan nearby hunts for train recording");
                _lastTrainScanError = ex.Message;
            }
        }

        private void ScanLivingSSMinion()
        {
            if (!Configuration.SSMinionListenEnabled || SSMinionBroadcast.ReconActive) return;
            var now = Environment.TickCount64;
            if (now < _nextSSMinionSightScan) return;
            _nextSSMinionSightScan = now + 1000;
            if (!ClientState.IsLoggedIn || !PlayerState.IsLoaded || ObjectTable.LocalPlayer == null) return;
            var territory = (uint)ClientState.TerritoryType;
            if (!SSMinionCatalog.TryGetZone(territory, out _)) return;
            foreach (var obj in ObjectTable)
            {
                if (obj is IBattleNpc npc && !npc.IsDead && npc.CurrentHp > 0 && HuntMobMarkerPalette.IsSSMinion(npc.NameId))
                {
                    SSMinionBroadcast.ObserveLivingMinion(territory, PlayerState.CurrentWorld.RowId);
                    return;
                }
            }
        }

        private void ApplyPresetOneCommand(string _, string __) => MapUi.ApplyPreset(1);
        private void ApplyPresetTwoCommand(string _, string __) => MapUi.ApplyPreset(2);
        private void SavePresetOneCommand(string _, string __) => MapUi.SavePresetByCommand(1);
        private void SavePresetTwoCommand(string _, string __) => MapUi.SavePresetByCommand(2);
        private void HuntTrainCommand(string _, string args)
        {
            switch (args.Trim().ToLowerInvariant())
            {
                case "native":
                    Configuration.SetNativeHuntWindows(true);
                    OpenHuntTrainUI();
                    break;
                case "legacy": case "original":
                    Configuration.SetNativeHuntWindows(false);
                    OpenHuntTrainUI();
                    break;
                case "finder": HuntFinderUI.Open(); break;
                case "macro": PointMacroUI.Open("A"); break;
                case "preview":
                    Configuration.HuntFinderKeepPreviewOpen = !Configuration.HuntFinderKeepPreviewOpen;
                    Configuration.Save();
                    break;
                default: ToggleHuntTrainUI(HuntTrainUI); break;
            }
        }
        //gets next available hunt in the recorded train
        private void GetNextMobCommand(string _, string __) => HuntTrainUI.GetNextMobCommand();
        private void GetNextMobAetheryteCommand(string _, string __) => HuntTrainUI.GetNextMobNearestAetheryte();
        private void CounterWindowCommand(string _, string __) => CounterUI.WindowVisible = !CounterUI.WindowVisible;
        private void SpawnPointWindowCommand(string _, string __) => SpawnPointFinderUI.WindowVisible = !SpawnPointFinderUI.WindowVisible;
        private void ToggleQuickBarCommand(string _, string args)
        {
            var mode = args.Trim().ToLowerInvariant();
            HuntTrainSettings target = mode switch
            {
                "a" => Configuration,
                "s" => Configuration.SRankTrain,
                _ => SRankUI.HuntTrainWindowVisible && !HuntTrainUI.HuntTrainWindowVisible
                    ? Configuration.SRankTrain
                    : Configuration,
            };
            target.ShowQuickBar = !target.ShowQuickBar;
            Configuration.Save();
        }

        private void SaveNativeSize(string rank, Vector2 size)
        {
            if (rank == "Finder")
            {
                if (Configuration.NativeFinderWindowSize == size) return;
                Configuration.NativeFinderWindowSize = size;
            }
            else if (rank == "Macro")
            {
                if (Configuration.NativeMacroWindowSize == size) return;
                Configuration.NativeMacroWindowSize = size;
            }
            else
            {
                var settings = rank == "S" ? Configuration.SRankTrain : Configuration;
                if (settings.NativeTrainWindowSize == size) return;
                settings.NativeTrainWindowSize = size;
            }
            Configuration.Save();
        }

        private void DrawUI()
        {
            NativeTrains.Drain(HuntTrainUI, SRankUI, HuntFinderUI, PointMacroUI, _saveNativeSize);
            var native = Configuration.UseNativeHuntWindows && !NativeTrains.Failed;
            if (native && !_lastNativeEnabled) _nextNativeSnapshot = 0;
            if (!native && _lastNativeEnabled) NativeTrains.HideAll();
            _lastNativeEnabled = native;
            HuntTrainUI.NativePresentation = SRankUI.NativePresentation = HuntFinderUI.NativePresentation = PointMacroUI.NativePresentation = native;
            TrainTheme.SetNativeSurface(native, NativeTrains.ActiveColorTheme, NativeTrains.IsLightGameTheme);
            TrainTheme.SharedWindowBgOpacity = Math.Clamp(Configuration.WindowBgOpacity, 0.15f, 1.0f);
            // Recording runs even when the map is closed, collapsed, or fails to draw.
            // Keep train mutations on the same UI tick as row/menu operations.
            SonarRecorder.TickSRecording(Environment.TickCount64);
            if (SKillVerifier.Drain() is { } verifyOutcome)
                SRankUI.SetActionMessage(verifyOutcome.Message);
            ScanHuntTrain();
            AAutoBroadcaster.Tick(Environment.TickCount64);
            ScanLivingSSMinion();
            Automation.Tick();
            try
            {
                HuntTrainUI.NearbyPlayersText = SRankUI.NearbyPlayersText = _nearbyPlayers.Read(
                    HuntTrainUI.HuntTrainWindowVisible || SRankUI.HuntTrainWindowVisible, Environment.TickCount64);
                _queueEstimator.TickBackground(Environment.TickCount64);
                MapUi.Draw();
                HuntTrainUI.Draw();
                SRankUI.Draw();
                if (native && !NativeTrains.Failed && Environment.TickCount64 >= _nextNativeSnapshot && NativeTrains.GameReady)
                {
                    _nextNativeSnapshot = Environment.TickCount64 + 160;
                    NativeTrains.Publish(
                        HuntTrainUI.NativeSnapshot(),
                        SRankUI.NativeSnapshot(),
                        HuntFinderUI.NativeSnapshot(),
                        PointMacroUI.NativeSnapshot(),
                        HuntTrainUI.NativeSettingsSnapshot(),
                        SRankUI.NativeSettingsSnapshot());
                }
                HuntFinderUI.Draw();
                var preview = Automation.Preview;
                HuntFinderPreviewUI.Draw(preview, preview == null ? null : Automation.GetPreviewMapImage(preview.Territory)?.Handle,
                    Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
                PointMacroUI.Draw();
                HuntTrainUI.DrawQuickBar();
                SRankUI.DrawQuickBar();
                CounterUI.Draw();
                SpawnPointFinderUI.Draw();
                PointerUI.Draw();
#if DEBUG
                DebugUI.Draw();
#endif
            }
            catch (Exception e)
            {
                PluginLog.Error(e, "DrawUI failed");
                MapUi.MapVisible = false;
                if (!native) HuntTrainUI.HuntTrainWindowVisible = false;
                CounterUI.WindowVisible = false;
                SpawnPointFinderUI.WindowVisible = false;
            }
        }

    }
}
