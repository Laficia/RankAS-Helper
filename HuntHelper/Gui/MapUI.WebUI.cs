using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

partial class MapUI
{
    internal Action<Managers.Hunts.Models.HuntTrainMob, string, string>? ShoutMob { get; set; }
    private static string Hex(Vector4 c)
    {
        var r = Math.Clamp((int)MathF.Round(c.X * 255f), 0, 255);
        var g = Math.Clamp((int)MathF.Round(c.Y * 255f), 0, 255);
        var b = Math.Clamp((int)MathF.Round(c.Z * 255f), 0, 255);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static bool TryParseHex(string? hex, Vector4 fallback, out Vector4 result)
    {
        result = fallback;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length != 6) return false;
        if (!byte.TryParse(s[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) ||
            !byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) ||
            !byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            return false;
        result = new Vector4(r / 255f, g / 255f, b / 255f, fallback.W);
        return true;
    }

    internal void TickBackgroundForWebUi(long nowMs)
    {
        if (_disposed) return;
        var imageVersion = _huntManager.UpdateImageDownloads();
        if (imageVersion != null)
        {
            _configuration.MapImagesVer = imageVersion;
            _configuration.Save();
        }
        CheckMapImageVer();
        if (MapVisible || _enableBackgroundScan || _huntManager.IsRecordingTrain)
            UpdateMobInfo(nowMs);
    }

    internal object WebUiSnapshot()
    {
        var maxCoord = MapZoneMaxCoord;
        var mapInfo = _mapDataManager.FindMap(_territoryId);
        var spawnPoints = mapInfo?.Positions?.Select((sp, idx) => new
        {
            index = idx,
            x = sp.Position.X,
            y = sp.Position.Y,
            a = sp.A,
            b = sp.B,
            s = sp.S,
            taken = sp.Taken,
            matches = (_displayA && sp.A) || (_displayB && sp.B) || (_displayS && sp.S),
        }).ToArray() ?? [];

        var mobs = new List<object>();
        var current = _huntManager.CurrentMobs;
        for (var i = 0; i < current.Count; i++)
        {
            var entry = current[i];
            var mob = entry.Mob;
            if (!mob.IsValid()) continue;
            var kind = _huntManager.GetMobVisualKind(mob.NameId);
            var col = ResolveMobColour(kind);
            var hp = mob.MaxHp > 0 ? Math.Round(mob.CurrentHp * 100.0 / mob.MaxHp, 1) : 0;
            mobs.Add(new
            {
                entityId = mob.EntityId,
                nameId = mob.NameId,
                name = mob.Name.TextValue,
                rank = entry.Rank.ToString(),
                kind = kind.ToString().ToLowerInvariant(),
                color = Hex(col),
                x = ConvertPosToCoordinate(mob.Position.X),
                y = ConvertPosToCoordinate(mob.Position.Z),
                hpPercent = hp,
                dead = mob.IsDead,
            });
        }

        object? player = null;
        if (_objectTable?.LocalPlayer is { } lp)
        {
            player = new
            {
                x = ConvertPosToCoordinate(lp.Position.X),
                y = ConvertPosToCoordinate(lp.Position.Z),
                rotation = lp.Rotation,
            };
        }

        return new
        {
            visible = MapVisible,
            territoryId = _territoryId,
            mapId = MapHelpers.GetMapID(_territoryId),
            territoryName = _territoryName,
            instance = Instance,
            worldName = WorldName,
            maxCoord = maxCoord > 0 ? maxCoord : 41f,
            scale = _mapZoneScale,
            recording = _mapDataManager.IsRecording(_territoryId),
            useMapImages = _useMapImages,
            mapImageOpacity = _mapImageOpacityAsPercentage,
            windowOpacity = _mapWindowOpacityAsPercentage,
            showOptions = _showOptionsWindow,
            showWorldName = _showWorldName,
            showZoneName = _showZoneName,
            displayA = _displayA,
            displayB = _displayB,
            displayS = _displayS,
            enableBackgroundScan = _enableBackgroundScan,
            saveSpawnData = _saveSpawnData,
            useRankMobColours = _useRankMobColours,
            allRadiusModifier = _allRadiusModifier,
            mobIconRadiusModifier = _mobIconRadiusModifier,
            spawnPointRadiusModifier = _spawnPointRadiusModifier,
            playerIconRadiusModifier = _playerIconRadiusModifier,
            detectionCircleModifier = _detectionCircleModifier,
            colours = new
            {
                spawn = Hex(_spawnPointColour),
                b = Hex(_bMobColour),
                a = Hex(_aMobColour),
                s = Hex(_sMobColour),
                ss = Hex(_ssMobColour),
                ssMinion = Hex(_ssMinionMobColour),
                player = Hex(_playerIconBackgroundColour),
                detection = Hex(_detectionCircleColour),
                direction = Hex(_directionLineColour),
            },
            alerts = new
            {
                ttsA = _ttsAEnabled,
                ttsB = _ttsBEnabled,
                ttsS = _ttsSEnabled,
                chatA = _chatAEnabled,
                chatB = _chatBEnabled,
                chatS = _chatSEnabled,
                flyA = _flyTxtAEnabled,
                flyB = _flyTxtBEnabled,
                flyS = _flyTxtSEnabled,
                pointA = _pointToARank,
                pointB = _pointToBRank,
                pointS = _pointToSRank,
                pointerScale = _diamondModifier,
                ttsVolume = _ttsVoiceVolume,
                ttsAMessage = _ttsAMessage,
                ttsBMessage = _ttsBMessage,
                ttsSMessage = _ttsSMessage,
                chatAMessage = _chatAMessage,
                chatBMessage = _chatBMessage,
                chatSMessage = _chatSMessage,
            },
            stats = new
            {
                a = _configuration.AFoundCount,
                b = _configuration.BFoundCount,
                s = _configuration.SFoundCount,
            },
            player,
            spawnPoints,
            mobs,
            imageStatus = _huntManager.DownloadingImages
                ? $"正在下载地图 ({_huntManager.CompletedImageDownloads}/{_huntManager.TotalImageDownloads})"
                : _huntManager.HasDownloadErrors
                    ? $"部分地图下载失败 ({_huntManager.DownloadErrors.Count})"
                    : "",
        };
    }

    internal object WebUiDispatch(string action, JsonElement payload)
    {
        string Str(string p, string def = "") =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) ? (el.GetString() ?? def) : def;
        bool Bool(string p, bool def = false) =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) && (el.ValueKind == JsonValueKind.True || (el.ValueKind == JsonValueKind.False ? false : def));
        float Flt(string p, float def = 0f) =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) && el.TryGetSingle(out var v) ? v : def;
        int Int(string p, int def = 0) =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) && el.TryGetInt32(out var v) ? v : def;

        switch (action)
        {
            case "flag-mob":
                var entityId = (uint)Int("entityId");
                var target = _huntManager.CurrentMobs.FirstOrDefault(m => m.Mob.IsValid() && m.Mob.EntityId == entityId);
                if (target.Mob != null && target.Mob.IsValid())
                {
                    _huntManager.SendChatMessage(true,
                        "<exclamationrectangle> <name> <flag> -- <rank> <exclamationrectangle>",
                        _territoryId, MapHelpers.GetMapID(_territoryId), Instance,
                        target.Mob, _mapZoneScale);
                    return new { ok = true };
                }
                return new { ok = false, error = "目标已离开视野" };

            case "shout-mob":
            {
                var shoutEntityId = (uint)Int("entityId");
                var found = _huntManager.CurrentMobs.FirstOrDefault(m => m.Mob.IsValid() && m.Mob.EntityId == shoutEntityId);
                if (found.Mob == null || !found.Mob.IsValid())
                    return new { ok = false, message = "目标已离开视野" };
                if (ShoutMob == null)
                    return new { ok = false, message = "喊话接口尚未就绪" };

                var mob = found.Mob;
                var mapId = MapHelpers.GetMapID(_territoryId);
                var coord = new Vector2(ConvertPosToCoordinate(mob.Position.X), ConvertPosToCoordinate(mob.Position.Z));
                var worldId = _playerState.CurrentWorld.RowId;
                var worldName = WorldName;
                var mobName = mob.Name.TextValue;
                var hpText = mob.MaxHp > 0
                    ? $"{Math.Round(mob.CurrentHp * 100.0 / mob.MaxHp, 1):0.#}%"
                    : "未知";
                var template = $"/sh 当前狩猎怪【<名字>】,剩余血量【{hpText}】,当前怪物坐标【<flag>】";
                var trainMob = new Managers.Hunts.Models.HuntTrainMob(
                    mobName,
                    mob.NameId,
                    _territoryId,
                    mapId,
                    Instance,
                    _territoryName,
                    coord,
                    DateTime.UtcNow,
                    worldId: worldId == 0 ? 1u : worldId,
                    worldName: worldName);
                ShoutMob(trainMob, template, found.Rank.ToString());
                return new { ok = true, message = $"已喊话：{mobName} ({hpText})" };
            }

            case "toggle-spawn":
                var idx = Int("index", -1);
                var map = _mapDataManager.FindMap(_territoryId);
                if (map?.Positions != null && idx >= 0 && idx < map.Positions.Count)
                {
                    map.Positions[idx].Taken = !map.Positions[idx].Taken;
                    return new { ok = true };
                }
                return new { ok = false };

            case "preset-apply":
                ApplyPreset(Int("preset", 1));
                return new { ok = true };

            case "preset-save":
                SavePresetByCommand(Int("preset", 1));
                return new { ok = true };

            case "open-counter":
                ToggleCounterWindow?.Invoke();
                return new { ok = true };

            case "open-spawns":
                ToggleSpawnPointWindow?.Invoke();
                return new { ok = true };

            case "set-option":
                var key = Str("key");
                switch (key)
                {
                    case "displayA": _displayA = Bool("value"); break;
                    case "displayB": _displayB = Bool("value"); break;
                    case "displayS": _displayS = Bool("value"); break;
                    case "useMapImages": _useMapImages = Bool("value"); break;
                    case "showWorldName": _showWorldName = Bool("value"); break;
                    case "showZoneName": _showZoneName = Bool("value"); break;
                    case "enableBackgroundScan": _enableBackgroundScan = Bool("value"); break;
                    case "saveSpawnData": _saveSpawnData = Bool("value"); break;
                    case "useRankMobColours": _useRankMobColours = Bool("value"); break;
                    case "showOptions": _showOptionsWindow = Bool("value"); break;
                    case "mapImageOpacity": _mapImageOpacityAsPercentage = Math.Clamp(Flt("value", 100), 10, 100); break;
                    case "windowOpacity": _mapWindowOpacityAsPercentage = Math.Clamp(Flt("value", 20), 0, 100); break;
                    case "allRadiusModifier": _allRadiusModifier = Math.Clamp(Flt("value", 1), 0.4f, 3f); break;
                    case "mobIconRadiusModifier": _mobIconRadiusModifier = Math.Clamp(Flt("value", 2), 0.5f, 4f); break;
                    case "spawnPointRadiusModifier": _spawnPointRadiusModifier = Math.Clamp(Flt("value", 1), 0.4f, 3f); break;
                    case "detectionCircleModifier": _detectionCircleModifier = Math.Clamp(Flt("value", 1), 0.3f, 3f); break;
                    case "ttsA": _ttsAEnabled = Bool("value"); break;
                    case "ttsB": _ttsBEnabled = Bool("value"); break;
                    case "ttsS": _ttsSEnabled = Bool("value"); break;
                    case "chatA": _chatAEnabled = Bool("value"); break;
                    case "chatB": _chatBEnabled = Bool("value"); break;
                    case "chatS": _chatSEnabled = Bool("value"); break;
                    case "flyA": _flyTxtAEnabled = Bool("value"); break;
                    case "flyB": _flyTxtBEnabled = Bool("value"); break;
                    case "flyS": _flyTxtSEnabled = Bool("value"); break;
                    case "pointA": _pointToARank = Bool("value"); break;
                    case "pointB": _pointToBRank = Bool("value"); break;
                    case "pointS": _pointToSRank = Bool("value"); break;
                    case "pointerScale": _diamondModifier = Math.Clamp(Flt("value", 1), 0.5f, 4f); break;
                    case "ttsVolume": _ttsVoiceVolume = Math.Clamp(Int("value", 50), 0, 100); break;
                    case "ttsAMessage": _ttsAMessage = Str("value"); break;
                    case "ttsBMessage": _ttsBMessage = Str("value"); break;
                    case "ttsSMessage": _ttsSMessage = Str("value"); break;
                    case "chatAMessage": _chatAMessage = Str("value"); break;
                    case "chatBMessage": _chatBMessage = Str("value"); break;
                    case "chatSMessage": _chatSMessage = Str("value"); break;
                    case "colour.spawn": if (TryParseHex(Str("value"), _spawnPointColour, out var cs)) _spawnPointColour = cs; break;
                    case "colour.a": if (TryParseHex(Str("value"), _aMobColour, out var ca)) _aMobColour = ca; break;
                    case "colour.b": if (TryParseHex(Str("value"), _bMobColour, out var cb)) _bMobColour = cb; break;
                    case "colour.s": if (TryParseHex(Str("value"), _sMobColour, out var csm)) _sMobColour = csm; break;
                    case "colour.ss": if (TryParseHex(Str("value"), _ssMobColour, out var css)) _ssMobColour = css; break;
                    case "colour.ssMinion": if (TryParseHex(Str("value"), _ssMinionMobColour, out var cmi)) _ssMinionMobColour = cmi; break;
                }
                SaveSettings();
                _configuration.Save();
                return new { ok = true };
        }
        return new { ok = false, error = $"Unknown map action: {action}" };
    }
}
