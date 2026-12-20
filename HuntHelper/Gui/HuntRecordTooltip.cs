using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Numerics;

namespace HuntHelper.Gui;

internal static class HuntRecordTooltip
{
    private static readonly Lazy<ISharedImmediateTexture?> Sonar = Icon("Sonar");
    private static readonly Lazy<ISharedImmediateTexture?> Nest = Icon("Nest");

    private static Lazy<ISharedImmediateTexture?> Icon(string name) => new(() =>
    {
        try
        {
            return Plugin.TextureProvider.GetFromManifestResource(typeof(HuntRecordTooltip).Assembly,
                $"HuntHelper.Data.Icons.{name}.png");
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, $"Could not load the {name} record icon");
            return null;
        }
    });

    private static HuntRecordIcon ToIcon(HuntRecordSource source) => source switch
    {
        HuntRecordSource.Sonar => HuntRecordIcon.Sonar,
        HuntRecordSource.Nest => HuntRecordIcon.Nest,
        _ => HuntRecordIcon.None,
    };

    internal static (string Text, HuntRecordIcon Origin, HuntRecordIcon Update) Format(HuntTrainMob mob, string map)
    {
        var detail = HuntRecordInfo.Describe(mob, out var latest);
        var text = FormattableString.Invariant($"{mob.WorldName} · {map} ({mob.Position.X:0.0}, {mob.Position.Y:0.0})\n{detail}");
        return (text, mob.IsEffectivelyPreRecordedPoint ? HuntRecordIcon.None : ToIcon(mob.Source), ToIcon(latest));
    }

    internal static void Draw(HuntTrainMob mob, string map, string prefix = "")
    {
        var (text, origin, update) = Format(mob, map);
        Draw(prefix + text, origin, update);
    }

    // The last two lines are always the record origin and the latest reliable time.
    internal static void Draw(string text, HuntRecordIcon origin, HuntRecordIcon update)
    {
        var lines = text.Split('\n');
        ImGui.BeginTooltip();
        try
        {
            for (var i = 0; i < lines.Length; i++)
            {
                ImGui.TextUnformatted(lines[i]);
                var icon = i == lines.Length - 1 ? update : i == lines.Length - 2 ? origin : HuntRecordIcon.None;
                if (icon == HuntRecordIcon.None) continue;
                var texture = (icon == HuntRecordIcon.Sonar ? Sonar : Nest).Value;
                var size = ImGui.GetTextLineHeight();
                ImGui.SameLine(0, size * .32f);
                if (texture != null && texture.TryGetWrap(out var wrap, out _))
                    ImGui.Image(wrap.Handle, new Vector2(size * 1.1f));
                else
                    ImGui.TextUnformatted(icon == HuntRecordIcon.Sonar ? "【S】" : "【雀】");
            }
        }
        finally { ImGui.EndTooltip(); }
    }
}
