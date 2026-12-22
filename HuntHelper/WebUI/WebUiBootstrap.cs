using System;
using System.Runtime.CompilerServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HuntHelper.Gui;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;

namespace HuntHelper.WebUI;

/// <summary>
/// Isolates all Dalamud WebView references behind <see cref="MethodImplOptions.NoInlining"/>
/// so legacy Dalamud builds without <c>IWebViewProvider</c> cleanly fall back to ImGui without
/// raising <see cref="TypeLoadException"/> when JIT-compiling <see cref="Plugin"/>.
/// </summary>
internal static class WebUiBootstrap
{
    internal static bool IsSupported =>
        typeof(IDalamudPluginInterface).Assembly
            .GetType("Dalamud.Plugin.Services.IWebViewProvider") is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static WebUiHost? TryCreate(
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
        if (!IsSupported || !(config.WebUi?.Enabled ?? true))
            return null;

        try
        {
            return new WebUiHost(
                pluginInterface, framework, pluginLog, textureProvider, dataManager,
                config, huntManager, mapDataManager,
                trainA, trainS, mapUi, finderUi, macroUi, pointsUi, counterUi, spawnsUi);
        }
        catch (Exception ex)
        {
            pluginLog.Warning(ex, "WebUI initialization failed; falling back to legacy ImGui windows.");
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void OpenRoute(object host, string route, bool toggle = false) =>
        ((WebUiHost)host).OpenRoute(route, toggle);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SyncAndPush(object host, long nowMs) =>
        ((WebUiHost)host).SyncAndPush(nowMs);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Dispose(object host) =>
        ((WebUiHost)host).Dispose();
}
