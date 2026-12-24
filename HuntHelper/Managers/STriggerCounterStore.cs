using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HuntHelper.Utilities;

namespace HuntHelper.Managers;

public readonly record struct STriggerScope(string World, uint TerritoryId, uint Instance)
{
    public bool Valid => !string.IsNullOrWhiteSpace(World) && TerritoryId != 0 && Instance <= 9;
}

public sealed class STriggerCounterStore
{
    private sealed record Archive(STriggerScope Scope, DateTimeOffset Updated, Dictionary<string, int> Counts);

    public static readonly TimeSpan Expiry = TimeSpan.FromMinutes(45);
    private readonly Dictionary<STriggerScope, Archive> _archives = new();
    private readonly string _file;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string>? _warn;
    private DateTimeOffset _nextSweep;
    private DateTimeOffset _nextSave;
    private bool _dirty;

    public STriggerCounterStore(string directory, Action<string>? warn = null, Func<DateTimeOffset>? clock = null)
    {
        _file = Path.Combine(directory, "s_trigger_counts.json");
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _warn = warn;
        try
        {
            if (!File.Exists(_file)) return;
            var current = _now();
            var loaded = JsonSerializer.Deserialize<Archive?[]>(File.ReadAllText(_file)) ?? [];
            foreach (var row in loaded)
            {
                if (row == null || !row.Scope.Valid || row.Counts == null ||
                    row.Updated > current || current - row.Updated >= Expiry)
                {
                    _dirty = true;
                    continue;
                }
                var filtered = row.Counts
                    .Where(kv => kv.Value > 0 && STriggerCatalog.RulesByKey.TryGetValue(kv.Key, out var rule) && rule.TerritoryId == row.Scope.TerritoryId)
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                if (filtered.Count > 0)
                    _archives[row.Scope] = row with { Counts = filtered };
                if (filtered.Count != row.Counts.Count)
                    _dirty = true;
            }
        }
        catch (Exception ex)
        {
            _warn?.Invoke("读取触发计数缓存失败：" + ex.Message);
        }
    }

    public int Get(STriggerScope scope, string key) =>
        _archives.TryGetValue(scope, out var archive) && _now() - archive.Updated < Expiry
            ? archive.Counts.GetValueOrDefault(key)
            : 0;

    public bool Adjust(STriggerScope scope, string key, int delta)
    {
        if (delta == 0 || !scope.Valid) return false;
        if (!STriggerCatalog.RulesByKey.TryGetValue(key, out var rule) || rule.TerritoryId != scope.TerritoryId) return false;

        var current = _now();
        if (!_archives.TryGetValue(scope, out var archive) || current - archive.Updated >= Expiry)
            archive = new(scope, current, new(StringComparer.Ordinal));

        var prev = archive.Counts.GetValueOrDefault(key);
        var next = (int)Math.Clamp((long)prev + delta, 0, int.MaxValue);
        if (prev == next) return false;

        if (next == 0) archive.Counts.Remove(key);
        else archive.Counts[key] = next;

        if (archive.Counts.Count == 0) _archives.Remove(scope);
        else _archives[scope] = archive with { Updated = current };

        MarkDirty(current);
        return true;
    }

    public bool ResetKey(STriggerScope scope, string key)
    {
        if (!_archives.TryGetValue(scope, out var archive)) return false;
        if (!archive.Counts.Remove(key)) return false;
        if (archive.Counts.Count == 0) _archives.Remove(scope);
        else _archives[scope] = archive with { Updated = _now() };
        MarkDirty(_now());
        return true;
    }

    public bool ResetZone(STriggerScope scope)
    {
        if (!_archives.Remove(scope)) return false;
        MarkDirty(_now());
        return true;
    }

    public bool ResetTerritoryWorld(string worldName, uint territoryId)
    {
        if (string.IsNullOrWhiteSpace(worldName) || territoryId == 0) return false;
        var keys = _archives.Keys.Where(s => s.World == worldName && s.TerritoryId == territoryId).ToList();
        if (keys.Count == 0) return false;
        foreach (var k in keys) _archives.Remove(k);
        MarkDirty(_now());
        return true;
    }

    public void Tick()
    {
        var current = _now();
        if (current >= _nextSweep)
        {
            _nextSweep = current.AddMinutes(1);
            var expired = _archives.Values.Where(a => current - a.Updated >= Expiry).Select(a => a.Scope).ToList();
            foreach (var scope in expired)
            {
                _archives.Remove(scope);
                MarkDirty(current);
            }
        }
        if (_dirty && current >= _nextSave) Flush();
    }

    public void Flush()
    {
        if (!_dirty) return;
        try
        {
            var dir = Path.GetDirectoryName(_file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_archives.Values));
            File.Move(tmp, _file, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex)
        {
            _nextSave = _now().AddMinutes(1);
            _warn?.Invoke("保存触发计数缓存失败：" + ex.Message);
        }
    }

    private void MarkDirty(DateTimeOffset current)
    {
        if (!_dirty) _nextSave = current.AddSeconds(5);
        _dirty = true;
    }
}
