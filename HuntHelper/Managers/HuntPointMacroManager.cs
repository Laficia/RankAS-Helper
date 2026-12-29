using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Managers;

public sealed class HuntPointMacroManager : IDisposable
{
    private readonly Configuration _config;
    private readonly IPlayerState _player;
    private readonly IClientState _client;
    private readonly IFramework _framework;
    private readonly Queue<(HuntPointChatLine Line, HuntPointChatFlag Flag, Func<bool>? CanSend)> _queue = new();
    private readonly IHuntPointChatHost _chatHost;
    private readonly Func<long> _now;
    private long _nextSend;
    private long? _waitUntil;
    private string _completionStatus = "宏等待已完成（未发送聊天）";
    private uint _senderWorld;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => _queue.Count != 0 || _waitUntil.HasValue;

    public HuntPointMacroManager(Configuration config, IPlayerState player, IClientState client, IFramework framework,
        IHuntPointChatHost? chatHost = null, Func<long>? now = null)
    {
        _config = config; _player = player; _client = client; _framework = framework;
        _chatHost = chatHost ?? new GameHuntPointChatHost(); _now = now ?? (() => Environment.TickCount64);
        _framework.Update += Tick;
    }

    internal Func<string, string>? FormatName { private get; set; }
    internal Func<HuntTrainMob, bool>? IsCurrentTarget { private get; set; }
    internal Func<uint, Vector2, Vector2?>? ResolveNearestCrystal { private get; set; }
    internal HuntPointMacroSettings Settings => _config.PointMacros;
    internal (string Template, uint World, bool Filter, int Revision) SPreviewKey =>
        (Settings.S + "\n" + _config.RiftMacro, _player.IsLoaded ? _player.CurrentWorld.RowId : 0, Settings.SeparateFilteredHuntNames, Settings.ShoutRevision);

    internal static bool UsesRiftPointMacro(HuntTrainMob? mob, string rank) =>
        rank == "S" && mob is { MobID: NarrowRiftBucketClient.MobId } && mob.IsEffectivelyPreRecordedPoint;

    private string ResolveTemplate(HuntTrainMob? mob, string rank)
    {
        if (UsesRiftPointMacro(mob, rank))
            return string.IsNullOrWhiteSpace(_config.RiftMacro) ? HuntPointMacroSettings.DefaultRiftMacro : _config.RiftMacro;
        return rank == "S" ? _config.PointMacros.S : _config.PointMacros.A;
    }

    internal string DisplayName(string name) => _config.PointMacros.SeparateFilteredHuntNames
        ? FormatName?.Invoke(name) ?? name : name;

    // Preserve the game's target token except for an affected name on the actual selected S.
    internal string FormatTarget(string text, HuntTrainMob station)
    {
        if (!text.Contains("<t>", StringComparison.OrdinalIgnoreCase) || !_config.PointMacros.SeparateFilteredHuntNames)
            return text;
        var name = DisplayName(station.Name);
        return name != station.Name && IsCurrentTarget?.Invoke(station) == true
            ? text.Replace("<t>", name, StringComparison.OrdinalIgnoreCase) : text;
    }

    private IReadOnlyList<HuntPointChatLine> Prepare(string template, HuntTrainMob? mob, string rank)
    {
        var lines = HuntPointMacro.Expand(template, mob, rank, _player.CurrentWorld.RowId, DisplayName);
        return HuntPointChatDelivery.Build(lines);
    }

    internal string PreviewNextS(HuntTrainMob next) => PreviewS(next);

    internal string PreviewA(HuntTrainMob target) => PreviewTemplateForTarget(ResolveTemplate(target, "A"), target, "A");

    internal string PreviewTraffic(HuntTrainMob nextMob)
    {
        var template = string.IsNullOrWhiteSpace(_config.PointMacros.TrafficMacroTemplate)
            ? HuntPointMacroSettings.DefaultTrafficMacro
            : _config.PointMacros.TrafficMacroTemplate;
        var flagTemplate = nextMob.Instance > 0
            ? template
            : template
                .Replace("<flag>", "<水晶坐标>", StringComparison.OrdinalIgnoreCase)
                .Replace("<pos>", "<水晶坐标>", StringComparison.OrdinalIgnoreCase);
        return PreviewTemplateForTarget(flagTemplate, nextMob, "A");
    }

    private string PreviewTemplateForTarget(string template, HuntTrainMob target, string rank)
    {
        if (!_client.IsLoggedIn || !_player.IsLoaded) return "请先登录并等待角色加载";
        try
        {
            var lines = Prepare(template, target, rank);
            var text = string.Join("\n", lines.Where(l => !l.IsWaitOnly).Select(l => l.Text));
            if (text.Length == 0) return "预设仅包含等待指令";
            if (!lines.Any(l => l.UsesFlag)) return text;
            var map = DisplayName(target.MapName);
            var instance = target.Instance == 0 ? "" : $" {target.Instance}线";
            if (lines.Any(l => l.UsesCrystalFlag))
            {
                var pos = ResolveCrystalFlagPosition(target);
                return text + FormattableString.Invariant($"\n<水晶坐标>  {map}{instance} ({pos.X:0.0}, {pos.Y:0.0})");
            }
            return text + FormattableString.Invariant($"\n<flag>  {map}{instance} ({target.Position.X:0.0}, {target.Position.Y:0.0})");
        }
        catch (ArgumentException ex) { return ex.Message; }
    }

    internal string PreviewS(HuntTrainMob target)
    {
        if (!_client.IsLoggedIn || !_player.IsLoaded) return "请先登录并等待角色加载";
        try
        {
            var lines = Prepare(ResolveTemplate(target, "S"), target, "S");
            var text = string.Join("\n", lines.Where(l => !l.IsWaitOnly).Select(l => l.Text));
            if (text.Length == 0) return "预设仅包含等待指令";
            if (!lines.Any(l => l.UsesFlag)) return text;
            var map = DisplayName(target.MapName);
            var instance = target.Instance == 0 ? "" : $" {target.Instance}线";
            return text + FormattableString.Invariant($"\n<flag>  {map}{instance} ({target.Position.X:0.0}, {target.Position.Y:0.0})");
        }
        catch (ArgumentException ex) { return ex.Message; }
    }

    public void Send(HuntTrainMob mob, string rank)
        => SendTemplate(ResolveTemplate(mob, rank), mob, rank);

    internal void SendCurrentS(STrainLeader leader, string key, HuntTrainMob current)
    {
        var position = current.Position;
        SendTemplate(ResolveTemplate(current, "S"), current, "S", () =>
        {
            if (!leader.StillCurrent(key, current) || current.Position != position)
                throw new InvalidOperationException("当前站或点位已变更，已取消坐标宏");
            return true;
        });
    }

    internal void SendNextS(STrainLeader leader, string key, HuntTrainMob next)
    {
        // Keep the selected S preset and flag together. A Sonar update can arrive while the
        // click is pending, or between the lines of a user-defined macro.
        var position = next.Position;
        SendTemplate(ResolveTemplate(next, "S"), next, "S", () =>
        {
            if (!leader.StillNext(key, next) || next.Position != position)
                throw new InvalidOperationException("车序或点位已变更，已取消下一站坐标宏");
            return true;
        });
    }

    internal void SendRiftPoint(HuntRiftStore store, HuntRiftStop stop, bool requireSaved) =>
        SendTemplate(_config.RiftMacro, stop.AsMacroTarget(), "S",
            () => store.IsEligible(stop) && (!requireSaved || store.Contains(stop)));

    internal void SendRiftPointDirect(HuntRiftStop stop) =>
        SendTemplate(_config.RiftMacro, stop.AsMacroTarget(), "S");

    public void SendSSMinionBroadcast(string template, uint territoryId, uint mapId, string mapName, string minionName,
        IReadOnlyList<Vector2> points, bool echoTest = false)
    {
        if (Busy) { Status = "坐标宏正在发送，请稍候或取消"; return; }
        try
        {
            if (!_client.IsLoggedIn || !_player.IsLoaded) throw new InvalidOperationException("请先登录并等待角色加载");
            if (territoryId == 0 || mapId == 0 || points.Count == 0)
                throw new InvalidOperationException("SS 前置地图或坐标无效");

            var parsedLines = SSMinionCatalog.ParseLines(template, forceEcho: echoTest);
            var worldId = _player.CurrentWorld.RowId;
            var worldName = _player.CurrentWorld.ValueNullable?.Name.ToString();
            if (string.IsNullOrWhiteSpace(worldName)) worldName = "本地";

            var staged = new List<(HuntPointChatLine Line, HuntPointChatFlag Flag)>();
            foreach (var parsed in parsedLines)
            {
                if (parsed.FlagSlot > points.Count)
                    throw new ArgumentException($"点位编号 <flag{parsed.FlagSlot}> 超出当前地图点位数量（{points.Count}）");
                var point = parsed.FlagSlot > 0 ? points[parsed.FlagSlot - 1] : points[0];
                var syntheticMob = new HuntTrainMob(
                    minionName, 0, territoryId, mapId, 0, mapName, point, DateTime.UtcNow,
                    worldId: worldId == 0 ? 1 : worldId, worldName: worldName);
                var built = Prepare(parsed.TemplateLine, syntheticMob, "SS");
                HuntPointChatFlag flag = default;
                if (built.Any(l => l.UsesFlag))
                {
                    var link = new MapLinkPayload(territoryId, mapId, point.X, point.Y);
                    flag = new(territoryId, mapId, link.RawX / 1000f, link.RawY / 1000f);
                }
                foreach (var line in built) staged.Add((line, flag));
            }
            if (staged.Count == 0) throw new ArgumentException("SS 前置播报宏不能为空");
            if (staged.Count > 15) throw new ArgumentException("SS 前置播报宏最多 15 行");

            foreach (var item in staged) _queue.Enqueue((item.Line, item.Flag, null));
            _senderWorld = worldId;
            _nextSend = 0;
            _waitUntil = null;
            _completionStatus = echoTest
                ? $"本地测试播报完成：{mapName} SS 前置（/e 仅自己可见）"
                : $"已提交 {mapName} SS 前置播报（{staged.Count} 行）";
            Status = echoTest
                ? $"已准备本地测试：{mapName} SS 前置（{staged.Count} 行）"
                : $"已准备播报：{mapName} SS 前置（{staged.Count} 行）";
        }
        catch (Exception ex) { Status = "SS 前置播报未发送：" + ex.Message; }
    }

    public void SendSSBossBroadcast(string template, uint territoryId, uint mapId, string mapName, string bossName,
        Vector2 bossPoint, bool echoTest = false, bool appendIfBusy = false)
    {
        if (Busy && !appendIfBusy) { Status = "坐标宏正在发送，请稍候或取消"; return; }
        try
        {
            if (!_client.IsLoggedIn || !_player.IsLoaded) throw new InvalidOperationException("请先登录并等待角色加载");
            if (territoryId == 0 || mapId == 0 || !float.IsFinite(bossPoint.X) || !float.IsFinite(bossPoint.Y))
                throw new InvalidOperationException("SS 本体地图或固定坐标无效");

            var parsedLines = SSMinionCatalog.ParseLines(template, forceEcho: echoTest);
            var worldId = _player.CurrentWorld.RowId;
            var worldName = _player.CurrentWorld.ValueNullable?.Name.ToString();
            if (string.IsNullOrWhiteSpace(worldName)) worldName = "本地";

            var syntheticMob = new HuntTrainMob(
                bossName, 0, territoryId, mapId, 0, mapName, bossPoint, DateTime.UtcNow,
                worldId: worldId == 0 ? 1 : worldId, worldName: worldName);
            var link = new MapLinkPayload(territoryId, mapId, bossPoint.X, bossPoint.Y);
            var bossFlag = new HuntPointChatFlag(territoryId, mapId, link.RawX / 1000f, link.RawY / 1000f);

            var staged = new List<(HuntPointChatLine Line, HuntPointChatFlag Flag)>();
            foreach (var parsed in parsedLines)
            {
                var built = Prepare(parsed.TemplateLine, syntheticMob, "SS");
                foreach (var line in built)
                    staged.Add((line, line.UsesFlag ? bossFlag : default));
            }
            if (staged.Count == 0) throw new ArgumentException("SS 播报宏不能为空");
            if (_queue.Count + staged.Count > 20) throw new ArgumentException("待发送宏队列已满，请稍后再试");

            var wasBusy = Busy;
            foreach (var item in staged) _queue.Enqueue((item.Line, item.Flag, null));
            if (!wasBusy)
            {
                _senderWorld = worldId;
                _nextSend = 0;
                _waitUntil = null;
            }
            _completionStatus = echoTest
                ? $"本地测试完成：{bossName}位置 {mapName} ({bossPoint.X:0.0}, {bossPoint.Y:0.0})"
                : $"已播报 SS 本体位置：{bossName} · {mapName} ({bossPoint.X:0.0}, {bossPoint.Y:0.0})";
            Status = echoTest
                ? $"已准备本地测试：{bossName} · {mapName} ({bossPoint.X:0.0}, {bossPoint.Y:0.0})"
                : $"已播报 SS 位置：{bossName} · {mapName} ({bossPoint.X:0.0}, {bossPoint.Y:0.0})";
        }
        catch (Exception ex) { Status = "SS 位置播报未发送：" + ex.Message; }
    }

    internal Vector2 ResolveCrystalFlagPosition(HuntTrainMob target)
    {
        var crystal = ResolveNearestCrystal?.Invoke(target.TerritoryID, target.Position);
        return crystal is { } c && float.IsFinite(c.X) && float.IsFinite(c.Y)
            ? HuntPointMacro.OffsetNearAetheryte(c, target.Position)
            : target.Position;
    }

    internal void SendTransferMacro(HuntTrainMob mob)
    {
        var saved = _config.PointMacros.Custom?.FirstOrDefault(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId);
        var template = !string.IsNullOrWhiteSpace(saved?.Text) ? saved.Text : HuntPointMacroSettings.DefaultTransferMacroText;
        SendTemplate(template, mob, "A");
    }

    internal void SendTrafficMacro(HuntTrainMob nextMob)
    {
        var template = string.IsNullOrWhiteSpace(_config.PointMacros.TrafficMacroTemplate)
            ? HuntPointMacroSettings.DefaultTrafficMacro
            : _config.PointMacros.TrafficMacroTemplate;
        // Instanced zones flag the A-rank spawn directly; non-instanced zones gather at the nearest crystal.
        var flagTemplate = nextMob.Instance > 0
            ? template
            : template
                .Replace("<flag>", "<水晶坐标>", StringComparison.OrdinalIgnoreCase)
                .Replace("<pos>", "<水晶坐标>", StringComparison.OrdinalIgnoreCase);
        SendTemplate(flagTemplate, nextMob, "A");
    }

    internal void SendAAuto80Call(HuntTrainMob mob, double hpPercent, bool isCurrentTarget)
    {
        var template = string.IsNullOrWhiteSpace(_config.PointMacros.AAuto80CallTemplate)
            ? HuntPointMacroSettings.DefaultAAuto80Call
            : _config.PointMacros.AAuto80CallTemplate;
        if (!isCurrentTarget)
        {
            var hpText = $"{Math.Clamp((int)Math.Round(hpPercent), 1, 100)}%";
            template = template
                .Replace("<t>", DisplayName(mob.Name), StringComparison.OrdinalIgnoreCase)
                .Replace("<targethpp>", hpText, StringComparison.OrdinalIgnoreCase)
                .Replace("<pos>", "<flag>", StringComparison.OrdinalIgnoreCase);
        }
        SendTemplate(template, mob, "A");
    }

    public void SendTemplate(string template, HuntTrainMob? mob, string rank)
        => SendTemplate(template, mob, rank, null);

    internal void SendTemplate(string template, HuntTrainMob? mob, string rank, Func<bool>? canSend)
    {
        if (Busy) { Status = "坐标宏正在发送，请稍候或取消"; return; }
        try
        {
            if (!_client.IsLoggedIn || !_player.IsLoaded) throw new InvalidOperationException("请先登录并等待角色加载");
            CheckEligibility(canSend);
            // Preview and submission expand and validate exactly the same lines.
            var pending = Prepare(template, mob, rank);
            HuntPointChatFlag mobFlag = default;
            HuntPointChatFlag crystalFlag = default;
            if (pending.Any(line => line.UsesFlag))
            {
                var target = mob ?? throw new InvalidOperationException("请先选中怪物记录");
                var link = new MapLinkPayload(target.TerritoryID, target.MapID, target.Position.X, target.Position.Y);
                mobFlag = new(target.TerritoryID, target.MapID, link.RawX / 1000f, link.RawY / 1000f);
                if (pending.Any(line => line.UsesCrystalFlag))
                {
                    var offsetPos = ResolveCrystalFlagPosition(target);
                    var cLink = new MapLinkPayload(target.TerritoryID, target.MapID, offsetPos.X, offsetPos.Y);
                    crystalFlag = new(target.TerritoryID, target.MapID, cLink.RawX / 1000f, cLink.RawY / 1000f);
                }
            }
            foreach (var line in pending)
                _queue.Enqueue((line, line.UsesCrystalFlag ? crystalFlag : mobFlag, canSend));
            _senderWorld = _player.CurrentWorld.RowId;
            _nextSend = 0;
            _waitUntil = null;
            _completionStatus = "宏等待已完成（未发送聊天）";
            Status = mob == null ? "已准备发送聊天宏" : $"已准备发送 {rank} 坐标宏：{mob.WorldName} · {mob.Name}";
        }
        catch (Exception ex) { Status = "坐标宏未发送：" + ex.Message; }
    }

    public void Cancel() { _queue.Clear(); _waitUntil = null; Status = "已取消剩余坐标宏"; }

    private static void CheckEligibility(Func<bool>? canSend)
    {
        if (canSend?.Invoke() == false)
            throw new InvalidOperationException("狭缝点位已移除或触发期未能核实，请刷新后重选。");
    }

    private void Tick(IFramework _)
    {
        if (!Busy) return;
        if (!_client.IsLoggedIn || !_player.IsLoaded || _player.CurrentWorld.RowId != _senderWorld) { Cancel(); return; }
        try
        {
            var now = _now();
            if (_waitUntil is { } until)
            {
                if (now < until)
                {
                    Status = $"坐标宏等待中，剩余 {(until - now + 999) / 1000} 秒 · 后续 {_queue.Count} 行";
                    return;
                }
                _waitUntil = null;
                if (_queue.Count == 0) { Status = _completionStatus; return; }
            }
            var nativeCommandSent = false;
            while (_queue.Count > 0)
            {
                var next = _queue.Peek();
                if (!next.Line.IsWaitOnly)
                {
                    if (nativeCommandSent) return;
                    var chat = HuntPointMacro.IsChatCommand(next.Line.Channel);
                    if (chat && now < _nextSend) return;
                    CheckEligibility(next.CanSend);
                    HuntPointChatDelivery.Send(next.Line, next.Flag, _chatHost);
                    if (chat) _nextSend = _now() + 1200;
                    else nativeCommandSent = true;
                    _completionStatus = next.Line.LocalOnly
                        ? "本地回显已执行（/echo，仅自己可见）"
                        : HuntPointMacro.IsChatCommand(next.Line.Channel)
                            ? $"已提交 {next.Line.Channel} 频道；是否送达以游戏反馈为准"
                            : $"已提交游戏命令 {next.Line.Channel}；执行结果以游戏反馈为准";
                }
                _queue.Dequeue();
                if (next.Line.WaitSeconds > 0)
                {
                    _waitUntil = _now() + next.Line.WaitSeconds * 1000L;
                    Status = $"坐标宏等待中，剩余 {next.Line.WaitSeconds} 秒 · 后续 {_queue.Count} 行";
                    return;
                }
                Status = Busy ? $"坐标宏发送中，剩余 {_queue.Count} 行" : _completionStatus;
                // A pure wait starts immediately after this line, without adding a chat interval.
                now = _now();
            }
        }
        catch (Exception ex) { _queue.Clear(); _waitUntil = null; Status = "坐标宏发送失败：" + ex.Message; }
    }

    public void Dispose() { _framework.Update -= Tick; _queue.Clear(); _waitUntil = null; }
}
