using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.WebView;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HuntHelper.Gui;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;

namespace HuntHelper.WebUI;

/// <summary>
/// Manages all RankA/S Helper borderless DX11 Liquid Glass WebView windows, virtual resource
/// handlers, bidirectional <see cref="IWebViewBridge"/> state sync, and command routing.
/// </summary>
internal sealed class WebUiHost : IDisposable
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IFramework framework;
    private readonly IPluginLog pluginLog;
    private readonly WebUiResourceHandler resources;
    private readonly Configuration config;
    private readonly HuntTrainUI trainA;
    private readonly HuntTrainUI trainS;
    private readonly MapUI mapUi;
    private readonly HuntFinderUI finderUi;
    private readonly HuntPointMacroUI macroUi;
    private readonly NarrowRiftUI pointsUi;
    private readonly CounterUI counterUi;
    private readonly SpawnPointFinderUI spawnsUi;
    private readonly string uiRootPath;
    private readonly string? devServerUrl;

    [PluginService] private IWebViewProvider WebViewProvider { get; set; } = null!;

    private readonly Dictionary<string, IWebWindow> windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> lastJson = new(StringComparer.Ordinal);
    private long nextPushMs;
    private bool disposed;

    public WebUiHost(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IPluginLog pluginLog,
        ITextureProvider textureProvider,
        IDataManager dataManager,
        Configuration config,
        HuntManager huntManager,
        MapDataManager mapDataManager,
        HuntTrainUI trainA,
        HuntTrainUI trainS,
        MapUI mapUi,
        HuntFinderUI finderUi,
        HuntPointMacroUI macroUi,
        NarrowRiftUI pointsUi,
        CounterUI counterUi,
        SpawnPointFinderUI spawnsUi)
    {
        this.pluginInterface = pluginInterface;
        this.framework = framework;
        this.pluginLog = pluginLog;
        this.config = config;
        this.trainA = trainA;
        this.trainS = trainS;
        this.mapUi = mapUi;
        this.finderUi = finderUi;
        this.macroUi = macroUi;
        this.pointsUi = pointsUi;
        this.counterUi = counterUi;
        this.spawnsUi = spawnsUi;
        this.resources = new WebUiResourceHandler(textureProvider, dataManager, huntManager, mapDataManager);

        var baseDir = this.pluginInterface.AssemblyLocation.DirectoryName ?? AppContext.BaseDirectory;
        this.uiRootPath = Path.Combine(baseDir, WebUiContracts.UiRootDirName);
        this.devServerUrl = Environment.GetEnvironmentVariable(WebUiContracts.DevServerEnvVar);
        this.config.WebUi ??= new WebUiPreferences();

        this.pluginInterface.Inject(this);
    }

    public bool IsWindowOpen(string route) =>
        this.windows.TryGetValue(route, out var win) && win.IsOpen;

    public void OpenRoute(string route, bool toggle = false)
    {
        if (this.disposed) return;
        var win = this.EnsureWindow(route);
        if (win == null) return;

        var open = toggle ? !win.IsOpen : true;
        win.IsOpen = open;
        if (open)
        {
            this.SetControllerVisibility(route, true);
            win.BringToFront();
            this.PushRouteState(route, win, force: true);
            this.PushPreferences(win);
        }
        else
        {
            this.SetControllerVisibility(route, false);
        }
    }

    public void SyncAndPush(long nowMs)
    {
        if (this.disposed) return;
        this.mapUi.TickBackgroundForWebUi(nowMs);
        this.pointsUi.PollTasksForWebUi();
        this.counterUi.TickForWebUi();
        this.trainA.CheckAndConsumeIpcImportForWebUi();
        this.trainS.CheckAndConsumeIpcImportForWebUi();

        // Sync controller visibility flags -> WebView windows (handles internal opens like SS alerts / IPC imports).
        this.SyncFlagToWindow(WebUiContracts.RouteTrainA, this.trainA.HuntTrainWindowVisible);
        this.SyncFlagToWindow(WebUiContracts.RouteTrainS, this.trainS.HuntTrainWindowVisible);
        this.SyncFlagToWindow(WebUiContracts.RouteMap, this.mapUi.MapVisible);
        this.SyncFlagToWindow(WebUiContracts.RouteFinder, this.finderUi.IsOpenForWebUi);
        this.SyncFlagToWindow(WebUiContracts.RouteMacro, this.macroUi.IsOpenForWebUi);
        this.SyncFlagToWindow(WebUiContracts.RoutePoints, this.pointsUi.IsOpen);
        this.SyncFlagToWindow(WebUiContracts.RouteCounter, this.counterUi.WindowVisible);
        this.SyncFlagToWindow(WebUiContracts.RouteSpawns, this.spawnsUi.WindowVisible);

        if (nowMs < this.nextPushMs) return;
        this.nextPushMs = nowMs + 180;

        foreach (var (route, win) in this.windows)
        {
            if (!win.IsOpen || !win.IsVisible) continue;
            this.PushRouteState(route, win, force: false);
        }
    }

    private void SyncFlagToWindow(string route, bool shouldOpen)
    {
        if (shouldOpen)
        {
            if (!this.windows.TryGetValue(route, out var existing) || !existing.IsOpen)
            {
                var win = this.EnsureWindow(route);
                if (win != null)
                {
                    win.IsOpen = true;
                    win.BringToFront();
                    this.PushRouteState(route, win, force: true);
                    this.PushPreferences(win);
                }
            }
        }
        else if (this.windows.TryGetValue(route, out var existing) && existing.IsOpen)
        {
            existing.IsOpen = false;
        }
    }

    private void SetControllerVisibility(string route, bool visible)
    {
        switch (route)
        {
            case WebUiContracts.RouteTrainA: this.trainA.HuntTrainWindowVisible = visible; break;
            case WebUiContracts.RouteTrainS: this.trainS.HuntTrainWindowVisible = visible; break;
            case WebUiContracts.RouteMap: this.mapUi.MapVisible = visible; break;
            case WebUiContracts.RouteFinder: this.finderUi.SetOpenForWebUi(visible); break;
            case WebUiContracts.RouteMacro: this.macroUi.SetOpenForWebUi(visible); break;
            case WebUiContracts.RoutePoints: if (!visible) this.pointsUi.CloseForWebUi(); break;
            case WebUiContracts.RouteCounter: this.counterUi.WindowVisible = visible; break;
            case WebUiContracts.RouteSpawns: this.spawnsUi.WindowVisible = visible; break;
        }
    }

    private IWebWindow? EnsureWindow(string route)
    {
        if (this.windows.TryGetValue(route, out var existing))
            return existing;

        if (!WebUiContracts.WindowSpecs.TryGetValue(route, out var spec))
            return null;

        var win = this.WebViewProvider.CreateWindow(new WebWindowOptions(
            Title: spec.Title,
            InitialSize: spec.Initial,
            SizeConstraints: new WindowSizeConstraints
            {
                MinimumSize = spec.Min,
                MaximumSize = spec.Max,
            },
            VirtualHostName: WebUiContracts.VirtualHostName,
            VirtualHostFolderPath: this.uiRootPath,
            BackgroundColorRgba: 0x00000000)
        {
            ShowTitleBar = false,
            ShowBorder = false,
            TransparentBackground = true,
            AllowBackgroundBlur = true,
            RememberLayout = true,
            FollowGlobalTheme = this.config.WebUi.ThemeMode == "auto",
        });

        win.RegisterResourceHandler("icons", this.resources.HandleIconAsync);
        win.RegisterResourceHandler("maps", this.resources.HandleMapAsync);
        win.RegisterResourceHandler("static", this.resources.HandleStaticAsync);
        win.VisibilityChanged += visible => win.IsAudioMuted = !visible;
        if (route == WebUiContracts.RouteMacroBar)
            win.IsTopMost = true;
        else
            win.Closed += () => this.SetControllerVisibility(route, false);

        this.RegisterBridgeCommands(route, win);
        win.Navigate(this.ResolveRouteUrl(route));
        this.windows[route] = win;
        this.PushPreferences(win);
        return win;
    }

    private string ResolveRouteUrl(string route) =>
        !string.IsNullOrWhiteSpace(this.devServerUrl)
            ? $"{this.devServerUrl.TrimEnd('/')}/#{route}"
            : $"https://{WebUiContracts.VirtualHostName}/index.html#{route}";

    private void RegisterBridgeCommands(string route, IWebWindow win)
    {
        var bridge = win.Bridge;

        bridge.RegisterCommand(WebUiContracts.CmdNavigate, payload =>
        {
            var target = GetStr(payload, "route");
            var toggle = GetBool(payload, "toggle");
            this.RunUi(() => this.OpenRoute(target, toggle));
            return new { ok = true };
        });

        bridge.RegisterCommand(WebUiContracts.CmdPrefsSet, payload =>
        {
            this.RunUi(() =>
            {
                var p = this.config.WebUi ??= new WebUiPreferences();
                if (payload.TryGetProperty("themeMode", out var tm)) p.ThemeMode = tm.GetString() ?? "auto";
                if (payload.TryGetProperty("accentPreset", out var ap)) p.AccentPreset = ap.GetString() ?? "glacier";
                if (payload.TryGetProperty("blurScale", out var bs) && bs.TryGetSingle(out var bsv)) p.BlurScale = Math.Clamp(bsv, 0.2f, 2.0f);
                if (payload.TryGetProperty("glassOpacity", out var go) && go.TryGetSingle(out var gov)) p.GlassOpacity = Math.Clamp(gov, 0.4f, 1.4f);
                if (payload.TryGetProperty("reducedMotion", out var rm)) p.ReducedMotion = rm.ValueKind == JsonValueKind.True;
                this.config.Save();
                foreach (var w in this.windows.Values)
                {
                    w.FollowGlobalTheme = p.ThemeMode == "auto";
                    this.PushPreferences(w);
                }
            });
            return new { ok = true };
        });

        bridge.RegisterCommand(WebUiContracts.CmdClipboardCopy, payload =>
        {
            var text = GetStr(payload, "text");
            var ok = false;
            try { ImGui.SetClipboardText(text); ok = true; } catch { }
            return new { ok };
        });

        bridge.RegisterCommand(WebUiContracts.CmdClipboardRead, _ =>
        {
            var text = "";
            try { text = ImGui.GetClipboardText() ?? ""; } catch { }
            return new { text };
        });

        bridge.RegisterCommand(WebUiContracts.CmdTrain, async payload =>
        {
            var rank = GetStr(payload, "rank", route == WebUiContracts.RouteTrainS ? "S" : "A");
            var ui = rank == "S" ? this.trainS : this.trainA;
            var action = GetStr(payload, "action");
            var world = (uint)GetInt(payload, "world");
            var key = GetStr(payload, "key");
            var target = GetStr(payload, "target");
            var value = GetBool(payload, "value");
            uint? versionTab = payload.TryGetProperty("versionTab", out var vt) && vt.TryGetUInt32(out var vtu) ? vtu : null;
            return await this.RunUiAsync<object>(() =>
            {
                var res = ui.WebUiDispatch(action, world, key, target, value, versionTab);
                this.PushRouteState(rank == "S" ? WebUiContracts.RouteTrainS : WebUiContracts.RouteTrainA, win, force: true);
                return res;
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdTrainSettings, async payload =>
        {
            var rank = GetStr(payload, "rank", route == WebUiContracts.RouteTrainS ? "S" : "A");
            var ui = rank == "S" ? this.trainS : this.trainA;
            var key = GetStr(payload, "key");
            var value = GetBool(payload, "value");
            return await this.RunUiAsync<object>(() =>
            {
                ui.WebUiDispatchSettings(key, value);
                this.PushRouteState(rank == "S" ? WebUiContracts.RouteTrainS : WebUiContracts.RouteTrainA, win, force: true);
                return new { ok = true };
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdTrainExtra, async payload =>
        {
            var rank = GetStr(payload, "rank", route == WebUiContracts.RouteTrainS ? "S" : "A");
            var ui = rank == "S" ? this.trainS : this.trainA;
            var action = GetStr(payload, "action");
            var text = GetStr(payload, "text");
            var flag = GetBool(payload, "flag");
            return await this.RunUiAsync<object>(() =>
            {
                var res = ui.WebUiDispatchExtra(action, text, flag);
                this.PushRouteState(rank == "S" ? WebUiContracts.RouteTrainS : WebUiContracts.RouteTrainA, win, force: true);
                return res;
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdMap, async payload =>
        {
            var action = GetStr(payload, "action");
            var cloned = payload.Clone();
            return await this.RunUiAsync<object>(() =>
            {
                var res = this.mapUi.WebUiDispatch(action, cloned);
                this.PushRouteState(WebUiContracts.RouteMap, win, force: true);
                return res;
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdFinder, async payload =>
        {
            var key = GetStr(payload, "key");
            var value = GetStr(payload, "value");
            return await this.RunUiAsync<object>(() =>
            {
                this.finderUi.WebUiDispatch(key, value);
                this.PushRouteState(WebUiContracts.RouteFinder, win, force: true);
                return new { ok = true };
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdMacro, async payload =>
        {
            var key = GetStr(payload, "key");
            var value = GetStr(payload, "value");
            var target = GetStr(payload, "target");
            var after = GetBool(payload, "after");
            return await this.RunUiAsync<object>(() =>
            {
                var res = this.macroUi.WebUiDispatch(key, value, target, after);
                if (this.windows.TryGetValue(WebUiContracts.RouteMacro, out var macroWin) && macroWin.IsOpen)
                    this.PushRouteState(WebUiContracts.RouteMacro, macroWin, force: true);
                if (this.windows.TryGetValue(WebUiContracts.RouteMacroBar, out var barWin) && barWin.IsOpen)
                    this.PushRouteState(WebUiContracts.RouteMacroBar, barWin, force: true);
                return res;
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdPoints, async payload =>
        {
            var action = GetStr(payload, "action");
            var cloned = payload.Clone();
            return await this.RunUiAsync<object>(() =>
            {
                var res = this.pointsUi.WebUiDispatch(action, cloned);
                this.PushRouteState(WebUiContracts.RoutePoints, win, force: true);
                return res;
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdCounter, async payload =>
        {
            var action = GetStr(payload, "action");
            var value = GetBool(payload, "value");
            var fateId = (uint)GetInt(payload, "fateId");
            return await this.RunUiAsync<object>(() =>
            {
                this.counterUi.WebUiDispatch(action, value, fateId);
                this.PushRouteState(WebUiContracts.RouteCounter, win, force: true);
                return new { ok = true };
            });
        });

        bridge.RegisterCommand(WebUiContracts.CmdSpawns, async payload =>
        {
            var action = GetStr(payload, "action");
            var mapId = (uint)GetInt(payload, "mapId");
            var text = GetStr(payload, "text");
            return await this.RunUiAsync<object>(() =>
            {
                var res = this.spawnsUi.WebUiDispatch(action, mapId, text);
                this.PushRouteState(WebUiContracts.RouteSpawns, win, force: true);
                return res;
            });
        });
    }

    private System.Threading.Tasks.Task<object> RunUiAsync<T>(Func<T> func)
    {
        if (this.disposed) return System.Threading.Tasks.Task.FromResult<object>(new { ok = false });
        return this.framework.RunOnFrameworkThread<object>(() =>
        {
            if (this.disposed) return new { ok = false };
            try
            {
                return func()!;
            }
            catch (Exception ex)
            {
                this.pluginLog.Error(ex, "WebUI command failed");
                return new { ok = false, error = ex.Message };
            }
        });
    }

    private void RunUi(Action action)
    {
        if (this.disposed) return;
        this.framework.RunOnFrameworkThread(() =>
        {
            if (this.disposed) return;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                this.pluginLog.Error(ex, "WebUI command failed");
            }
        });
    }

    private void PushPreferences(IWebWindow win)
    {
        var p = this.config.WebUi ??= new WebUiPreferences();
        win.Bridge.SetState(WebUiContracts.StatePreferences, new
        {
            themeMode = p.ThemeMode,
            accentPreset = p.AccentPreset,
            blurScale = p.BlurScale,
            glassOpacity = p.GlassOpacity,
            reducedMotion = p.ReducedMotion,
        });
    }

    private void PushRouteState(string route, IWebWindow win, bool force)
    {
        var (channel, snapshot) = route switch
        {
            WebUiContracts.RouteHub => (WebUiContracts.StateHub, BuildHubSnapshot()),
            WebUiContracts.RouteTrainA => (WebUiContracts.StateTrainA, this.trainA.WebUiSnapshot()),
            WebUiContracts.RouteTrainS => (WebUiContracts.StateTrainS, this.trainS.WebUiSnapshot()),
            WebUiContracts.RouteMap => (WebUiContracts.StateMap, this.mapUi.WebUiSnapshot()),
            WebUiContracts.RouteFinder => (WebUiContracts.StateFinder, this.finderUi.WebUiSnapshot()),
            WebUiContracts.RouteMacro => (WebUiContracts.StateMacro, this.macroUi.WebUiSnapshot()),
            WebUiContracts.RouteMacroBar => (WebUiContracts.StateMacro, this.macroUi.WebUiSnapshot()),
            WebUiContracts.RoutePoints => (WebUiContracts.StatePoints, this.pointsUi.WebUiSnapshot()),
            WebUiContracts.RouteCounter => (WebUiContracts.StateCounter, this.counterUi.WebUiSnapshot()),
            WebUiContracts.RouteSpawns => (WebUiContracts.StateSpawns, this.spawnsUi.WebUiSnapshot()),
            _ => ("", null),
        };
        if (channel.Length == 0 || snapshot == null) return;

        var json = JsonSerializer.Serialize(snapshot);
        if (!force && this.lastJson.TryGetValue(route, out var prev) && prev == json)
            return;
        this.lastJson[route] = json;
        win.Bridge.SetState(channel, snapshot);
    }

    private object BuildHubSnapshot() => new
    {
        openRoutes = new
        {
            trainA = this.IsWindowOpen(WebUiContracts.RouteTrainA),
            trainS = this.IsWindowOpen(WebUiContracts.RouteTrainS),
            map = this.IsWindowOpen(WebUiContracts.RouteMap),
            finder = this.IsWindowOpen(WebUiContracts.RouteFinder),
            macro = this.IsWindowOpen(WebUiContracts.RouteMacro),
            points = this.IsWindowOpen(WebUiContracts.RoutePoints),
            counter = this.IsWindowOpen(WebUiContracts.RouteCounter),
            spawns = this.IsWindowOpen(WebUiContracts.RouteSpawns),
        },
        prefs = this.config.WebUi,
    };

    private static string GetStr(JsonElement el, string prop, string def = "") =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) ? (v.GetString() ?? def) : def;

    private static bool GetBool(JsonElement el, string prop, bool def = false) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) &&
        (v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && def));

    private static int GetInt(JsonElement el, string prop, int def = 0) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.TryGetInt32(out var i) ? i : def;

    public void Dispose()
    {
        if (this.disposed) return;
        this.disposed = true;
        foreach (var win in this.windows.Values)
            win.Dispose();
        this.windows.Clear();
    }
}
