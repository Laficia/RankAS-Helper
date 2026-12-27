using Dalamud.Bindings.ImGui;
using HuntHelper.Managers;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Gui;

internal sealed partial class NarrowRiftUI
{
    private const string KirlirgerHuntKey = "Kirlirger the Abhorrent";

    private string _kirlDcFilter = "";
    private KirlirgerSnapshot? _kirlSnapshot;
    private KirlirgerSnapshot? _kirlPendingSnapshot;
    private long _kirlReqGen;
    private Task<KirlirgerSnapshot>? _kirlTask;
    private CancellationTokenSource? _kirlCts;
    private string _kirlError = "";

    private static readonly TimeSpan KirlAutoRefreshInterval = BucketFeedCache.DefaultTtl;

    private void EnsureKirlirgerFresh()
    {
        if (_kirlTask != null) return;
        if (_kirlSnapshot == null)
            RequestKirlirgerFetch(forceRefresh: false, cacheOnly: true);
    }

    private void RequestKirlirgerFetch(bool forceRefresh = false, bool cacheOnly = false)
    {
        CancelKirlirgerRequest();
        _kirlCts = new CancellationTokenSource();
        _kirlError = "";
        var token = _kirlCts.Token;
        var dc = _kirlDcFilter;
        var gen = Interlocked.Increment(ref _kirlReqGen);
        PrepareLocalSonarSnapshot?.Invoke();
        _kirlTask = Task.Run(() => cacheOnly
            ? kirlirgerClient.FetchCachedOnlyAsync(dc, token)
            : kirlirgerClient.FetchProgressiveAsync(dc, forceRefresh, snap =>
            {
                if (Volatile.Read(ref _kirlReqGen) == gen && !token.IsCancellationRequested)
                    Interlocked.Exchange(ref _kirlPendingSnapshot, snap);
            }, token), token);
    }

    private void CancelKirlirgerRequest()
    {
        Interlocked.Increment(ref _kirlReqGen);
        Interlocked.Exchange(ref _kirlPendingSnapshot, null);
        if (_kirlCts == null) return;
        try { _kirlCts.Cancel(); } catch { }
        _kirlCts.Dispose();
        _kirlCts = null;
        _kirlTask = null;
    }

    private void PollKirlirgerTask()
    {
        var partial = Interlocked.Exchange(ref _kirlPendingSnapshot, null);
        if (partial != null)
        {
            _kirlSnapshot = partial;
            _kirlError = "";
            SyncAfkOrderForHunt(KirlirgerHuntKey);
        }

        if (_kirlTask is not { IsCompleted: true } task) return;
        _kirlTask = null;
        try
        {
            _kirlSnapshot = task.GetAwaiter().GetResult();
            _kirlError = "";
            SyncAfkOrderForHunt(KirlirgerHuntKey);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _kirlError = ex.Message;
        }
    }

    private static string FormatKirlStageShort(KirlirgerWorldStatus w, DateTimeOffset now)
    {
        if (w.Stage == KirlirgerWorldStage.Forced) return "强制 100%";
        if (w.Stage == KirlirgerWorldStage.Cooling)
        {
            if (w.OpenAt is { } oa && oa > now)
                return $"未进闸 · {KirlirgerClient.FormatCompactDuration(oa - now)}后";
            return "未进闸";
        }
        return $"{w.Tag} {w.WindowPercent}%";
    }

    private static void DrawKirlWorldTooltip(KirlirgerWorldStatus w, Vector4 pillCol, DateTimeOffset now)
    {
        ImGui.BeginTooltip();
        ImGui.TextUnformatted($"{w.DataCenter} · {w.WorldName} — {KirlirgerClient.HuntNameCn}");
        if (w.MaintenanceCycle) ImGui.TextColored(TrainTheme.Warning, "当前为维护后 60% 缩短周期");
        ImGui.TextColored(pillCol, $"当前进度：{w.CurrentPercent}%  →  下次薄雾窗口预计：{w.WindowPercent}%");
        if (w.Stage == KirlirgerWorldStage.Cooling && w.OpenAt is { } oa)
            ImGui.TextUnformatted($"预计进闸：{KirlirgerClient.FormatDayTag(oa, now)} {oa.ToLocalTime():MM-dd HH:mm}（{KirlirgerClient.FormatCompactDuration(oa - now)}后）");
        if (w.Stage == KirlirgerWorldStage.Forced && w.ForceAt is { } fa)
            ImGui.TextUnformatted($"已超强制：{KirlirgerClient.FormatCompactDuration(now - fa)}");
        else if (w.ForceAt is { } fa2)
            ImGui.TextUnformatted($"强制时间：{KirlirgerClient.FormatDayTag(fa2, now)} {fa2.ToLocalTime():MM-dd HH:mm}");
        ImGui.EndTooltip();
    }

    private static void DrawKirlirgerWeatherBanner(IReadOnlyList<KirlirgerWeatherWindow> windows, DateTimeOffset now, float scale)
    {
        var first = windows.Count > 0 ? windows[0] : null;
        var active = first != null && first.IsActiveAt(now);

        var bg = active
            ? (IsLightTheme ? new Vector4(0.88f, 0.97f, 0.91f, 0.98f) : new Vector4(0.09f, 0.26f, 0.17f, 0.85f))
            : (IsLightTheme ? new Vector4(0.91f, 0.96f, 1.00f, 0.98f) : new Vector4(0.10f, 0.19f, 0.30f, 0.85f));
        var border = active
            ? new Vector4(0.20f, 0.72f, 0.44f, 0.88f)
            : new Vector4(0.32f, 0.62f, 0.94f, 0.78f);
        var accent = active
            ? (IsLightTheme ? new Vector4(0.08f, 0.50f, 0.28f, 1f) : new Vector4(0.42f, 0.90f, 0.60f, 1f))
            : (IsLightTheme ? new Vector4(0.12f, 0.42f, 0.76f, 1f) : new Vector4(0.56f, 0.80f, 1.00f, 1f));

        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var bh = 32f * scale;
        var max = pos + new Vector2(availW, bh);
        var draw = ImGui.GetWindowDrawList();

        draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), 6f * scale);
        draw.AddRect(pos, max, ImGui.GetColorU32(border), 6f * scale, ImDrawFlags.None, 1f);
        draw.AddRectFilled(new Vector2(pos.X + 1.5f, pos.Y + 6f * scale), new Vector2(pos.X + 5f * scale, max.Y - 6f * scale),
            ImGui.GetColorU32(accent), 2f * scale);

        var lbl = active ? "当前天气窗口" : "下次共享天气窗口";
        string spanTxt;
        if (first == null)
        {
            spanTxt = "近期未找到薄雾窗口";
        }
        else if (active)
        {
            var rem = KirlirgerClient.FormatCompactDuration(first.End - now);
            spanTxt = $"进行中 · 截止 {first.End.ToLocalTime():HH:mm}（剩余 {rem}）";
        }
        else
        {
            var dayTag = KirlirgerClient.FormatDayTag(first.Begin, now);
            var waitStr = KirlirgerClient.FormatCompactDuration(first.Begin - now);
            spanTxt = $"{dayTag} {first.Begin.ToLocalTime():HH:mm}–{first.End.ToLocalTime():HH:mm}（持续 {first.DurationMinutes} 分钟 · {waitStr}后）";
        }

        var cy = pos.Y + (bh - ImGui.GetTextLineHeight()) * 0.5f;
        var x = pos.X + 14f * scale;
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(accent), lbl);
        x += ImGui.CalcTextSize(lbl).X + 10f * scale;
        var mainTextCol = IsLightTheme ? new Vector4(0.14f, 0.14f, 0.16f, 1f) : Vector4.One;
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(mainTextCol), spanTxt);

        var condText = $"条件：{KirlirgerClient.ConditionText}";
        var condW = ImGui.CalcTextSize(condText).X;
        var spanEnd = x + ImGui.CalcTextSize(spanTxt).X + 16f * scale;
        if (pos.X + availW - condW - 12f * scale > spanEnd)
        {
            draw.AddText(new Vector2(pos.X + availW - condW - 12f * scale, cy),
                ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.TextDisabled)), condText);
        }

        ImGui.InvisibleButton("##KirlWeatherBanner", new Vector2(availW, bh));
        if (ImGui.IsItemHovered() && windows.Count > 0)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"奥阔帕恰山 · 未来 {windows.Count} 次共享天气窗口");
            ImGui.TextDisabled($"条件：{KirlirgerClient.ConditionText}");
            ImGui.Separator();
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                var dtag = KirlirgerClient.FormatDayTag(w.Begin, now);
                var isCur = w.IsActiveAt(now);
                var tail = isCur
                    ? $"进行中（剩余 {KirlirgerClient.FormatCompactDuration(w.End - now)}）"
                    : $"{KirlirgerClient.FormatCompactDuration(w.Begin - now)}后";
                var line = $"{i + 1}. {dtag} {w.Begin.ToLocalTime():MM-dd HH:mm}–{w.End.ToLocalTime():HH:mm}  ·  {tail}";
                if (isCur) ImGui.TextColored(TrainTheme.Success, line);
                else ImGui.TextUnformatted(line);
            }
            ImGui.EndTooltip();
        }
    }

    private void SetKirlFlag(int pointId, float x, float y)
    {
        _afkActionStatus = ssMinion.SetMapFlag(KirlirgerClient.TerritoryId, KirlirgerClient.MapId, new Vector2(x, y))
            ? $"已弹出地图并标记：奥阔帕恰山 #{pointId} ({x:0.00}, {y:0.00})"
            : "地图标点失败，请稍后重试。";
    }

    private void GoToKirlSpot(string worldName, int pointId, float x, float y)
    {
        var wid = TryResolveWorldId(worldName);
        if (wid == 0)
        {
            _afkActionStatus = $"未找到服务器「{worldName}」的 ID，请确认当前在国服。";
            return;
        }
        if (automation.TryGoToSpotAndLand(wid, KirlirgerClient.TerritoryId, KirlirgerClient.MapId,
                new Vector2(x, y), $"{worldName} 奥阔帕恰山 #{pointId}", out var err))
            _afkActionStatus = automation.SpotTravelStatus;
        else
            _afkActionStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
    }
}
