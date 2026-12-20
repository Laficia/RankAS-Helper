using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Gui.FlyText;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Managers.MapData.Models;
using HuntHelper.Utilities;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;


namespace HuntHelper.Managers.Hunts;

public class HuntManager : IDisposable
{
    //todo 6 new dawntrail maps? double check this later
    public static int HuntMapCount = 47;
    public readonly string ImageFolderPath;

    private readonly Dictionary<HuntRank, List<Mob>> _arrDict;
    private readonly Dictionary<HuntRank, List<Mob>> _hwDict;
    private readonly Dictionary<HuntRank, List<Mob>> _shbDict;
    private readonly Dictionary<HuntRank, List<Mob>> _sbDict;
    private readonly Dictionary<HuntRank, List<Mob>> _ewDict;
    private readonly Dictionary<HuntRank, List<Mob>> _dtDict;
    private readonly Dictionary<uint, HuntRank> _rankByModelId = new();
    private readonly Dictionary<uint, string> _englishNameByModelId = new();
    private readonly HashSet<uint> _dawntrailModelIds = new();
    private readonly Dictionary<uint, int> _aRankVersions = new();
    private readonly List<HuntRosterEntry> _aRankRoster = new();
    private readonly List<HuntRosterEntry> _sRankRoster = new();
    private readonly Dictionary<uint, int> _sRankVersions = new();
    private readonly List<HuntRelaySpecies> _relaySpecies = new();
    private readonly IReadOnlyDictionary<uint, uint> _huntTerritories;
    public IReadOnlyList<HuntRosterEntry> ARankRoster => _aRankRoster;
    public IReadOnlyList<HuntRosterEntry> SRankRoster => _sRankRoster;
    public IReadOnlyList<HuntRelaySpecies> RelaySpecies => _relaySpecies;
    public int? GetSRankVersion(uint nameId) => _sRankVersions.TryGetValue(nameId, out var version) ? version : null;
    public int? GetARankVersion(uint nameId) => _aRankVersions.TryGetValue(nameId, out var version) ? version : null;
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IChatGui _chatGui;
    private readonly IFlyTextGui _flyTextGui;
    private readonly TrainManager _trainManager;

    private readonly List<(HuntRank Rank, IBattleNpc Mob)> _currentMobs;
    private readonly List<(HuntRank Rank, IBattleNpc Mob)> _previousMobs;

    private IBattleNpc? _priorityMob;
    private HuntRank _highestRank;

    public int ACount;
    public int SCount;
    public int BCount;

    public bool NotAllImagesFound { get; private set; } = false;
    public bool ImageFolderDoesntExist { get; private set; } = false;
    public bool ErrorPopUpVisible = false;
    public string ErrorMessage = string.Empty;

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly Dictionary<string, string> MapFileNameCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dalamud.Interface.Textures.ISharedImmediateTexture> _mapTextureCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cachedMapImages = new(StringComparer.OrdinalIgnoreCase);
    private string[] _expectedMapImages = Array.Empty<string>();
    private bool _imagePreparationAttempted;
    private bool _imageDownloadsDisposed;
    private bool _replacingMapImages;
    private DateTime _mapImageReloadAfter;
    private CancellationTokenSource? _imageDownloadCancellation;
    private Task<(List<string> Errors, string Version)>? _imageDownloadTask;
    private ImageDownloader? _imageDownloader;

    public bool DownloadingImages => _imageDownloadTask != null;
    public bool HasDownloadErrors => DownloadErrors.Count > 0;
    public List<string> DownloadErrors { get; private set; } = new();
    public int CompletedImageDownloads => _imageDownloader?.CompletedDownloads ?? 0;
    public int TotalImageDownloads => _imageDownloader?.TotalDownloads ?? 0;
    public int MissingMapImageCount => _expectedMapImages.Count(file => !_cachedMapImages.Contains(file));
    public string? MapTextureError { get; private set; }
    public int CachedMapImageCount => _cachedMapImages.Count;



    private SpeechSynthesizer? _tts;
    private bool _ttsInitialized;
    private bool _ttsUnavailable;
    public bool DontUseSynthesizer
    {
        get => _ttsUnavailable;
        set => _ttsUnavailable = value;
    }
    public SpeechSynthesizer TTS => EnsureTts()!;
    public string TTSName { get; set; } = string.Empty;
    public int TTSVolume { get; set; }

    public SpeechSynthesizer? EnsureTts()
    {
        if (_ttsUnavailable) return null;
        if (_ttsInitialized) return _tts;
        _ttsInitialized = true;
        try
        {
            _tts = new SpeechSynthesizer();
            if (string.IsNullOrWhiteSpace(TTSName))
                TTSName = _tts.Voice.Name;
            _tts.Volume = TTSVolume;
        }
        catch
        {
            _tts = null;
            _ttsUnavailable = true;
        }
        return _tts;
    }

    #region chat/flytext colours - make customizable later? prob not.
    private readonly ushort _aTextColour = 12;
    private readonly ushort _bTextColour = 34;
    private readonly ushort _sTextColour = 506;
    private readonly ushort _aFlyTextColour = 10;
    private readonly ushort _bFlyTextColour = 33;
    private readonly ushort _sFlyTextColour = 16;
    #endregion

    public List<HuntTrainMob> HuntTrain { get; init; }
    public List<HuntTrainMob> ImportedTrain { get; init; }

    public List<(HuntRank Rank, IBattleNpc Mob)> CurrentMobs => _currentMobs;
    public bool IsRecordingTrain => _trainManager.RecordTrain;

    private static readonly Regex ChatPlaceholderRegex = new(
        "(?i)(<flag>|<rank>|<name>|<hpp>" +
        "|<goldstar>|<silverstar>|<warning>|<nocircle>" +
        "|<controllerbutton0>|<controllerbutton1>" +
        "|<priorityworld>|<elementallevel>" +
        "|<exclamationrectangle>|<notoriousmonster>" +
        "|<alarm>|<fanfestival>)",
        RegexOptions.Compiled);

    public event Action<HuntTrainMob>? MarkSeen;


    public HuntManager(IDalamudPluginInterface pluginInterface, TrainManager trainManager, IChatGui chatGui, IFlyTextGui flyTextGui, int ttsVolume,
        IReadOnlyDictionary<uint, uint> huntTerritories)
    {
        _arrDict = new Dictionary<HuntRank, List<Mob>>();
        _hwDict = new Dictionary<HuntRank, List<Mob>>();
        _shbDict = new Dictionary<HuntRank, List<Mob>>();
        _sbDict = new Dictionary<HuntRank, List<Mob>>();
        _ewDict = new Dictionary<HuntRank, List<Mob>>();
        _dtDict = new Dictionary<HuntRank, List<Mob>>();
        _currentMobs = new List<(HuntRank, IBattleNpc)>();
        _previousMobs = new List<(HuntRank, IBattleNpc)>();
        _pluginInterface = pluginInterface;
        _chatGui = chatGui;
        _flyTextGui = flyTextGui;
        _trainManager = trainManager;
        _huntTerritories = huntTerritories;
        TTSVolume = ttsVolume > 100 ? 100 : ttsVolume < 0 ? 0 : ttsVolume;

        HuntTrain = new List<HuntTrainMob>();
        ImportedTrain = new List<HuntTrainMob>();

        ImageFolderPath = Path.Combine(_pluginInterface.ConfigDirectory.FullName, "MapImages");
        // Keep downloads across plugin updates. Read old version caches without changing them.
        try
        {
            var assemblyFolder = _pluginInterface.AssemblyLocation.Directory!;
            ImageDownloader.ImportCachedImages(Path.Combine(assemblyFolder.FullName, "Images", "Maps"), ImageFolderPath);
            if (assemblyFolder.Parent is { } pluginFolder)
                foreach (var version in pluginFolder.EnumerateDirectories()
                    .Where(d => Version.TryParse(d.Name, out _))
                    .OrderByDescending(d => Version.Parse(d.Name)))
                    ImageDownloader.ImportCachedImages(Path.Combine(version.FullName, "Images", "Maps"), ImageFolderPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PluginLog.Warning(ex, "Could not reuse old map cache; missing maps can be downloaded again");
        }

        LoadHuntData();
        CheckImageStatus();
    }

    public void CheckImageStatus()
    {
        ImageFolderDoesntExist = !Directory.Exists(ImageFolderPath);
        _cachedMapImages.Clear();
        foreach (var file in _expectedMapImages)
            if (ImageDownloader.IsCachedImageValid(Path.Combine(ImageFolderPath, file)))
                _cachedMapImages.Add(file);
        NotAllImagesFound = _cachedMapImages.Count < _expectedMapImages.Length;
    }

    public (HuntRank Rank, IBattleNpc? Mob) GetPriorityMob()
    {
        if (_priorityMob == null) return (_highestRank, null);
        if (_currentMobs.Count == 0) return (_highestRank, null);
        if (!IsHunt(_priorityMob.NameId))
        {
            _highestRank = HuntRank.B;
            foreach (var hunt in _currentMobs) PriorityCheck(hunt.Mob);
        }
        return (_highestRank, _priorityMob);
    }
    public List<(HuntRank Rank, IBattleNpc Mob)> GetAllCurrentMobsWithRank()
    {
        return _currentMobs;
    }

    public void AddToTrain(IBattleNpc mob, uint territoryid, uint mapid, uint instance, string mapName, float zoneMapCoordSize)
    {
        if (mob.CurrentHp == 0) return;
        _trainManager.ObserveMob(mob, GetHuntRank(mob.NameId) == HuntRank.A,
            territoryid, mapid, instance, mapName, zoneMapCoordSize);
    }

    //bit much, grew big because I don't plan
    public void AddNearbyMobs(List<IBattleNpc> nearbyMobs, float zoneMapCoordSize, uint territoryId, uint mapid,
        bool aTTS, bool bTTS, bool sTTS, string aTTSmsg, string bTTSmsg, string sTTSmsg,
        bool chatA, bool chatB, bool chatS, string chatAmsg, string chatBmsg, string chatSmsg,
        bool flyTxtA, bool flyTxtB, bool flyTxtS, uint instance)
    {
        //compare with old list
        //move old mob set out
        _previousMobs.Clear();
        _previousMobs.AddRange(_currentMobs);
        _currentMobs.Clear();
        ResetPriorityMob();

        foreach (var mob in nearbyMobs)
        {   //add in new mobs to current list. 
            var rank = GetHuntRank(mob.NameId);
            _currentMobs.Add((rank, mob));

            PriorityCheck(mob, rank);

            //if exists in old mob set, skip tts + chat
            if (ContainsMob(_previousMobs, mob.NameId)) continue;

            MarkSeen?.Invoke(mob.ToHuntTrainMob(territoryId, mapid, instance, MapHelpers.GetMapName(territoryId), zoneMapCoordSize));

            //Do tts and chat stuff
            switch (rank)
            {
                case HuntRank.A:
                    NewMobFoundTTS(aTTS, aTTSmsg, mob);
                    SendChatMessage(chatA, chatAmsg, territoryId, mapid, instance, mob, zoneMapCoordSize);
                    SendFlyText(rank, mob, flyTxtA);
                    ACount++;
                    break;
                case HuntRank.B:
                    NewMobFoundTTS(bTTS, bTTSmsg, mob);
                    SendChatMessage(chatB, chatBmsg, territoryId, mapid, instance, mob, zoneMapCoordSize);
                    SendFlyText(rank, mob, flyTxtB);
                    BCount++;
                    break;
                case HuntRank.S:
                case HuntRank.SS: //don't think ss is actually used lol
                    NewMobFoundTTS(sTTS, sTTSmsg, mob);
                    SendChatMessage(chatS, chatSmsg, territoryId, mapid, instance, mob, zoneMapCoordSize);
                    SendFlyText(rank, mob, flyTxtS);
                    SCount++;
                    break;
            }
        }
    }

    #region rework later?

    //sent fly text in-game on the player  -- move these sestring colours from here and chatmsg to consts or something
    private void SendFlyText(HuntRank rank, IBattleNpc mob, bool enabled)
    {
        if (!enabled) return;
        var rankSB = new SeStringBuilder();
        var nameSB = new SeStringBuilder();
        switch (rank)
        {
            case HuntRank.A:            //didn't hyphen 'rank' here.. think it looks better
                rankSB.AddUiForeground("A RANK", _aTextColour); // pinkish-red - same as chat msg
                nameSB.AddUiForeground($"{mob.Name}", _aFlyTextColour); //tinted pinkish-red
                _flyTextGui.AddFlyText(FlyTextKind.DamageCritDh, 1, 1, 1, rankSB.BuiltString, nameSB.BuiltString, 16, 2, 0);//last 2 nums don't seem to change anything
                break;
            case HuntRank.B:
                rankSB.AddUiForeground("B RANK", _bTextColour); // blue - same as chat msg
                nameSB.AddUiForeground($"{mob.Name}", _bFlyTextColour); //tinted blue
                _flyTextGui.AddFlyText(FlyTextKind.DamageCritDh, 1, 1, 1, rankSB.BuiltString, nameSB.BuiltString, 16, 2, 0);
                break;
            case HuntRank.S:
                rankSB.AddUiForeground("S RANK", _sFlyTextColour); // dark-red - different from chat msg (goldish) because it stands out more.
                nameSB.AddUiForeground($"{mob.Name}", _sTextColour); //same gold as chat msg
                _flyTextGui.AddFlyText(FlyTextKind.DamageCritDh, 1, 1, 1, rankSB.BuiltString, nameSB.BuiltString, 16, 2, 0);
                break;
            case HuntRank.SS:
                var ssLabel = HuntMobMarkerPalette.IsSSMinion(mob.NameId) ? "SS MINION" : "SS RANK";
                rankSB.AddUiForeground(ssLabel, _sFlyTextColour);
                nameSB.AddUiForeground($"{mob.Name}", _sTextColour);
                _flyTextGui.AddFlyText(FlyTextKind.DamageCritDh, 1, 1, 1, rankSB.BuiltString, nameSB.BuiltString, 16, 2, 0);
                break;
        }
    }

    public void SendChatMessage(bool enabled, string msg, uint territoryId, uint mapid, uint instance, IBattleNpc mob, float zoneCoordSize)
    {
        if (!enabled) return;

        var rank = GetHuntRank(mob.NameId);
        var hpp = GetHPP(mob);

        //splits the string based on compiled placeholder pattern
        var splitMsg = ChatPlaceholderRegex.Split(msg);

        var sb = new SeStringBuilder();
        foreach (var s in splitMsg)
        {
            switch (s)
            {
                case "<flag>": //Why doesn't SeStringBuilder.AddMapLink have an overload that takes in placename, while SeString.CreateMapLink does? :( cause null possible?
                    var maplink = SeString.CreateMapLink(territoryId, mapid, MapHelpers.ConvertToMapCoordinate(mob.Position.X, zoneCoordSize),
                        MapHelpers.ConvertToMapCoordinate(mob.Position.Z, zoneCoordSize));
                    sb.AddUiForeground(64); //white
                    sb.Append(maplink);
                    sb.AddUiForegroundOff();
                    break;
                case "<rank>":
                    //idk just test random numbers lmao
                    if (rank == HuntRank.A) sb.AddUiForeground("A-Rank", _aTextColour); //red / pinkish
                    if (rank == HuntRank.B) sb.AddUiForeground("B-Rank", _bTextColour); //blue
                    if (rank == HuntRank.S) sb.AddUiForeground("S-Rank", _sTextColour); //gold
                    if (rank == HuntRank.SS) sb.AddUiForeground(HuntMobMarkerPalette.IsSSMinion(mob.NameId) ? "SS-Minion" : "SS-Rank", _sTextColour);
                    break;
                case "<name>":
                    var name = $"{mob.Name}{LocalizationUtil.GetInstanceGlyph(instance)}";
                    if (rank == HuntRank.A) sb.AddUiForeground(name, _aTextColour); //red / pinkish
                    if (rank == HuntRank.B) sb.AddUiForeground(name, _bTextColour); //blue
                    if (rank is HuntRank.S or HuntRank.SS) sb.AddUiForeground(name, _sTextColour); //gold
                    break;
                case "<hpp>": //change colour based on initial hp? meh
                    if (Math.Abs(hpp - 100) < 1) sb.AddUiForeground($"{hpp:0}%", 67); //green - ~100% hp
                    if (Math.Abs(hpp - 100) is <= 30 and >= 1) sb.AddUiForeground($"{hpp:0}%", 573); //yellow 70+%
                    if (Math.Abs(hpp - 100) is > 30) sb.AddUiForeground($"{hpp:0}%", 531); //red - below 70%hp
                    break;
                case "<goldstar>":
                    sb.AddIcon(BitmapFontIcon.GoldStar); //think i went a bit overboard lmao
                    break;
                case "<silverstar>":
                    sb.AddIcon(BitmapFontIcon.SilverStar);
                    break;
                case "<warning>":
                    sb.AddIcon(BitmapFontIcon.Warning);
                    break;
                case "<nocircle>":
                    sb.AddIcon(BitmapFontIcon.NoCircle);
                    break;
                case "<controllerbutton0>":
                    sb.AddIcon(BitmapFontIcon.ControllerButton0);
                    break;
                case "<controllerbutton1>":
                    sb.AddIcon(BitmapFontIcon.ControllerButton1);
                    break;
                case "<priorityworld>":
                    sb.AddIcon(BitmapFontIcon.PriorityWorld);
                    break;
                case "<elementallevel>":
                    sb.AddIcon(BitmapFontIcon.ElementalLevel);
                    break;
                case "<exclamationrectangle>":
                    sb.AddIcon(BitmapFontIcon.ExclamationRectangle);
                    break;
                case "<notoriousmonster>":
                    sb.AddIcon(BitmapFontIcon.NotoriousMonster);
                    break;
                case "<alarm>":
                    sb.AddIcon(BitmapFontIcon.Alarm);
                    break;
                case "<fanfestival>":
                    sb.AddIcon(BitmapFontIcon.FanFestival);
                    break;
                default:
                    sb.AddText(s);
                    break;
            }
        }
        _chatGui.Print(sb.BuiltString);
    }

    private void NewMobFoundTTS(bool enabled, string msg, IBattleNpc mob)
    {
        if (!enabled) return;
        var message = FormatMessageFlags(msg, mob);
        var tts = EnsureTts();
        if (tts == null) return;

        //changed to creating a new tts each time because SpeakAsync just queues up to play...
        try
        {
            var speaker = new SpeechSynthesizer();
            if (!string.IsNullOrWhiteSpace(TTSName))
            {
                try { speaker.SelectVoice(TTSName); }
                catch (ArgumentException) { TTSName = speaker.Voice.Name; }
            }
            speaker.Volume = Math.Clamp(TTSVolume, 0, 100);
            speaker.SpeakCompleted += (_, _) =>
            {
                speaker.Dispose();
                PluginLog.Verbose($"Finished message: {message} - tts disposed");
            };
            speaker.SpeakAsync(message);
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Could not play hunt TTS notification");
        }
    }

    private string FormatMessageFlags(string msg, IBattleNpc mob)
    {
        msg = msg.Replace("<rank>", $"{GetHuntRank(mob.NameId)}-Rank", true, CultureInfo.InvariantCulture);
        msg = msg.Replace("<name>", $"{mob.Name}", true, CultureInfo.InvariantCulture);
        msg = msg.Replace("<hpp>", $"{GetHPP(mob):0}", true, CultureInfo.InvariantCulture);
        return msg;
    }

    #endregion

    public List<IBattleNpc> GetCurrentMobs()
    {
        return _currentMobs.Select(hunt => hunt.Mob).ToList();
    }

    public void LoadHuntData()
    {
        var ARRJsonFiles = new List<string>
        {
            "./data/ARR-A.json",
            "./data/ARR-B.json",
            "./data/ARR-S.json",
        };

        var HWJsonFiles = new List<string>
        {
            "./data/HW-A.json",
            "./data/HW-B.json",
            "./data/HW-S.json",
        };
        var SBJsonFiles = new List<string>
        {
            "./data/SB-A.json",
            "./data/SB-B.json",
            "./data/SB-S.json",
        };
        var ShBJsonFiles = new List<string>
        {
            "./data/ShB-A.json",
            "./data/ShB-B.json",
            "./data/ShB-S.json",
        };
        var EWJsonFiles = new List<string>
        {
            "./data/EW-A.json",
            "./data/EW-B.json",
            "./data/EW-S.json"
        };
        var DTJsonFiles = new List<string>
        {
            "./data/DT-A.json",
            "./data/DT-B.json",
            "./data/DT-S.json"
        };


        LoadFilesIntoDic(new[] {
            (_arrDict, ARRJsonFiles),
            (_hwDict, HWJsonFiles),
            (_sbDict, SBJsonFiles),
            (_shbDict, ShBJsonFiles),
            (_ewDict, EWJsonFiles),
            (_dtDict, DTJsonFiles )
        });
        _rankByModelId.Clear();
        _englishNameByModelId.Clear();
        _dawntrailModelIds.Clear();
        foreach (var dictionary in new[] { _arrDict, _hwDict, _sbDict, _shbDict, _ewDict, _dtDict })
            foreach (var (rank, monsters) in dictionary)
                foreach (var monster in monsters)
                {
                    var effectiveRank = string.Equals(monster.Rank, "SS", StringComparison.OrdinalIgnoreCase) ||
                        HuntMobMarkerPalette.IsSSOrMinion(monster.ModelID)
                        ? HuntRank.SS
                        : rank;
                    _rankByModelId.TryAdd(monster.ModelID, effectiveRank);
                    _englishNameByModelId.TryAdd(monster.ModelID, monster.Name);
                    if (ReferenceEquals(dictionary, _dtDict)) _dawntrailModelIds.Add(monster.ModelID);
                }
        _aRankVersions.Clear();
        _aRankRoster.Clear();
        _sRankRoster.Clear(); _sRankVersions.Clear(); _relaySpecies.Clear();
        foreach (var (version, dictionary) in new[] { (7, _dtDict), (6, _ewDict), (5, _shbDict), (4, _sbDict), (3, _hwDict), (2, _arrDict) })
            if (dictionary.TryGetValue(HuntRank.A, out var monsters))
                foreach (var monster in monsters)
                {
                    if (!_aRankVersions.TryAdd(monster.ModelID, version)) continue;
                    var localName = MapHelpers.GetMobName(monster.ModelID, monster.Name);
                    _aRankRoster.Add(new HuntRosterEntry(version, monster.ModelID, localName, _huntTerritories.GetValueOrDefault(monster.ModelID)));
                    _relaySpecies.Add(new("A", monster.ModelID, localName, monster.Name, _huntTerritories.GetValueOrDefault(monster.ModelID), version));
                }
        foreach (var (version, dictionary) in new[] { (7, _dtDict), (6, _ewDict), (5, _shbDict), (4, _sbDict), (3, _hwDict), (2, _arrDict) })
            if (dictionary.TryGetValue(HuntRank.S, out var monsters))
                foreach (var monster in monsters)
                {
                    // Never admit SS reconnaissance minions into S-train versions, roster or relay species.
                    if (HuntMobMarkerPalette.IsSSMinion(monster.ModelID)) continue;
                    if (!_sRankVersions.TryAdd(monster.ModelID, version)) continue;
                    var localName = MapHelpers.GetMobName(monster.ModelID, monster.Name);
                    var isSSMain = HuntMobMarkerPalette.IsSSMain(monster.ModelID);
                    // Spawned SS bosses can appear in any zone of their expansion; keep territory unconstrained
                    // and exclude them from ordinary missing-S roster placeholders.
                    var territory = isSSMain ? 0u : _huntTerritories.GetValueOrDefault(monster.ModelID);
                    if (!isSSMain) _sRankRoster.Add(new(version, monster.ModelID, localName, territory));
                    _relaySpecies.Add(new(isSSMain ? "SS" : "S", monster.ModelID, localName, monster.Name, territory, version));
                }
    }

    public float GetMapZoneScale(uint mapID)
    {
        //EVERYTHING EXCEPT HEAVENSWARD HAS A SCALE OF 100, BUT FOR SOME REASON HW HAS 95, WHYYYYYY
        if (mapID is >= 397 and <= 402) return 95f;
        return 100f;
    }
    //override tostring?
    public string GetDatabaseAsString()
    {
        var text = string.Format("{0,-4} | {1,-26} | {2,-5} | {3,5}\n" +
                   "--------------------------------------------------\n", "等级", "名称", "编号", "启用");
        text += DictToString(_arrDict);
        text += DictToString(_hwDict);
        text += DictToString(_sbDict);
        text += DictToString(_shbDict);
        text += DictToString(_ewDict);
        text += DictToString(_dtDict);
        return text;
    }
    public bool IsHunt(uint modelID) => _rankByModelId.ContainsKey(modelID);

    public void Dispose()
    {
        CancelImageDownloads();
        _mapTextureCache.Clear();
        _trainManager.SaveHuntTrainRecord();
        _tts?.Dispose();
        _tts = null;
    }

    public double GetHPP(IBattleNpc mob)
    {
        return Math.Round(((1.0 * mob.CurrentHp) / mob.MaxHp) * 100, 2);
    }

    private void PriorityCheck(IBattleNpc mob) => PriorityCheck(mob, GetHuntRank(mob.NameId));

    private void PriorityCheck(IBattleNpc mob, HuntRank rank)
    {
        if (rank >= _highestRank)
        {
            _highestRank = rank;
            _priorityMob = mob;
        }
    }

    private static bool ContainsMob(List<(HuntRank Rank, IBattleNpc Mob)> list, uint nameId)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i].Mob.NameId == nameId) return true;
        return false;
    }

    private void ResetPriorityMob()
    {
        _highestRank = HuntRank.B;
        _priorityMob = null;
    }

    public HuntRank GetHuntRank(uint modelID) =>
        _rankByModelId.TryGetValue(modelID, out var rank) ? rank : HuntRank.B;

    public HuntMobVisualKind GetMobVisualKind(uint modelID) =>
        HuntMobMarkerPalette.Classify(modelID, GetHuntRank(modelID));

    private string DictToString(Dictionary<HuntRank, List<Mob>> dic)
    {
        var sb = new StringBuilder();

        foreach (var kvp in dic)
        {
            foreach (var mob in kvp.Value)
            {
                sb.Append($"{mob.Rank,-4} | {MapHelpers.GetMobName(mob.ModelID, mob.Name),-26} | {mob.ModelID,5} | {(mob.IsEnabled ? "是" : "否"),5}\n");
            }

            sb.Append('\n');
        }

        sb.Append("\n--------------------------------------------------\n");
        return sb.ToString();
    }

    private void LoadFilesIntoDic((Dictionary<HuntRank, List<Mob>> dict, List<string> filePaths)[] toLoad)
    {
        foreach (var (dict, filePaths) in toLoad) LoadFilesIntoDic(dict, filePaths);
    }

    private void LoadFilesIntoDic(Dictionary<HuntRank, List<Mob>> dict, List<string> filePaths)
    {
        foreach (var path in filePaths)
        {
            if (!File.Exists(Path.Combine(_pluginInterface.AssemblyLocation.Directory?.FullName!, path)))
            {
                ErrorPopUpVisible = true;
                ErrorMessage += $"缺少文件 {path}，请重新安装插件或补齐缺失文件。\n";
                return;
            }
        }
        var A = JsonConvert.DeserializeObject<List<Mob>>(File.ReadAllText(Path.Combine(_pluginInterface.AssemblyLocation.Directory?.FullName!, filePaths[0])));
        var B = JsonConvert.DeserializeObject<List<Mob>>(File.ReadAllText(Path.Combine(_pluginInterface.AssemblyLocation.Directory?.FullName!, filePaths[1])));
        var S = JsonConvert.DeserializeObject<List<Mob>>(File.ReadAllText(Path.Combine(_pluginInterface.AssemblyLocation.Directory?.FullName!, filePaths[2])));

        if (A != null) dict.Add(HuntRank.A, A);
        if (B != null) dict.Add(HuntRank.B, B);
        if (S != null) dict.Add(HuntRank.S, S);
    }


    public IDalamudTextureWrap? GetMapImage(string mapName)
    {
        MapTextureError = null;
        if (_imageDownloadsDisposed || DateTime.UtcNow < _mapImageReloadAfter) return null;
        var fileName = GetMapImageFileName(mapName);
        // Cache both present and missing/invalid images. Validation runs at preparation,
        // download completion and explicit retry, never once per rendered frame.
        if (fileName.Length == 0 || !_cachedMapImages.Contains(fileName)) return null;
        try
        {
            if (!_mapTextureCache.TryGetValue(fileName, out var texture))
            {
                texture = Plugin.TextureProvider.GetFromFileAbsolute(Path.Combine(ImageFolderPath, fileName));
                _mapTextureCache[fileName] = texture;
            }
            if (texture.TryGetWrap(out var wrap, out var error)) return wrap;
            MapTextureError = error?.GetBaseException().Message;
        }
        catch (Exception error)
        {
            MapTextureError = error.GetBaseException().Message;
        }
        return null;
    }

    private static string GetMapImageFileName(string mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName)) return string.Empty;
        lock (MapFileNameCache)
        {
            if (MapFileNameCache.TryGetValue(mapName, out var cached)) return cached;
        }
        var name = mapName.Replace(" ", "_") + "-data.jpg";
        var result = name.IndexOfAny(InvalidFileNameChars) < 0 ? name : string.Empty;
        lock (MapFileNameCache) MapFileNameCache[mapName] = result;
        return result;
    }

    public void EnsureMapImages(List<MapSpawnPoints> spawnpointdata)
    {
        // One automatic attempt per plugin session. Failed requests require an explicit retry.
        if (!_imagePreparationAttempted) DownloadImages(spawnpointdata);
    }

    public void DownloadImages(List<MapSpawnPoints> spawnpointdata, bool replaceExisting = false)
    {
        if (_imageDownloadsDisposed || DownloadingImages) return;
        _imagePreparationAttempted = true;
        _expectedMapImages = spawnpointdata.Select(map => GetMapImageFileName(map.MapName))
            .Where(file => file.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        DownloadErrors.Clear();
        CheckImageStatus();
        if (_expectedMapImages.Length == 0)
        {
            DownloadErrors.Add("No hunt map names were found in SpawnPointData.json.");
            return;
        }

        var urls = _expectedMapImages.Where(file => replaceExisting || !_cachedMapImages.Contains(file))
            .Select(file => Constants.BaseImageUrl + Uri.EscapeDataString(file)).ToList();
        if (urls.Count == 0) return;

        _replacingMapImages = replaceExisting;
        _imageDownloadCancellation = new CancellationTokenSource();
        var token = _imageDownloadCancellation.Token;
        var downloader = new ImageDownloader(urls, ImageFolderPath);
        _imageDownloader = downloader;
        _imageDownloadTask = Task.Run(async () =>
        {
            var errors = await downloader.BeginDownloadAsync(token, replaceExisting).ConfigureAwait(false);
            var version = errors.Count == 0 ? await MapHelpers.GetMapImageVer(token).ConfigureAwait(false) : string.Empty;
            return (errors, version);
        }, token);
    }

    // Called only by MapUI.Draw: worker tasks never update configuration, UI, or textures.
    public string? UpdateImageDownloads()
    {
        if (_imageDownloadsDisposed || _imageDownloadTask == null || !_imageDownloadTask.IsCompleted) return null;
        var completed = _imageDownloadTask;
        _imageDownloadTask = null;
        _imageDownloadCancellation?.Dispose();
        _imageDownloadCancellation = null;
        string? version = null;
        try
        {
            var result = completed.GetAwaiter().GetResult();
            DownloadErrors = result.Errors;
            if (result.Version.Length > 0) version = result.Version;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { DownloadErrors.Add(error.GetBaseException().Message); }
        CheckImageStatus();
        if (_replacingMapImages)
        {
            _mapTextureCache.Clear();
            _mapImageReloadAfter = DateTime.UtcNow.AddSeconds(2.5);
        }
        return version;
    }

    public void CancelImageDownloads()
    {
        if (_imageDownloadsDisposed) return;
        _imageDownloadsDisposed = true;
        var cancellation = _imageDownloadCancellation;
        var task = _imageDownloadTask;
        cancellation?.Cancel();
        _imageDownloadCancellation = null;
        _imageDownloadTask = null;
        if (task == null) cancellation?.Dispose();
        else _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception;
            cancellation?.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public bool IsDawntrailHunt(uint mobId) => _dawntrailModelIds.Contains(mobId);

    public string GetMobNameInEnglish(uint mobId) =>
        _englishNameByModelId.TryGetValue(mobId, out var name) ? name : "mob id not found";

}
