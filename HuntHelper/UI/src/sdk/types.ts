export type RouteId =
  | 'hub'
  | 'train-a'
  | 'train-s'
  | 'map'
  | 'finder'
  | 'macro'
  | 'macro-bar'
  | 'points'
  | 'counter'
  | 'spawns';

export type ThemeMode = 'auto' | 'dark' | 'light';
export type AccentPreset = 'glacier' | 'aurora' | 'amber' | 'rose' | 'graphite';

export interface WebUiPrefs {
  themeMode: ThemeMode;
  accentPreset: AccentPreset;
  blurScale: number;
  glassOpacity: number;
  reducedMotion: boolean;
}

export interface TabItem {
  id: number;
  text: string;
  selected: boolean;
}

export interface TrainRow {
  key: string;
  territory: number;
  instance: number;
  map: string;
  name: string;
  missing: boolean;
  dead: boolean;
  selected: boolean;
  canTeleport: boolean;
  canMove: boolean;
  moveReason: string;
  tooltip: string;
  teleportTooltip: string;
  worldId: number;
  worldName: string;
  isLeaderCurrent: boolean;
  trigger: string;
  travelTarget: boolean;
  originIcon: 'none' | 'sonar' | 'nest';
  updateIcon: 'none' | 'sonar' | 'nest';
  useRiftMacro: boolean;
}

export interface TrainLeaderView {
  enabled: boolean;
  currentKey: string;
  current: string;
  next: string;
  clock: string;
  countdown: string;
  progress: string;
  canUndo: boolean;
  feedback: string;
  canReport: boolean;
  canNext: boolean;
  currentTrigger: string;
  nextTrigger: string;
  routePreview: string;
  startsCountdown: boolean;
  canThank: boolean;
  reportPreview: string;
  nextPreview: string;
  thanksPreview: string;
  currentCallPreview: string;
  currentStation: number;
  totalStations: number;
  completedStations: number;
  currentCoordsPreview: string;
}

export interface TrainBackupItem {
  id: string;
  createdUtc: string;
  operation: string;
  worldCount: number;
  recordCount: number;
}

export interface TrainSettings {
  showMissingRoster: boolean;
  showInChat: boolean;
  convertCoords: boolean;
  separateNames: boolean;
  captureSonar: boolean;
  captureNest: boolean;
  syncKills: boolean;
  deathMonitor: boolean;
  openMap: boolean;
  teleportCmd: boolean;
  ipcOpen: boolean;
  useNativeWindows: boolean;
}

export interface CrystalConductorSnapshot {
  active: boolean;
  paused: boolean;
  phase: string;
  phaseLabel: string;
  status: string;
  worldId: number;
  worldName: string;
  currentName: string;
  currentMap: string;
  currentTerritory: number;
  currentMobId: number;
  currentHpPercent: number;
  currentSeen: boolean;
  nextAnnounced: boolean;
  shoutSent: boolean;
  nextName: string;
  nextMap: string;
  remainingCount: number;
  totalCount: number;
}

export interface TrainSnapshot {
  visible: boolean;
  rank: 'A' | 'S';
  world: number;
  currentWorld: string;
  nearbyPlayers: string;
  recording: boolean;
  patrol: boolean;
  moving: boolean;
  verifying: boolean;
  status: string;
  recordingSummary: string;
  queueEstimate: string;
  allWorlds: boolean;
  allFilterLabel: string;
  sAllFilters?: TabItem[] | null;
  worlds: TabItem[];
  versions: TabItem[];
  rows: TrainRow[];
  clear: {
    token: string;
    rank: string;
    scope: string;
    count: number;
    worldCount: number;
    allWorlds: boolean;
  } | null;
  leader: TrainLeaderView | null;
  exportCode: string;
  importCount: number;
  importPreview: { worldName: string; mapName: string; name: string; dead: boolean; instance: number }[];
  backups: TrainBackupItem[];
  settings: TrainSettings;
  crystalConductor?: CrystalConductorSnapshot | null;
}

export interface MapSnapshot {
  visible: boolean;
  territoryId: number;
  mapId: number;
  territoryName: string;
  instance: number;
  worldName: string;
  maxCoord: number;
  scale: number;
  recording: boolean;
  useMapImages: boolean;
  mapImageOpacity: number;
  windowOpacity: number;
  showOptions: boolean;
  showWorldName: boolean;
  showZoneName: boolean;
  displayA: boolean;
  displayB: boolean;
  displayS: boolean;
  enableBackgroundScan: boolean;
  saveSpawnData: boolean;
  useRankMobColours: boolean;
  allRadiusModifier: number;
  mobIconRadiusModifier: number;
  spawnPointRadiusModifier: number;
  playerIconRadiusModifier: number;
  detectionCircleModifier: number;
  colours: {
    spawn: string;
    b: string;
    a: string;
    s: string;
    ss: string;
    ssMinion: string;
    player: string;
    detection: string;
    direction: string;
  };
  alerts: {
    ttsA: boolean;
    ttsB: boolean;
    ttsS: boolean;
    chatA: boolean;
    chatB: boolean;
    chatS: boolean;
    flyA: boolean;
    flyB: boolean;
    flyS: boolean;
    pointA: boolean;
    pointB: boolean;
    pointS: boolean;
    pointerScale: number;
    ttsVolume: number;
    ttsAMessage: string;
    ttsBMessage: string;
    ttsSMessage: string;
    chatAMessage: string;
    chatBMessage: string;
    chatSMessage: string;
  };
  stats: { a: number; b: number; s: number };
  player: { x: number; y: number; rotation: number } | null;
  spawnPoints: {
    index: number;
    x: number;
    y: number;
    a: boolean;
    b: boolean;
    s: boolean;
    taken: boolean;
    matches: boolean;
  }[];
  mobs: {
    entityId: number;
    nameId: number;
    name: string;
    rank: string;
    kind: string;
    color: string;
    x: number;
    y: number;
    hpPercent: number;
    dead: boolean;
  }[];
  imageStatus: string;
}

export interface FinderSnapshot {
  visible: boolean;
  active: boolean;
  paused: boolean;
  quickPatrol: boolean;
  actionLabel: string;
  status: string;
  mode: 'dr' | 'preset' | 'patrol';
  expansion: number;
  multiWorld: boolean;
  travelProvider: string;
  travelHelp: string;
  travelError: string;
  coverageError: string;
  worldCatalogError: string;
  currentDc: string;
  dataCenters: string[];
  selectedWorldIds: number[];
  worlds: { id: number; name: string; dc: string; selected: boolean; order: number }[];
  versions: { id: number; label: string }[];
  maps: { territoryId: number; name: string; expansion: number; versionLabel: string; selected: boolean }[];
  selectedMapCount: number;
  patrolSummary: string;
  options: {
    useRecorded: boolean;
    recheckMissing: boolean;
    deathMonitoring: boolean;
    rankA: boolean;
    rankB: boolean;
    mount: boolean;
    takeoff: boolean;
    smartTeleport: boolean;
    teleportSeconds: number;
    adaptiveDetection: boolean;
    radius: number;
    waitSeconds: number;
  };
  recording: {
    version: number;
    canStart: boolean;
    status: string;
    dataCenter: string;
    selectedWorlds: number[];
    worlds: { id: number; name: string; dc: string; selected: boolean }[];
  } | null;
  preview: {
    territoryId: number;
    worldName: string;
    mapName: string;
    status: string;
    pathStatus: string;
    mapScale: number;
    foundA: number;
    points: { x: number; y: number; covered: boolean; passed: boolean }[];
    player: { x: number; y: number };
    monsters: { x: number; y: number }[];
  } | null;
  isDr: boolean;
  isPatrol: boolean;
}

export interface MacroSnapshot {
  visible: boolean;
  sourceRank: string;
  selectedId: string;
  busy: boolean;
  status: string;
  deletePendingId: string | null;
  deletePendingName: string;
  collection: {
    id: string;
    name: string;
    tab: string;
    builtIn: boolean;
    copyOnly: boolean;
    preview: string;
    rank: string;
  }[];
  customPages: {
    id: string;
    name: string;
    tab: string;
    copyOnly: boolean;
    draftName: string;
    draftText: string;
    pinned: boolean;
    preview: string;
  }[];
  templates: { id: string; name: string; text: string; copyOnly: boolean; rendered: string }[];
  selectedTemplateId: string;
  shouts: { id: string; label: string; text: string }[];
  etInput: string;
  etResult: string;
  variableHelp: string;
  commandHelp: string;
  quickTokens: { token: string; tip: string }[];
  targetPlayer: { name: string; worldId: number; worldName: string } | null;
  triggerPresets: { index: number; name: string; worldId: number; worldName: string }[];
  triggerHistory: { index: number; name: string; worldId: number; worldName: string }[];
  selectedSMobName: string;
  selectedSMobWorld: string;
}

export interface PointsSnapshot {
  visible: boolean;
  activeTab: 'rift' | 'afk' | 'kirlirger' | 'ss';
  dataCenters: string[];
  riftDc: string;
  riftLoading: boolean;
  riftCooldown: number;
  riftError: string;
  riftMapMode: boolean;
  riftMacro: string;
  riftStatus: string;
  rift: {
    fetchedAt: string;
    fromCache: boolean;
    totalForced: number;
    totalOpen: number;
    totalWorlds: number;
    gridDimension: number;
    warningNote: string;
    sourceSummary: string;
    allPoints: { id: number; x: number; y: number }[];
    stops: {
      key: string;
      dc: string;
      worldName: string;
      instance: number;
      stage: string;
      percent: number;
      tag: string;
      detail: string;
      pointId: number;
      x: number;
      y: number;
      greenCount: number;
      opensAt: string;
      forcedAt: string;
    }[];
    cooling: { dc: string; worldName: string; instance: number; percent: number; tag: string; opensAt: string }[];
  } | null;
  afkDc: string;
  afkIncludeSoon: boolean;
  afkSelectedZone: number;
  afkLoading: boolean;
  afkCooldown: number;
  afkError: string;
  afk: {
    fetchedAt: string;
    blocks: {
      index: number;
      expansion: string;
      name: string;
      zone: string;
      territoryId: number;
      forcedCount: number;
      openCount: number;
      soonCount: number;
      coolingCount: number;
      gridDimension: number;
      allPoints: { id: number; x: number; y: number }[];
      activePoints: {
        id: number;
        x: number;
        y: number;
        worlds: { dc: string; worldName: string; stage: string; percent: number; shortTag: string; subText: string }[];
      }[];
    }[];
  } | null;
  kirlDc: string;
  kirlLoading: boolean;
  kirlCooldown: number;
  kirlError: string;
  kirl: {
    fetchedAt: string;
    totalForced: number;
    totalOpenOrForced: number;
    totalWorlds: number;
    condition: string;
    warningNote: string;
    nextWindows: { begin: string; end: string; durationMin: number; active: boolean }[];
    dcs: {
      name: string;
      forced: number;
      open: number;
      worlds: { worldName: string; stage: string; windowPercent: number; currentPercent: number; tag: string; openAt: string }[];
    }[];
    activePoints: { id: number; x: number; y: number; count: number; worlds: { name: string; stage: string; tag: string }[] }[];
  } | null;
  ss: {
    listenEnabled: boolean;
    autoBroadcast: boolean;
    bossAutoBroadcast: boolean;
    followCurrentZone: boolean;
    activeAlertTerritory: number | null;
    activeBossTerritory: number | null;
    minionMacro: string;
    bossMacro: string;
    selectedTerritory: number;
    selectedZone: {
      territoryId: number;
      expansion: string;
      zoneName: string;
      minionName: string;
      bossName: string;
      bossPoint: { x: number; y: number };
      points: { index: number; x: number; y: number }[];
    } | null;
    zones: { territoryId: number; expansion: string; zoneName: string; minionName: string; bossName: string; isCurrent: boolean }[];
  };
}

export interface CounterSnapshot {
  visible: boolean;
  mode: 'tally' | 'wee' | 'nunyunuwi' | 'empty';
  territoryId: number;
  zoneName: string;
  countInBackground: boolean;
  rows?: { name: string; count: number }[];
  startTime?: string;
  endTime?: string;
  countdown?: string;
  countdownUrgent?: boolean;
  lastFailed?: string;
  fates?: { id: number; name: string; progress: number; state: string; timeRemaining: number; timeText: string; severity: string }[];
  note: string;
}

export interface SpawnsSnapshot {
  visible: boolean;
  filter: string;
  recordAll: boolean;
  rows: { mapId: number; mapName: string; recording: boolean; pointCount: number; takenCount: number }[];
  importPreview: { mapId: number; mapName: string; pointCount: number }[];
}

export interface HubSnapshot {
  openRoutes: Record<string, boolean>;
  prefs: WebUiPrefs;
}
