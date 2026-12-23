using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;

namespace HuntHelper.Utilities;

public sealed record SSMinionZone(
    uint TerritoryId,
    string Expansion,
    string ZoneName,
    string MinionName,
    uint BossNameId,
    string BossName,
    Vector2 BossPoint,
    IReadOnlyList<Vector2> Points);

public sealed record SSMinionMacroLine(
    string TemplateLine,
    int FlagSlot); // 0 = no numbered flag, 1..4 = <flag1>..<flag4>

/// <summary>
/// Built-in fixed spawn locations for FFXIV 5.0 / 6.0 / 7.0 SS-rank reconnaissance minions
/// and their fixed SS-rank boss spawn locations, plus multi-flag (&lt;flag1&gt;..&lt;flag4&gt;) helpers.
/// </summary>
public static class SSMinionCatalog
{
    /// <summary>感觉到了强大的恶名精英的气息…… (fires when all 4 minions are defeated and SS spawns)</summary>
    public const uint BossSpawnedLogMessageId = 9331;

    /// <summary>特殊恶名精英的手下开始了侦察活动…… (4 minions spawned)</summary>
    public const uint ReconStartedLogMessageId = 9332;

    /// <summary>特殊恶名精英的手下侦察结束回去了…… (minions timed out or reset — SS failed to spawn)</summary>
    public const uint ReconFailedLogMessageId = 9334;

    public const string DefaultMacro =
        "/sh SS级恶名精英已触发，小怪请在五分钟内建立仇恨，请在人数足够时再开怪，开怪后请勿拉脱！<wait.2>\n" +
        "/sh 本图SS级恶名精英已触发，请前往以下位置击杀前置小怪 <wait.2>\n" +
        "/sh ■■■1号■■■<flag1> <wait.2>\n" +
        "/sh ■■■2号■■■<flag2> <wait.2>\n" +
        "/sh ■■■3号■■■<flag3> <wait.2>\n" +
        "/sh ■■■4号■■■<flag4>";

    public const string DefaultBossMacro = "/sh \uE083\uE083<名字>位置<flag>";

    private static readonly Regex NumberedFlagRegex = new(@"<flag([1-4])>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<SSMinionZone> Zones =
    [
        // 7.0 Dawntrail — 水晶化身 (13407) -> 水晶化身之王 (13406)
        new(1187, "7.0", "奥阔帕恰山", "水晶化身", HuntMobMarkerPalette.SSArchAethereaterId, "水晶化身之王",
            new(26.0f, 27.9f), [new(18.3f, 17.8f), new(25.7f, 13.9f), new(15.5f, 28.7f), new(34.7f, 28.4f)]),
        new(1188, "7.0", "克扎玛乌卡湿地", "水晶化身", HuntMobMarkerPalette.SSArchAethereaterId, "水晶化身之王",
            new(13.8f, 14.8f), [new(16.7f, 7.3f), new(33.2f, 8.2f), new(15.7f, 32.7f), new(29.7f, 24.5f)]),
        new(1189, "7.0", "亚克特尔树海", "水晶化身", HuntMobMarkerPalette.SSArchAethereaterId, "水晶化身之王",
            new(29.7f, 19.0f), [new(17.0f, 13.7f), new(35.6f, 22.4f), new(28.1f, 24.7f), new(12.7f, 35.6f)]),
        new(1190, "7.0", "夏劳尼荒野", "水晶化身", HuntMobMarkerPalette.SSArchAethereaterId, "水晶化身之王",
            new(13.3f, 13.3f), [new(11.6f, 8.5f), new(23.3f, 13.3f), new(14.8f, 31.0f), new(34.2f, 31.7f)]),
        new(1191, "7.0", "遗产之地", "水晶化身", HuntMobMarkerPalette.SSArchAethereaterId, "水晶化身之王",
            new(17.5f, 20.4f), [new(14.2f, 17.6f), new(14.9f, 34.6f), new(30.2f, 9.6f), new(32.2f, 22.7f)]),
        new(1192, "7.0", "活着的记忆", "水晶化身", HuntMobMarkerPalette.SSArchAethereaterId, "水晶化身之王",
            new(34.4f, 26.3f), [new(11.1f, 18.4f), new(27.3f, 7.0f), new(19.7f, 30.8f), new(28.5f, 36.5f)]),

        // 6.0 Endwalker — 克尔的侍从 (10616) -> 克尔 (10615)
        new(956, "6.0", "迷津", "克尔的侍从", HuntMobMarkerPalette.SSKerId, "克尔",
            new(25.0f, 16.0f), [new(24.0f, 8.8f), new(35.5f, 18.0f), new(8.8f, 22.0f), new(25.5f, 33.5f)]),
        new(957, "6.0", "萨维奈岛", "克尔的侍从", HuntMobMarkerPalette.SSKerId, "克尔",
            new(24.3f, 16.8f), [new(12.0f, 16.1f), new(22.8f, 10.2f), new(16.7f, 29.3f), new(33.5f, 24.6f)]),
        new(958, "6.0", "加雷马", "克尔的侍从", HuntMobMarkerPalette.SSKerId, "克尔",
            new(19.7f, 23.8f), [new(17.4f, 9.8f), new(32.9f, 9.0f), new(21.8f, 33.0f), new(33.0f, 28.7f)]),
        new(959, "6.0", "叹息海", "克尔的侍从", HuntMobMarkerPalette.SSKerId, "克尔",
            new(18.7f, 30.4f), [new(11.9f, 20.7f), new(12.3f, 36.0f), new(29.6f, 35.4f), new(33.0f, 23.0f)]),
        new(960, "6.0", "天外天垓", "克尔的侍从", HuntMobMarkerPalette.SSKerId, "克尔",
            new(15.0f, 29.0f), [new(16.3f, 16.6f), new(32.4f, 10.3f), new(10.4f, 31.8f), new(23.4f, 32.7f)]),
        new(961, "6.0", "厄尔庇斯", "克尔的侍从", HuntMobMarkerPalette.SSKerId, "克尔",
            new(22.7f, 19.8f), [new(17.2f, 6.8f), new(29.0f, 7.0f), new(37.0f, 13.6f), new(8.3f, 35.6f)]),

        // 5.0 Shadowbringers — 得到宽恕的流言 (8916) -> 得到宽恕的叛乱 (8915)
        new(813, "5.0", "雷克兰德", "得到宽恕的流言", HuntMobMarkerPalette.SSForgivenRebellionId, "得到宽恕的叛乱",
            new(23.0f, 22.0f), [new(10.0f, 25.0f), new(13.0f, 10.0f), new(33.0f, 12.0f), new(30.0f, 36.0f)]),
        new(814, "5.0", "珂露西亚岛", "得到宽恕的流言", HuntMobMarkerPalette.SSForgivenRebellionId, "得到宽恕的叛乱",
            new(35.0f, 10.0f), [new(8.0f, 29.0f), new(12.0f, 15.0f), new(23.0f, 15.0f), new(33.0f, 32.0f)]),
        new(815, "5.0", "安穆·艾兰", "得到宽恕的流言", HuntMobMarkerPalette.SSForgivenRebellionId, "得到宽恕的叛乱",
            new(27.3f, 35.7f), [new(14.0f, 32.0f), new(13.5f, 12.0f), new(30.5f, 10.0f), new(30.0f, 25.0f)]),
        new(816, "5.0", "伊尔美格", "得到宽恕的流言", HuntMobMarkerPalette.SSForgivenRebellionId, "得到宽恕的叛乱",
            new(13.0f, 23.0f), [new(6.0f, 30.0f), new(32.0f, 11.0f), new(25.0f, 22.0f), new(24.0f, 37.0f)]),
        new(817, "5.0", "拉凯提卡大森林", "得到宽恕的流言", HuntMobMarkerPalette.SSForgivenRebellionId, "得到宽恕的叛乱",
            new(24.5f, 37.0f), [new(15.0f, 36.0f), new(8.0f, 22.0f), new(19.0f, 22.0f), new(30.0f, 13.0f)]),
        new(818, "5.0", "黑风海", "得到宽恕的流言", HuntMobMarkerPalette.SSForgivenRebellionId, "得到宽恕的叛乱",
            new(13.0f, 22.0f), [new(8.0f, 7.0f), new(26.0f, 9.5f), new(38.0f, 14.0f), new(33.7f, 30.1f)]),
    ];

    private static readonly Dictionary<uint, SSMinionZone> ByTerritory = BuildLookup();

    private static Dictionary<uint, SSMinionZone> BuildLookup()
    {
        var map = new Dictionary<uint, SSMinionZone>(Zones.Count);
        foreach (var z in Zones) map[z.TerritoryId] = z;
        return map;
    }

    public static bool TryGetZone(uint territoryId, out SSMinionZone zone) =>
        ByTerritory.TryGetValue(territoryId, out zone!);

    /// <summary>
    /// Splits a multi-line SS minion broadcast template into per-line entries where &lt;flag1&gt;..&lt;flag4&gt;
    /// are normalized to &lt;flag&gt; and paired with their 1-based slot index.
    /// </summary>
    public static IReadOnlyList<SSMinionMacroLine> ParseLines(string template, bool forceEcho = false)
    {
        if (string.IsNullOrWhiteSpace(template))
            throw new ArgumentException("请先填写 SS 播报宏模板");

        var rawLines = template.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var result = new List<SSMinionMacroLine>();
        foreach (var raw in rawLines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var matches = NumberedFlagRegex.Matches(line);
            var slot = 0;
            if (matches.Count > 0)
            {
                slot = int.Parse(matches[0].Groups[1].Value);
                for (int i = 1; i < matches.Count; i++)
                {
                    if (int.Parse(matches[i].Groups[1].Value) != slot)
                        throw new ArgumentException("同一行只能包含一个编号的 <flag1>~<flag4>，多个点位请分行填写");
                }
                line = NumberedFlagRegex.Replace(line, "<flag>");
            }

            if (forceEcho && HuntPointMacro.IsChatCommand(line))
            {
                var firstSpace = line.IndexOf(' ');
                if (firstSpace > 0) line = "/e [SS测试] " + line[(firstSpace + 1)..].TrimStart();
            }

            result.Add(new(line, slot));
        }

        if (result.Count == 0) throw new ArgumentException("SS 播报宏不能为空");
        if (result.Count > 15) throw new ArgumentException("SS 播报宏最多 15 行");
        return result;
    }
}

public enum SSLogOutcome { None, ReconStarted, ReconFailed, BossSpawned }

/// <summary>
/// Pure, deterministic state machine for SS minion recon -> boss spawn detection.
/// Ensures SS boss broadcast fires ONLY after a confirmed recon session completes (9331)
/// and NEVER fires on recon withdrawal/failure (9334), timeout, zone/world change, or ordinary S spawns.
/// </summary>
public sealed class SSMinionSessionTracker
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(12);

    private readonly TimeSpan _timeout;
    private uint? _reconTerritory;
    private uint _reconWorld;
    private DateTimeOffset _reconStartedAt;

    public SSMinionSessionTracker(TimeSpan? timeout = null) => _timeout = timeout ?? DefaultTimeout;

    public bool IsReconActive(uint territoryId, uint worldId, DateTimeOffset now) =>
        _reconTerritory == territoryId && _reconWorld == worldId && now >= _reconStartedAt && now - _reconStartedAt <= _timeout;

    public void ArmFromSighting(uint territoryId, uint worldId, DateTimeOffset now)
    {
        if (!SSMinionCatalog.TryGetZone(territoryId, out _)) return;
        if (IsReconActive(territoryId, worldId, now)) return;
        _reconTerritory = territoryId;
        _reconWorld = worldId;
        _reconStartedAt = now;
    }

    public void OnTerritoryChanged(uint newTerritory)
    {
        if (_reconTerritory.HasValue && _reconTerritory.Value != newTerritory) Clear();
    }

    public void Clear()
    {
        _reconTerritory = null;
        _reconWorld = 0;
        _reconStartedAt = default;
    }

    public SSLogOutcome HandleLogMessage(uint logMessageId, uint territoryId, uint worldId, DateTimeOffset now)
    {
        if (!SSMinionCatalog.TryGetZone(territoryId, out _)) return SSLogOutcome.None;

        if (logMessageId == SSMinionCatalog.ReconStartedLogMessageId)
        {
            _reconTerritory = territoryId;
            _reconWorld = worldId;
            _reconStartedAt = now;
            return SSLogOutcome.ReconStarted;
        }

        if (logMessageId == SSMinionCatalog.ReconFailedLogMessageId)
        {
            if (_reconTerritory == territoryId)
            {
                Clear();
                return SSLogOutcome.ReconFailed;
            }
            return SSLogOutcome.None;
        }

        if (logMessageId == SSMinionCatalog.BossSpawnedLogMessageId)
        {
            if (!IsReconActive(territoryId, worldId, now))
                return SSLogOutcome.None;
            Clear();
            return SSLogOutcome.BossSpawned;
        }

        return SSLogOutcome.None;
    }
}
