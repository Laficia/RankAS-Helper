using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Hunts;
using HuntHelper.Utilities;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Managers;

/// <summary>Combines local hunt announcements, Sonar snapshots and public Nest reports for active recordings.</summary>
public sealed partial class SonarChatRecorder : IDisposable
{
    private readonly IChatGui _chat;
    private readonly IClientState _client;
    private readonly IDataManager _data;
    private readonly HuntManager _hunts;
    private readonly TrainManager _a, _s;
    private readonly Configuration _config;
    private readonly Func<uint, uint, IReadOnlyList<uint>> _mapInstances;
    private readonly Dictionary<char, uint> _glyphs = new();
    private readonly HuntRelayWorldCatalog _worlds = new(MapHelpers.GetImportableWorlds);
    public string AStatus { get; private set; } = string.Empty;
    public string SStatus { get; private set; } = string.Empty;

    public SonarChatRecorder(IChatGui chat, IClientState client, IDataManager data, HuntManager hunts,
        TrainManager a, TrainManager s, Configuration config, Func<uint, uint, IReadOnlyList<uint>> mapInstances)
    {
        _mapInstances = mapInstances;
        _chat=chat;_client=client;_data=data;_hunts=hunts;_a=a;_s=s;_config=config;
        for(uint i=1;i<=9;i++) foreach(var glyph in i.GetInstanceGlyph()) _glyphs[glyph]=i;
        _chat.ChatMessage += OnChat;
    }

    internal Func<uint, uint, uint, int, bool>? AcceptPatrolA { get; set; }

    private void OnChat(IHandleableChatMessage message)
    {
        if (!_client.IsLoggedIn) return;
        string? rank = null;
        try
        {
            var payloads = message.Message.Payloads;
            var links = new List<MapLinkPayload>();
            var firstLineLinks = new List<MapLinkPayload>();
            var seenNewline = false;
            for (var i = 0; i < payloads.Count; i++)
            {
                var p = payloads[i];
                if (p is MapLinkPayload ml)
                {
                    links.Add(ml);
                    if (!seenNewline) firstLineLinks.Add(ml);
                }
                else if (!seenNewline && p is TextPayload tp && tp.Text != null && tp.Text.IndexOfAny(['\r', '\n']) >= 0)
                {
                    seenNewline = true;
                }
            }
            var index = links.Count == 0 ? payloads.Count : payloads.IndexOf(links[0]);
            var before = string.Concat(payloads.Take(index).OfType<TextPayload>().Select(p => p.Text));
            var after = string.Concat(payloads.Skip(index + 1).OfType<TextPayload>().Select(p => p.Text));
            var nativeSonar = string.Equals(message.Sender.TextValue.Trim(), "Sonar", StringComparison.OrdinalIgnoreCase);
            var tagged = nativeSonar || payloads.OfType<DalamudLinkPayload>().Any(p => p.Plugin.Contains("Sonar", StringComparison.OrdinalIgnoreCase)) ||
                before.Contains("[Sonar", StringComparison.OrdinalIgnoreCase);
            var killed = SonarKillMessage.TryStrip(after, out var livingLocation);
            if (killed) after = livingLocation;
            rank = HuntRelayParser.RankHint(before);
            if (rank is not ("A" or "S" or "SS") && (!tagged || rank != null)) return;
            if (links.Count == 0)
            {
                if (rank != null && (killed ? (tagged && (rank == "A" ? _config.SonarSyncAKills : _config.SonarSyncSKills)) : CanCapture(rank)))
                    Report(rank, "未录入：需要一个有效游戏地图链接，普通文本坐标无法录制");
                return;
            }
            if (rank == null && !_hunts.RelaySpecies.Any(s =>
                !string.IsNullOrWhiteSpace(s.Name) && before.Contains(s.Name, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(s.Alias) && before.Contains(s.Alias, StringComparison.OrdinalIgnoreCase))) return;
            if (killed)
            {
                if (!tagged) return;
                if (rank == "A" && !_config.SonarSyncAKills) return;
                if (IsSModuleRank(rank) && !_config.SonarSyncSKills) return;
                if (rank == null && !_config.SonarSyncAKills && !_config.SonarSyncSKills) return;
            }
            else if (rank != null && !CanCapture(rank)) return;
            else if (!_a.RecordTrain && !_s.RecordTrain) return;
            var link = links.Count == 1 ? links[0] : (tagged && firstLineLinks.Count == 1 ? firstLineLinks[0] : null);
            if (link == null) { Report(rank, "未录入：需要一个有效游戏地图链接，普通文本坐标无法录制"); return; }
            var map = _data.GetExcelSheet<Map>().GetRowOrDefault(link.Map.RowId);
            if (map == null || map.Value.TerritoryType.RowId != link.TerritoryType.RowId)
            { Report(rank, "未录入：地图链接与地区不匹配"); return; }
            var relayMap = new HuntRelayMap(link.TerritoryType.RowId, link.Map.RowId, new Vector2(link.XCoord, link.YCoord),
                MapHelpers.MapScaleToMaxCoord(map.Value.SizeFactor) + 1, MapHelpers.GetMapName(link.TerritoryType.RowId));
            var currentWorldId = _a.CurrentWorldId != 0 ? _a.CurrentWorldId : _s.CurrentWorldId;
            var worlds = _worlds.Get(currentWorldId, _a.GetImportWorlds().Concat(_s.GetImportWorlds()));
            if (!HuntRelayParser.TryParse(before, after, relayMap, _hunts.RelaySpecies, worlds, _glyphs,
                DateTime.UtcNow, out var relay, out var failure, tagged) || relay == null)
            { Report(rank, "未录入：" + failure); return; }
            rank = relay.Rank;
            if (HuntMobMarkerPalette.IsSSMinion(relay.Mob.MobID))
            { Report("S", "未录入：SS 前置随从不录入 S 车"); return; }
            var isSRank = IsSModuleRank(rank);
            if (killed)
            {
                var syncEnabled = isSRank ? _config.SonarSyncSKills : _config.SonarSyncAKills;
                if (!syncEnabled) return;
                var targetManager = isSRank ? _s : _a;
                if (relay.Mob.Instance == 0 && _mapInstances(relay.Mob.WorldID, relay.Mob.TerritoryID).Any(i => i > 0))
                { Report(rank, "未标记死亡：击杀播报未指定分线"); return; }
                // A pending public snapshot can predate this kill even when the train has no row yet.
                var received = DateTime.UtcNow;
                if (isSRank) RememberSKill(relay.Mob, received);
                else RememberNestAKill(relay.Mob, received);
                var marked = targetManager.MarkSonarKilled(relay.Mob, received, out var reason);
                Report(rank, marked ? $"已标记死亡 {relay.Mob.Name}（{relay.Mob.WorldName}，{relay.Mob.Instance}线）" : "未标记死亡：" + reason);
                return;
            }
            var manager = isSRank ? _s : _a;
            if (!CanCapture(rank))
            {
                if (isSRank && !StaleSReport(relay.Mob.WorldID, relay.Mob.MobID, relay.Mob.TerritoryID, relay.Mob.Instance, relay.Mob.LastSeenUTC) &&
                    _s.PromoteExistingPreRecordedRelay(relay.Mob))
                    Report(rank, $"已转正 {relay.Mob.Name}（{relay.Mob.WorldName}，{(relay.Mob.Instance == 0 ? "未指定分线" : $"{relay.Mob.Instance}线")}）");
                return;
            }
            if (rank == "A" && !_a.AllowsRecording(relay.Mob.WorldID, relay.Mob.MobID, relay.Mob.TerritoryID)) return;
            if (rank == "A" && !_a.ManualARecording && AcceptPatrolA != null)
            {
                var species = _hunts.RelaySpecies.FirstOrDefault(h => h.Rank == "A" && h.NameId == relay.Mob.MobID);
                if (species == null || !AcceptPatrolA(relay.Mob.WorldID, relay.Mob.TerritoryID, relay.Mob.MapID, species.Version - 2))
                    return;
            }
            if (isSRank && StaleSReport(relay.Mob.WorldID, relay.Mob.MobID, relay.Mob.TerritoryID, relay.Mob.Instance, relay.Mob.LastSeenUTC))
            { Report(rank, "已跳过近期击杀的 S/SS 怪"); return; }
            var outcome = manager.RecordRelay(relay.Mob);
            if (outcome == RelayRecordResult.Ignored) { Report(rank, "未录入：记录区服或目标无效"); return; }
            var action = outcome == RelayRecordResult.Added ? "已录入" : "已更新";
            Report(rank, $"{action} {relay.Mob.Name}（{relay.Mob.WorldName}，{(relay.Mob.Instance == 0 ? "未指定分线" : $"{relay.Mob.Instance}线")}）");
        }
        catch (Exception ex)
        {
            Report(rank, "未录入：解析失败，请查看卫月日志");
            PluginLog.Warning(ex, "Could not record structured Sonar chat message");
        }
    }

    private static bool IsSModuleRank(string? rank) => rank is "S" or "SS";

    private bool CanCapture(string rank)
    {
        var isSRank = IsSModuleRank(rank);
        var manager = isSRank ? _s : _a;
        if (!isSRank && _a.RecordingSuppressed) return false;
        if (!manager.RecordTrain) { Report(rank, "未录入：本模块未开启录制"); return false; }
        if (isSRank ? _config.SRankTrain.HuntTrainCaptureSonar : _config.HuntTrainCaptureSonar) return true;
        Report(rank, "未录入：本模块的 Sonar 聊天录制设置已关闭");
        return false;
    }

    private void Report(string? rank, string message)
    {
        var text = $"Sonar：{message} · {DateTime.Now:HH:mm:ss}";
        if (rank == "A" || rank == null && _a.RecordTrain) AStatus = text;
        if (IsSModuleRank(rank) || rank == null && _s.RecordTrain) SStatus = text;
    }

    public void Dispose()
    {
        _chat.ChatMessage -= OnChat;
        StopNest();
        NestReader?.Dispose();
    }
}
