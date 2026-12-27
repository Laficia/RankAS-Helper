using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using HuntHelper.Utilities;
using System;

namespace HuntHelper.Managers;

internal sealed class EorzeaChatClock : IDisposable
{
    private readonly IChatGui chat;
    private readonly Func<bool> _annotateLocalTimeEnabled;
    private SeString? _lastAnnouncement;
    internal event Action<int>? PublicEtAnnounced;

    internal EorzeaChatClock(IChatGui chat, Func<bool>? annotateLocalTimeEnabled = null)
    {
        this.chat = chat;
        _annotateLocalTimeEnabled = annotateLocalTimeEnabled ?? (() => true);
        chat.CheckMessageHandled += Annotate;
    }

    private void Annotate(IHandleableChatMessage message)
    {
        // Echo also lets a player try /echo ET12：00 privately.
        if (message.IsHandled || (message.LogKind != XivChatType.Echo && !IsPlayerChat(message.LogKind))) return;
        var text = message.OriginalMessage.ToDalamudString().TextValue;
        if (_annotateLocalTimeEnabled())
            AnnotateLocalTime(message, text);
        if (PublicEtAnnounced != null && message.LogKind is XivChatType.Say or XivChatType.Shout or XivChatType.Yell &&
            EorzeaChatTime.TryReadPublicAnnouncement(text, out var minute) && !ReferenceEquals(message.Message, _lastAnnouncement) &&
            IsPlayerSender(message))
        {
            _lastAnnouncement = message.Message;
            try { PublicEtAnnounced?.Invoke(minute); }
            catch (Exception ex) { PluginLog.Warning(ex, "Could not apply a public ET announcement"); }
        }
    }

    private static void AnnotateLocalTime(IHandleableChatMessage message, string text)
    {
        var times = EorzeaChatTime.ParseMinutes(text);
        if (times.Count == 0 && !EorzeaChatTime.IsStandaloneEtIcon(text)) return;

        long serverTime = message.Timestamp > 0 ? message.Timestamp : Framework.GetServerTime();
        var receivedAt = serverTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(serverTime) : DateTimeOffset.UtcNow;
        var current = message.Message;
        var annotation = times.Count == 0
            ? EorzeaChatTime.FormatCurrent(receivedAt, TimeZoneInfo.Local)
            : EorzeaChatTime.Format(times, receivedAt, TimeZoneInfo.Local);
        var suffix = $" 〔{annotation}〕";
        if (current.TextValue.EndsWith(suffix, StringComparison.Ordinal)) return;
        message.Message = new SeStringBuilder().Append(current).AddText(suffix).BuiltString;
    }

    private static bool IsPlayerSender(IHandleableChatMessage message)
    {
        // On CN, Say/Shout/Yell can have neither a relationship nor a player link.
        if (message.SourceKind is XivChatRelationKind.LocalPlayer or XivChatRelationKind.PartyMember or
            XivChatRelationKind.AllianceMember or XivChatRelationKind.OtherPlayer) return true;
        if (message.SourceKind != XivChatRelationKind.None) return false;
        var sender = message.OriginalSender.ToDalamudString();
        bool linked = false;
        foreach (var payload in sender.Payloads)
        {
            if (payload is DalamudLinkPayload) return false;
            if (payload is PlayerPayload player && !string.IsNullOrWhiteSpace(player.PlayerName)) linked = true;
        }
        if (linked) return true;

        // Inspect the original sender only. Ignore plugin labels, blank names and NPC/system text.
        var name = sender.TextValue.AsSpan().Trim();
        int suffix = name.IndexOfAny('@', '＠', '\uE05D');
        if (suffix > 0) name = name[..suffix].TrimEnd();
        if (name.Length is < 1 or > 32 || name.Equals("Sonar", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Dalamud", StringComparison.OrdinalIgnoreCase)) return false;
        bool hasLetter = false;
        bool playerForm = message.Timestamp > 0 || suffix > 0;
        foreach (var ch in name)
        {
            if (char.IsLetter(ch)) hasLetter = true;
            else if (ch is not (' ' or '-' or '\'' or '·')) return false;
            playerForm |= ch > 127 || ch == ' ';
        }
        return hasLetter && playerForm;
    }

    private static bool IsPlayerChat(XivChatType type) => type is
        XivChatType.Say or XivChatType.Shout or XivChatType.Yell or XivChatType.TellIncoming or XivChatType.TellOutgoing or
        XivChatType.Party or XivChatType.CrossParty or XivChatType.Alliance or XivChatType.FreeCompany or
        XivChatType.NoviceNetwork or XivChatType.PvPTeam or XivChatType.CustomEmote or
        >= XivChatType.Ls1 and <= XivChatType.Ls8 or XivChatType.CrossLinkShell1 or
        >= XivChatType.CrossLinkShell2 and <= XivChatType.CrossLinkShell8;

    public void Dispose()
    {
        chat.CheckMessageHandled -= Annotate;
        PublicEtAnnounced = null;
        _lastAnnouncement = null;
    }
}
