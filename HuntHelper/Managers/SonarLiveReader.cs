using Dalamud.Plugin.Services;
using HuntHelper.Utilities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace HuntHelper.Managers;

/// <summary>Requests fresh data through Sonar and reads its local hunt tracker on the game thread.</summary>
internal sealed class SonarLiveReader(ICommandManager commands)
{
    private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

    // Resolve the live command owner on every access. Sonar can be reloaded independently.
    private object? Client(out object? host, out string error)
    {
        host = null;
        if (!commands.Commands.TryGetValue("/sonar", out var command) || command.Handler.Target is not { } target)
        {
            error = "Sonar 未加载";
            return null;
        }
        host = target;
        var type = host.GetType();
        error = "当前 Sonar 版本不支持读取狩猎列表";
        if (type.FullName != "SonarPlugin.SonarCommands" || type.Assembly.GetName().Name != "SonarPlugin") return null;
        return type.GetProperty("Client", Public | BindingFlags.NonPublic)?.GetValue(host);
    }

    internal SonarRelayRequest TryRequestRelayData()
    {
        try
        {
            var client = Client(out _, out _);
            if (client == null || Read(Read(client, "Connection"), "IsConnected") is not true)
                return SonarRelayRequest.Unavailable;
            var request = client.GetType().GetMethod("RequestRelayData", Public, null, Type.EmptyTypes, null);
            if (request == null || request.ReturnType != typeof(void) || request.ContainsGenericParameters)
                return SonarRelayRequest.Unavailable;

            // 15.757/15.758 Debug → Request Relay Data also changes and saves the user's
            // hunt/FATE preferences. Only invoke the request itself and respect existing filters.
            var limited = Read(Read(Read(client, "Configuration"), "HuntConfig"), "TrackAll") is false;
            request.Invoke(client, null);
            return limited ? SonarRelayRequest.Filtered : SonarRelayRequest.Sent;
        }
        catch (Exception)
        {
            return SonarRelayRequest.Unavailable;
        }
    }

    internal bool TryRead(bool sRank, out List<SonarLiveEntry> entries, out string error)
    {
        entries = [];
        try
        {
            if (HuntStates(Client(out var host, out error)) is not { } states || host == null) return false;
            error = "";

            // Match Sonar's display lifetime for S and A hunts, not its shorter B-rank timer.
            var plugin = host.GetType().GetProperty("Plugin", Public | BindingFlags.NonPublic)?.GetValue(host);
            var timer = Read(Read(plugin, "Configuration"), "DisplayHuntUpdateTimer");
            var lifetimeMs = 1000d * (timer is int seconds ? Math.Clamp(seconds, 60, 604800) : 3600);
            var rank = sRank ? "S" : "A";
            foreach (var state in states)
            {
                if (state != null && TryCopy(state, rank, lifetimeMs, out var entry)) entries.Add(entry);
            }
            return true;
        }
        catch (Exception)
        {
            // A disappearing tracker or a changed layout must never result in a partial import.
            entries.Clear();
            error = "Sonar 狩猎列表暂时不可用";
            return false;
        }
    }

    internal bool TryReadABObservations(
        uint territoryId,
        Func<uint, string?> resolveWorldName,
        Func<uint, float> resolveMapScale,
        out List<NestDirectSpotService.ParsedObservation> observations)
    {
        observations = [];
        try
        {
            if (HuntStates(Client(out var host, out _)) is not { } states || host == null) return false;
            var mapScale = resolveMapScale(territoryId);
            if (!float.IsFinite(mapScale) || mapScale <= 0) return false;
            var maxCoord = MapHelpers.MapScaleToMaxCoord((ushort)mapScale) + 1f;
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var state in states)
            {
                if (state == null) continue;
                var relay = ReadDeclaredRelay(state);
                var info = Read(relay, "Info");
                var infoRank = Read(info, "Rank")?.ToString();
                if (infoRank is not ("A" or "B")) continue;
                if (Read(relay, "ZoneId") is not uint zone || zone != territoryId) continue;
                if (Read(relay, "WorldId") is not uint worldId || worldId == 0) continue;
                if (Read(relay, "Release")?.ToString() == "Hold") continue;
                var worldName = resolveWorldName(worldId);
                if (string.IsNullOrWhiteSpace(worldName)) continue;
                if (Read(relay, "InstanceId") is not uint inst || inst > 9) inst = 0;
                if (Read(state, "LastSeen") is not double seen || !double.IsFinite(seen) || seen <= 0 || seen > nowMs + 60_000)
                    continue;
                var coords = Read(relay, "Coords");
                if (Read(coords, "X") is not float x || Read(coords, "Z") is not float z ||
                    !float.IsFinite(x) || !float.IsFinite(z) || (x == 0 && z == 0))
                    continue;
                var mapPos = MapHelpers.ConvertToMapCoordinate(new Vector3(x, 0f, z), mapScale);
                if (!float.IsFinite(mapPos.X) || !float.IsFinite(mapPos.Y) ||
                    mapPos.X < 1f || mapPos.X > maxCoord || mapPos.Y < 1f || mapPos.Y > maxCoord)
                    continue;
                observations.Add(new(worldName, territoryId, inst, mapPos.X, mapPos.Y, (long)seen, infoRank));
            }
            return true;
        }
        catch
        {
            observations.Clear();
            return false;
        }
    }

    internal bool TryReadAKills(out List<SonarLiveEntry> kills, out string error)
    {
        kills = [];
        try
        {
            if (HuntStates(Client(out var host, out error)) is not { } states || host == null) return false;
            error = "";
            var plugin = host.GetType().GetProperty("Plugin", Public | BindingFlags.NonPublic)?.GetValue(host);
            var timer = Read(Read(plugin, "Configuration"), "DisplayHuntUpdateTimer");
            var lifetimeMs = 1000d * (timer is int seconds ? Math.Clamp(seconds, 60, 604800) : 3600);
            foreach (var state in states)
            {
                if (state != null && TryCopy(state, "A", lifetimeMs, out var entry) && entry.KilledUtc.HasValue)
                    kills.Add(entry);
            }
            return true;
        }
        catch (Exception)
        {
            kills.Clear();
            error = "Sonar A 怪击杀列表暂时不可用";
            return false;
        }
    }

    internal bool TryReadSKills(out List<SonarLiveEntry> kills, out string error)
    {
        kills = [];
        try
        {
            if (HuntStates(Client(out var host, out error)) is not { } states || host == null) return false;
            error = "";
            foreach (var state in states)
            {
                if (state != null && TryCopySKill(state, double.MaxValue, out var entry)) kills.Add(entry);
            }
            return true;
        }
        catch (Exception)
        {
            kills.Clear();
            error = "Sonar 击杀列表暂时不可用";
            return false;
        }
    }

    internal static bool TryCopySKill(object state, double lifetimeMs, out SonarLiveEntry entry)
    {
        entry = default;
        if (Read(state, "LastSeenAgo") is not double age || !double.IsFinite(age) || age > lifetimeMs || age < -60000 ||
            Read(state, "LastSeen") is not double seen || Read(state, "LastFound") is not double found ||
            Read(state, "LastKilled") is not double killed || !double.IsFinite(killed) || killed <= 0 ||
            !double.IsFinite(seen) || !double.IsFinite(found) || found < 0 ||
            killed > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return false;

        var status = Read(state, "Status")?.ToString();
        if (status != "Killed" || killed < found) return false;

        var relay = ReadDeclaredRelay(state);
        var info = Read(relay, "Info");
        var infoRank = Read(info, "Rank")?.ToString();
        if (Read(relay, "Id") is not uint id || id == 0 ||
            !(infoRank == "S" || (infoRank == "SS" && HuntMobMarkerPalette.IsSSMain(id))) ||
            Read(relay, "WorldId") is not uint world || world == 0 ||
            Read(relay, "ZoneId") is not uint zone || zone == 0 ||
            Read(info, "ZoneIds") is not IReadOnlySet<uint> zones || !zones.Contains(zone) ||
            Read(relay, "InstanceId") is not uint instance || instance > 9 ||
            Read(relay, "ActorId") is not uint actor || actor is 0 or 0xE0000000 ||
            Read(relay, "CurrentHp") is not uint hp || hp != 0 ||
            Read(relay, "MaxHp") is not uint maxHp || maxHp <= 1 ||
            Read(relay, "Release")?.ToString() == "Hold") return false;

        if (!Equals(Read(state, "LastSeen"), seen) || !Equals(Read(state, "LastKilled"), killed) ||
            !Equals(Read(state, "LastFound"), found) || !Equals(Read(relay, "ActorId"), actor) ||
            !Equals(Read(relay, "CurrentHp"), hp)) return false;

        var killedUtc = DateTimeOffset.FromUnixTimeMilliseconds((long)killed).UtcDateTime;
        var foundUtc = found > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)found).UtcDateTime : killedUtc;
        entry = new(id, world, zone, instance, default, foundUtc, killedUtc, killedUtc);
        return true;
    }

    private static IEnumerable? HuntStates(object? client)
    {
        var hunts = Read(Read(client, "Trackers"), "Hunts");
        var states = Read(Read(hunts, "Data"), "States");
        return Read(states, "Values") as IEnumerable;
    }

    internal static bool TryCopy(object state, string rank, double lifetimeMs, out SonarLiveEntry entry)
    {
        entry = default;
        if (Read(state, "LastSeenAgo") is not double age || !double.IsFinite(age) || age > lifetimeMs || age < -60000 ||
            Read(state, "LastSeen") is not double seen || Read(state, "LastFound") is not double found ||
            Read(state, "LastKilled") is not double killed || !double.IsFinite(killed) || killed < 0 ||
            !double.IsFinite(seen) || !double.IsFinite(found) || found < 0 || seen < found ||
            seen > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return false;

        // A tracker keeps LastKilled across spawns. Only the current killed state is evidence
        // of a death. A kill received without a preceding sighting can have LastFound == 0.
        var status = Read(state, "Status")?.ToString();
        var isKill = rank == "A" && status == "Killed" && killed == seen && killed > found;
        if (!isKill && (status is not ("Found" or "Updated") || found <= killed)) return false;

        // RelayState<T>.Relay hides the untyped base property, so request only the derived member.
        var relay = ReadDeclaredRelay(state);
        var info = Read(relay, "Info");
        var infoRank = Read(info, "Rank")?.ToString();
        if (Read(relay, "Id") is not uint id || id == 0 ||
            !(infoRank == rank || (rank == "S" && !isKill && infoRank == "SS" && HuntMobMarkerPalette.IsSSMain(id))) ||
            Read(relay, "WorldId") is not uint world || world == 0 ||
            Read(relay, "ZoneId") is not uint zone || zone == 0 ||
            Read(info, "ZoneIds") is not IReadOnlySet<uint> zones || !zones.Contains(zone) ||
            Read(relay, "InstanceId") is not uint instance || instance > 9 ||
            Read(relay, "ActorId") is not uint actor || actor is 0 or 0xE0000000 ||
            // An unpopulated HuntRelay starts with 1/1 HP, even though IsAlive() would be true.
            Read(relay, "CurrentHp") is not uint hp || (hp == 0) != isKill ||
            Read(relay, "MaxHp") is not uint maxHp || maxHp <= 1 || hp > maxHp ||
            Read(relay, "Release")?.ToString() == "Hold") return false;

        var position = default(Vector3);
        if (!isKill)
        {
            // SonarHuntProvider records world coordinates using SwapYZ(), not map flag coordinates.
            var coords = Read(relay, "Coords");
            if (Read(coords, "X") is not float x || Read(coords, "Z") is not float y || Read(coords, "Y") is not float z ||
                !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || (x == 0 && y == 0 && z == 0)) return false;
            position = new(x, y, z);
        }

        // Trackers update in the background. Drop a torn snapshot and try again on the next poll.
        if (!Equals(Read(state, "LastSeen"), seen) || !Equals(Read(state, "LastKilled"), killed) ||
            !Equals(Read(state, "LastFound"), found) || !Equals(Read(relay, "ActorId"), actor) ||
            !Equals(Read(relay, "CurrentHp"), hp)) return false;
        var seenUtc = DateTimeOffset.FromUnixTimeMilliseconds((long)seen).UtcDateTime;
        entry = new(id, world, zone, instance, position,
            DateTimeOffset.FromUnixTimeMilliseconds((long)found).UtcDateTime, seenUtc, isKill ? seenUtc : null);
        return true;
    }

    private static readonly ConditionalWeakTable<Type, MemberCache> TypeMembers = new();

    private sealed class MemberCache(Type type)
    {
        private readonly Dictionary<string, Func<object, object?>?> _getters = new(StringComparer.Ordinal);
        private readonly PropertyInfo? _declaredRelay = type.GetProperty("Relay", Public | BindingFlags.DeclaredOnly);

        internal object? Read(object source, string member)
        {
            if (!_getters.TryGetValue(member, out var getter))
            {
                var prop = type.GetProperty(member, Public);
                if (prop != null) getter = prop.GetValue;
                else
                {
                    var field = type.GetField(member, Public);
                    getter = field != null ? field.GetValue : null;
                }
                _getters[member] = getter;
            }
            return getter?.Invoke(source);
        }

        internal object? ReadDeclaredRelay(object source) => _declaredRelay?.GetValue(source);
    }

    private static object? Read(object? source, string member)
    {
        if (source == null) return null;
        return TypeMembers.GetValue(source.GetType(), static t => new MemberCache(t)).Read(source, member);
    }

    private static object? ReadDeclaredRelay(object? source)
    {
        if (source == null) return null;
        return TypeMembers.GetValue(source.GetType(), static t => new MemberCache(t)).ReadDeclaredRelay(source);
    }
}
