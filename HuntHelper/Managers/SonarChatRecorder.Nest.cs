using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public sealed partial class SonarChatRecorder
{
    internal NestLiveReader? NestReader { get; set; }
    internal Func<CancellationToken, Task<IReadOnlyList<NestLiveEntry>>>? ReadNest { get; set; }
    internal Func<IReadOnlyList<uint>, double, CancellationToken, Task<IReadOnlyList<NestLiveEntry>>>? ReadNestALiveHistory { get; set; }
    private sealed class NestCapture(uint world, long generation = 0)
    {
        // Zero is the all-world S stream. Only a finder run is bound to a particular visit.
        public uint World { get; } = world;
        public long Generation { get; } = generation;
        public string Status { get; set; } = string.Empty;
        public bool Error { get; set; }
        public bool HistoryChecked { get; set; }
        public string HistoryStatus { get; set; } = "";
        public bool LiveHistoryChecked { get; set; }
        public string LiveHistoryStatus { get; set; } = "";
        public bool SnapshotDone { get; set; }
        public HashSet<(uint World, uint Mob, uint Territory, uint Instance)> Seen { get; } = new();
    }

    private CancellationTokenSource? _nestSession;
    private Task<IReadOnlyList<NestLiveEntry>>? _nestRequest;
    private Task<IReadOnlyList<NestLiveEntry>>? _aLiveHistoryRequest;
    private NestCapture? _aLiveHistoryOwner;
    private double _aLiveHistoryHours = 24.0;
    private double _aLiveHistoryLastHours;
    private string _aLiveHistoryLastScope = string.Empty;
    private long _nextALiveHistoryCheck, _nextALiveHistoryQuery, _aLiveHistoryLastQueryAt;
    private IReadOnlyList<NestLiveEntry>? _latestNest;
    private NestCapture? _nestA, _nestS, _requestA, _requestS;
    private long _nextNest, _nextNestWorldCheck, _nextALiveAllowed, _lastManualNestRequest;
    private bool _hasNestRequest;
    internal string CombinedAStatus => CombinedStatus(CombinedStatus(CombinedStatus(AStatus, _nestA?.Status), _nestA?.LiveHistoryStatus), _nestA?.HistoryStatus);
    internal string CombinedSStatus => CombinedStatus(SStatus, _nestS?.Status);
    internal string CompactAStatus => FormatCompactSyncStatus(AStatus, _nestA?.Status, _config.HuntTrainCaptureSonar, _config.HuntTrainCaptureNest, _nestA?.LiveHistoryStatus);
    internal string CompactSStatus => FormatCompactSyncStatus(SStatus, _nestS?.Status, _config.SRankTrain.HuntTrainCaptureSonar, _config.SRankTrain.HuntTrainCaptureNest);

    private static string CombinedStatus(string sonar, string? nest) => string.IsNullOrEmpty(nest) ? sonar :
        string.IsNullOrEmpty(sonar) ? nest : $"{sonar} · {nest}";

    internal static string FormatCompactSyncStatus(string? sonar, string? nest, bool sonarEnabled, bool nestEnabled, string? nestHistory = null)
    {
        var parts = new List<string>(3);
        if (sonarEnabled)
        {
            var s = ShortenSonarStatus(sonar);
            if (s.Length > 0) parts.Add(s);
        }
        if (nestEnabled)
        {
            var n = ShortenNestStatus(nest);
            if (n.Length > 0) parts.Add(n);
            var h = ShortenNestHistoryStatus(nestHistory);
            if (h.Length > 0) parts.Add(h);
        }
        return string.Join(" · ", parts);
    }

    private static string ShortenNestHistoryStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return string.Empty;
        if (status.Contains("正在补全")) return "历史补全中";
        if (status.Contains("限流")) return "历史限流";
        var idx = status.IndexOf("新增 ", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var rest = status[(idx + 3)..];
            var end = rest.IndexOf(' ');
            if (end > 0 && int.TryParse(rest[..end], out var added) && added > 0)
                return $"历史+{added}";
        }
        return string.Empty;
    }

    private static string ShortenSonarStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return string.Empty;
        if (status.Contains("未加载")) return "Sonar未加载";
        if (status.Contains("追踪范围")) return "Sonar已请求(限范围)";
        if (status.Contains("暂时无法请求")) return "Sonar本地读取";
        if (status.Contains("已请求同步"))
        {
            var idx = status.IndexOf("已补录 ", StringComparison.Ordinal);
            if (idx >= 0)
            {
                var rest = status[(idx + 4)..];
                var end = rest.IndexOf(' ');
                if (end > 0 && int.TryParse(rest[..end], out var count) && count > 0)
                    return $"Sonar+{count}";
            }
            return "Sonar已请求";
        }
        if (status.Contains("已补录 "))
        {
            var idx = status.IndexOf("已补录 ", StringComparison.Ordinal);
            var rest = status[(idx + 4)..];
            var end = rest.IndexOf(' ');
            if (end > 0 && int.TryParse(rest[..end], out var count))
                return count > 0 ? $"Sonar+{count}" : "Sonar已同步";
        }
        if (status.Contains("已录入") || status.Contains("已更新")) return "Sonar已收录";
        if (status.Contains("暂无存活")) return "Sonar已同步";
        return string.Empty;
    }

    private static string ShortenNestStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return string.Empty;
        if (status.Contains("正在同步")) return "雀巢同步中";
        if (status.Contains("不可用")) return "雀巢重试中";
        if (status.Contains("暂无存活")) return "雀巢0";
        var idx = status.IndexOf("新增 ", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var rest = status[(idx + 3)..];
            var end = rest.IndexOf(' ');
            if (end > 0 && int.TryParse(rest[..end], out var added))
                return added > 0 ? $"雀巢+{added}" : "雀巢已同步";
        }
        return string.Empty;
    }

    private const long ManualNestSyncCooldownMs = 300_000; // 5-minute cooldown for manual Nest refreshes

    private void RequestManualNestSync(bool sRank, long now)
    {
        if (!_client.IsLoggedIn || ResolveMap == null || (NestReader == null && ReadNest == null)) return;
        if (sRank && !CaptureNestS || !sRank && !CaptureNestA) return;
        // Drain any already-completed transfer before evaluating cooldown so fresh data is immediately reusable.
        if (_nestRequest is { IsCompleted: true }) TickNest(now);
        var nestCooldownReady = !_hasNestRequest || now - _lastManualNestRequest >= ManualNestSyncCooldownMs;
        if (sRank)
        {
            _nestS ??= new(0);
            if (_nestRequest is { IsCompleted: false })
            {
                _requestS = _nestS;
                if (string.IsNullOrEmpty(_nestS.Status)) _nestS.Status = "雀巢：正在同步…";
                return;
            }
            if (nestCooldownReady)
            {
                // Preserve Seen across manual refreshes so a row the user deleted is never reinserted.
                _nestS.SnapshotDone = false;
                _nestS.Status = "雀巢：正在同步…";
                _requestS = null;
                _nextNest = now;
                _nextALiveAllowed = now;
                _lastManualNestRequest = now;
                _hasNestRequest = true;
                TickNest(now);
            }
            else if (_latestNest != null)
            {
                _nestS.SnapshotDone = true;
                ApplyNest(_nestS, _latestNest);
            }
            else
            {
                var remainSec = Math.Max(1, (int)Math.Ceiling((ManualNestSyncCooldownMs - (now - _lastManualNestRequest)) / 1000.0));
                _nestS.Status = $"雀巢冷却中（{remainSec}s 后可手动重刷）";
            }
            return;
        }
        if (_nestRequest is { IsCompleted: false })
        {
            if (_nestA != null) _requestA = _nestA;
            return;
        }
        if (nestCooldownReady)
        {
            if (_nestA != null) { _nestA.LiveHistoryChecked = false; _nestA.SnapshotDone = false; }
            _nextNest = now;
            _nextALiveAllowed = now;
            if (now < _nextALiveHistoryCheck) _nextALiveHistoryCheck = now;
            _lastManualNestRequest = now;
            _hasNestRequest = true;
            TickNest(now);
        }
        else if (_nestA != null)
        {
            if (_latestNest != null) ApplyNest(_nestA, _latestNest);
            else
            {
                var remainSec = Math.Max(1, (int)Math.Ceiling((ManualNestSyncCooldownMs - (now - _lastManualNestRequest)) / 1000.0));
                _nestA.Status = $"雀巢冷却中（{remainSec}s 后可手动重刷）";
            }
        }
    }

    private void StopNest()
    {
        _nestSession?.Cancel();
        _nestSession?.Dispose();
        _nestSession = null;
        _nestA = _nestS = _requestA = _requestS = _aLiveHistoryOwner = null;
        // Retain _latestNest, _nextNest, _nextALiveAllowed and _nextALiveHistoryQuery across stop/start
        // so toggling recording or changing worlds never bypasses the shared polling interval.
        if (_nestRequest is { IsCompleted: true }) _nestRequest = null;
        if (_aLiveHistoryRequest is { IsCompleted: true }) _aLiveHistoryRequest = null;
        _nextNestWorldCheck = _nextALiveHistoryCheck = 0;
    }

    private bool CaptureNestA => _a.CanRecord && _config.HuntTrainCaptureNest;
    private bool CaptureNestS => _s.RecordTrain && _config.SRankTrain.HuntTrainCaptureNest;

    private void JoinNest(NestCapture capture, ref NestCapture? subscriber, long now)
    {
        // Reuse an in-flight or recent all-world snapshot instead of hitting Nest again.
        if (subscriber == null && (_nestRequest != null || (_latestNest != null && now < _nextNest)))
        {
            subscriber = capture;
            if (_nestRequest == null && _latestNest != null)
            {
                capture.SnapshotDone = true;
                ApplyNest(capture, _latestNest);
            }
        }
    }

    // Only the HTTP read runs in the background. Each subscriber is tied to a single
    // recording session, so stopping A cannot cancel S or consume an old world's reply.
    private void TickNest(long now)
    {
        var a = CaptureNestA;
        var s = CaptureNestS;
        if ((!a && !s) || !_client.IsLoggedIn || ResolveMap == null || (NestReader == null && ReadNest == null && ReadNestALiveHistory == null))
        {
            if (_nestSession != null || _nestRequest != null || _aLiveHistoryRequest != null || _nestA != null || _nestS != null) StopNest();
            return;
        }
        if (!a) { _nestA = null; _aLiveHistoryOwner = null; _nextNestWorldCheck = _nextALiveHistoryCheck = 0; }
        if (!s) _nestS = null;
        if (s && _nestS == null)
        {
            _nestS = new(0);
            JoinNest(_nestS, ref _requestS, now);
        }

        try
        {
            // CurrentWorldId resolves game sheet strings. Check it at most once per second
            // while idle, and always recheck before scheduling or applying a response.
            var scopeChanged = _nestA != null && _nestA.Generation != _a.RecordingGeneration;
            if (a && (scopeChanged || now >= _nextNestWorldCheck || _nestRequest is { IsCompleted: true } ||
                _nestRequest == null && now >= _nextNest))
            {
                _nextNestWorldCheck = now + 1000;
                var world = _a.CurrentWorldId;
                // Manual recording keeps its selected worlds and Seen set across travel.
                if (scopeChanged || _nestA == null || !_a.ManualARecording && world != _nestA.World)
                {
                    _nestA = world == 0 ? null : new(world, _a.RecordingGeneration);
                    _nextKillCheck = _nextALiveHistoryCheck = 0;
                    if (_nestA != null) JoinNest(_nestA, ref _requestA, now);
                }
            }

            if (NestReader == null && ReadNest == null) return;
            if (_nestRequest is { IsCompleted: false }) return;
            if (_nestSession == null) _nestRequest = null;
            if (_nestRequest == null)
            {
                // Fetch ONLY once when recording opens (or on explicit manual sync); never poll periodically while recording stays open.
                var needA = _nestA != null && !_nestA.SnapshotDone;
                var needS = _nestS != null && !_nestS.SnapshotDone;
                if (!needA && !needS) return;
                if (now < _nextNest || (needA && !needS && now < _nextALiveAllowed))
                {
                    if (_latestNest != null)
                    {
                        if (needS) { _nestS!.SnapshotDone = true; ApplyNest(_nestS, _latestNest); }
                        if (needA) { _nestA!.SnapshotDone = true; ApplyNest(_nestA, _latestNest); }
                    }
                    return;
                }
                if (_nestA == null && (_nestS == null || _s.CurrentWorldId == 0)) return;
                // Keep the 5-minute Nest manual-refresh cooldown anchored to the last actual Nest fetch.
                _lastManualNestRequest = now;
                _hasNestRequest = true;
                _nestSession ??= new CancellationTokenSource();
                _nextNest = now + NestReconnectCooldownMs;
                _nextALiveAllowed = _nextNest;
                _requestA = needA ? _nestA : null;
                _requestS = needS ? _nestS : null;
                if (needA) _nestA!.SnapshotDone = true;
                if (needS) _nestS!.SnapshotDone = true;
                _latestNest = null;
                _nestRequest = (ReadNest ?? NestReader!.ReadAsync)(_nestSession.Token);
                // A stopped session may no longer be polled when an HTTP timeout arrives.
                _ = _nestRequest.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }

            var pending = _nestRequest;
            _nestRequest = null;
            _latestNest = pending.GetAwaiter().GetResult();
            if (_nestS != null && _nestS == _requestS) ApplyNest(_nestS, _latestNest);
            if (_nestA != null && _nestA == _requestA) ApplyNest(_nestA, _latestNest);
        }
        catch (Exception ex)
        {
            if (_nestA != null) NestFailure(_nestA, ex);
            if (_nestS != null) NestFailure(_nestS, ex);
            _nextNest = now + NestReconnectCooldownMs;
            // Keep full 5-min cooldown on rate-limit errors; only allow 60s manual retry on transient transport failures.
            var rateLimited = ex.Message.Contains("限流", StringComparison.Ordinal);
            _lastManualNestRequest = rateLimited ? now : now - ManualNestSyncCooldownMs + NestFailureRetryMs;
            _hasNestRequest = true;
        }
    }

    private const int NestReconnectCooldownMs = 90_000;
    private const long NestFailureRetryMs = 60_000;

    private static void NestFailure(NestCapture capture, Exception error)
    {
        if (capture.Error) return;
        capture.Status = "雀巢暂时不可用，稍后自动重试";
        capture.Error = true;
        PluginLog.Warning(error, "Unable to add live hunts from Nest");
    }

    private void ApplyNest(NestCapture capture, IReadOnlyList<NestLiveEntry> entries)
    {
        try
        {
            var s = capture.World == 0;
            var manager = s ? _s : _a;
            var current = manager.CurrentWorldId;
            if (current == 0 || !s && (capture.Generation != _a.RecordingGeneration ||
                !_a.ManualARecording && current != capture.World)) return;
            var relevant = entries.Where(e => e.KilledUtc == null && (s ? e.Rank == "S" || (e.Rank == "SS" && HuntMobMarkerPalette.IsSSMain(e.MobId)) : e.Rank == "A" &&
                    (_a.ManualARecording || e.WorldId == current) && _a.AllowsRecording(e.WorldId, e.MobId, e.TerritoryId)))
                .OrderByDescending(e => e.SeenUtc).DistinctBy(e => (e.WorldId, e.MobId, e.TerritoryId, e.Instance))
                .OrderBy(e => e.SeenUtc).ToList();
            if (!s && relevant.Count > 0) RecoverNestAKills();
            var added = AddNestEntries(capture, current, relevant);
            capture.Status = relevant.Count == 0 ? $"雀巢：暂无存活播报 · {DateTime.Now:HH:mm:ss}" :
                $"雀巢：存活播报 {relevant.Count}，新增 {added} · {DateTime.Now:HH:mm:ss}";
            capture.Error = false;
        }
        catch (Exception ex) { NestFailure(capture, ex); }
    }

    // Backfills living A-rank sightings archived as "missing" once per recording open (not on the 30s live poll).
    private void TickNestALiveHistory(long now)
    {
        var capture = _nestA;
        if (capture == null || !CaptureNestA || !_client.IsLoggedIn ||
            capture.Generation != _a.RecordingGeneration || ResolveMap == null ||
            (ReadNestALiveHistory == null && NestReader == null)) return;
        try
        {
            if (_aLiveHistoryRequest != null)
            {
                if (!_aLiveHistoryRequest.IsCompleted) return;
                var completed = _aLiveHistoryRequest;
                var owner = _aLiveHistoryOwner;
                var hours = _aLiveHistoryHours;
                _aLiveHistoryRequest = null;
                _aLiveHistoryOwner = null;
                if (capture == owner)
                {
                    capture.LiveHistoryChecked = true;
                    var entries = completed.GetAwaiter().GetResult();
                    ApplyNestALiveHistory(capture, entries, hours);
                    return;
                }
            }
            if (capture.LiveHistoryChecked || now < _nextALiveHistoryCheck) return;
            _nextALiveHistoryCheck = now + 1000;
            var current = _a.CurrentWorldId;
            if (current == 0 || !_a.ManualARecording && current != capture.World) return;
            var allWorlds = _a.ManualARecording
                ? _a.ManualARecordingWorlds.Where(id => id != 0).Distinct().ToArray()
                : [current];
            if (allWorlds.Length == 0)
            {
                capture.LiveHistoryChecked = true;
                return;
            }
            var capped = allWorlds.Length > NestLiveReader.MaxALiveHistoryWorldsPerRequest;
            var worlds = capped ? allWorlds.Take(NestLiveReader.MaxALiveHistoryWorldsPerRequest).ToArray() : allWorlds;
            var lookbackHours = _a.ManualARecording
                ? CnWorldCatalog.GetALiveHistoryLookbackHours(_a.ManualARecordingVersion)
                : 24.0;
            var scopeKey = string.Join(",", worlds.OrderBy(w => w));
            var sameCoveredScope = scopeKey == _aLiveHistoryLastScope && lookbackHours <= _aLiveHistoryLastHours + 0.001;
            var requiredCooldown = sameCoveredScope ? ManualNestSyncCooldownMs : 30_000L;
            if (_aLiveHistoryLastQueryAt != 0 && now - _aLiveHistoryLastQueryAt < requiredCooldown)
            {
                capture.LiveHistoryChecked = true;
                return;
            }
            if (now < _nextALiveHistoryQuery)
            {
                capture.LiveHistoryChecked = true;
                return;
            }
            _nestSession ??= new CancellationTokenSource();
            _aLiveHistoryLastQueryAt = now;
            _aLiveHistoryLastScope = scopeKey;
            _aLiveHistoryLastHours = lookbackHours;
            _nextALiveHistoryQuery = now + 30_000;
            _aLiveHistoryOwner = capture;
            _aLiveHistoryHours = lookbackHours;
            capture.LiveHistoryStatus = capped
                ? $"雀巢历史：正在补全前 {NestLiveReader.MaxALiveHistoryWorldsPerRequest} 服旧点…"
                : "雀巢历史：正在补全旧点…";
            _aLiveHistoryRequest = (ReadNestALiveHistory ?? NestReader!.ReadALiveHistoryAsync)(worlds, lookbackHours, _nestSession.Token);
            _ = _aLiveHistoryRequest.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            capture.LiveHistoryChecked = true;
            capture.LiveHistoryStatus = ex is InvalidOperationException ioe && ioe.Message.Contains("限流")
                ? ioe.Message : "雀巢历史补全失败，已保留原记录";
            PluginLog.Warning(ex, "Could not backfill A sightings from Nest history");
        }
    }

    private void ApplyNestALiveHistory(NestCapture capture, IReadOnlyList<NestLiveEntry> entries, double maxAgeHours)
    {
        var current = _a.CurrentWorldId;
        if (current == 0 || capture.Generation != _a.RecordingGeneration ||
            !_a.ManualARecording && current != capture.World) return;
        var relevant = entries.Where(e => e.KilledUtc == null && e.Rank == "A" &&
                (_a.ManualARecording || e.WorldId == current) && _a.AllowsRecording(e.WorldId, e.MobId, e.TerritoryId))
            .OrderByDescending(e => e.SeenUtc).DistinctBy(e => (e.WorldId, e.MobId, e.TerritoryId, e.Instance))
            .OrderBy(e => e.SeenUtc).ToList();
        if (relevant.Count > 0) RecoverNestAKills();
        var added = AddNestEntries(capture, current, relevant, allowHistoryAge: true, maxAgeHours: maxAgeHours);
        capture.LiveHistoryStatus = relevant.Count == 0
            ? $"雀巢历史：暂无旧点 · {DateTime.Now:HH:mm:ss}"
            : $"雀巢历史：存活旧点 {relevant.Count}，新增 {added} · {DateTime.Now:HH:mm:ss}";
    }

    private int AddNestEntries(NestCapture capture, uint current, IReadOnlyList<NestLiveEntry> entries,
        bool allowHistoryAge = false, double maxAgeHours = 24.0)
    {
        if (entries.Count == 0 || ResolveMap == null) return 0;
        var s = capture.World == 0;
        var manager = s ? _s : _a;
        var worlds = _worlds.Get(current, []).ToDictionary(w => w.WorldID);
        var now = DateTime.UtcNow;
        var minSeenUtc = allowHistoryAge ? now.AddHours(-maxAgeHours) : now.AddMinutes(-2);
        var candidates = new List<HuntTrainMob>();
        foreach (var entry in entries)
        {
            var key = SpawnKey(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance);
            if (s ? StaleSReport(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance, entry.SeenUtc)
                : StaleAReport(entry.WorldId, entry.MobId, entry.Instance, entry.SeenUtc)) continue;
            if (!worlds.TryGetValue(entry.WorldId, out var world) ||
                world.WorldName != entry.WorldName || entry.Instance > 9 || entry.TerritoryId == 0 ||
                entry.SeenUtc < minSeenUtc || entry.SeenUtc > now.AddSeconds(10)) continue;
            // Allow fresher lastUpdated values, but never recreate a removed stop or revive a dead one.
            if (capture.Seen.Contains(key) && !manager.GetTrainRecords(entry.WorldId).Any(m =>
                    m.IsSameAs(entry.MobId, entry.Instance, entry.WorldId) && m.TerritoryID == entry.TerritoryId &&
                    !m.Dead && entry.SeenUtc > m.NestUpdatedUtc.GetValueOrDefault())) continue;
            if (entry.Rank == "SS" && !HuntMobMarkerPalette.IsSSMain(entry.MobId)) continue;
            var species = _hunts.RelaySpecies.FirstOrDefault(h => h.NameId == entry.MobId && h.Rank == entry.Rank);
            if (species == null || species.TerritoryId != 0 && species.TerritoryId != entry.TerritoryId) continue;
            if (allowHistoryAge && entry.SeenUtc < now.AddHours(-Math.Min(maxAgeHours, CnWorldCatalog.GetALiveHistoryLookbackHours(species.Version))))
                continue;
            var map = ResolveMap(entry.TerritoryId);
            if (map.MapId == 0 || map.Expansion + 2 != species.Version || !float.IsFinite(map.Scale) || map.Scale <= 0) continue;
            if (!s && !_a.ManualARecording && AcceptPatrolA != null &&
                !AcceptPatrolA(entry.WorldId, entry.TerritoryId, map.MapId, map.Expansion)) continue;
            var max = MapHelpers.MapScaleToMaxCoord((ushort)map.Scale) + 1;
            var pos = entry.Position;
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || pos.X < 1 || pos.Y < 1 || pos.X > max || pos.Y > max) continue;
            if (entry.Instance == 0 && _mapInstances(entry.WorldId, entry.TerritoryId).Any(i => i > 0)) continue;
            candidates.Add(new(species.Name, entry.MobId, entry.TerritoryId, map.MapId, entry.Instance, map.Name,
                pos, entry.SeenUtc, false, entry.WorldId, world.WorldName, world.DataCenterName,
                source: HuntRecordSource.Nest, recordedAtUtc: now) { NestUpdatedUtc = entry.SeenUtc });
        }
        if (candidates.Count == 0 || !_client.IsLoggedIn || manager.CurrentWorldId != current ||
            !(s ? CaptureNestS : CaptureNestA && capture.Generation == _a.RecordingGeneration)) return 0;
        var added = manager.AddLiveSnapshot(candidates);
        if (added < 0) throw new InvalidOperationException(manager.ActionError);
        foreach (var row in candidates) capture.Seen.Add(SpawnKey(row.WorldID, row.MobID, row.TerritoryID, row.Instance));
        if (s && added > 0) SynchronizeWorlds(candidates);
        return added;
    }

    private readonly Dictionary<(uint World, uint Mob, uint Instance), DateTime> _nestAKills = new();

    private bool StaleAReport(uint world, uint mob, uint instance, DateTime sighting) =>
        _nestAKills.TryGetValue((world, mob, instance), out var killed) &&
        sighting - killed < TimeSpan.FromMinutes(30);

    private void RememberNestAKill(HuntTrainMob mob, DateTime time)
    {
        var key = (mob.WorldID, mob.MobID, mob.Instance);
        if (!_nestAKills.TryGetValue(key, out var previous) || previous < time) _nestAKills[key] = time;
    }

    // Clearing dead rows must not allow an older public sighting to recreate the same A.
    private void RecoverNestAKills()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-32);
        foreach (var snapshot in _a.Snapshots.List())
        {
            if (snapshot.CreatedUtc < cutoff) continue;
            foreach (var row in snapshot.Records)
                if (row.HasConfirmedKill) RememberNestAKill(row, row.LatestKillUtc!.Value);
                else if (row.Dead && snapshot.Operation == "清理死亡") RememberNestAKill(row, snapshot.CreatedUtc);
        }
    }
}
