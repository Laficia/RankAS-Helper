using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Interface.WebView;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;

namespace HuntHelper.WebUI;

/// <summary>
/// Serves HuntHelper static icons, Lumina icons, and FFXIV map textures via
/// <see cref="IWebWindow.RegisterResourceHandler"/> without staging temporary files on disk.
/// </summary>
internal sealed class WebUiResourceHandler
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    private readonly ITextureProvider textureProvider;
    private readonly IDataManager dataManager;
    private readonly HuntManager huntManager;
    private readonly MapDataManager mapDataManager;
    private readonly ConcurrentDictionary<string, byte[]> iconCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte[]> mapCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte[]> staticCache = new(StringComparer.OrdinalIgnoreCase);

    public WebUiResourceHandler(
        ITextureProvider textureProvider,
        IDataManager dataManager,
        HuntManager huntManager,
        MapDataManager mapDataManager)
    {
        this.textureProvider = textureProvider;
        this.dataManager = dataManager;
        this.huntManager = huntManager;
        this.mapDataManager = mapDataManager;
    }

    public ValueTask<WebResourceResponse?> HandleIconAsync(WebResourceRequest request, CancellationToken ct)
    {
        var segment = request.Path.Trim('/');
        if (!uint.TryParse(segment, out var iconId) || iconId == 0)
            return ValueTask.FromResult<WebResourceResponse?>(null);

        ParseIconQuery(request.Query, out var isHq, out var hiRes);
        var key = $"{iconId}_{(isHq ? 1 : 0)}_{(hiRes ? 1 : 0)}";
        if (this.iconCache.TryGetValue(key, out var cached))
            return ValueTask.FromResult<WebResourceResponse?>(Png(cached));

        var lookup = new GameIconLookup(iconId, isHq, hiRes);
        if (!this.textureProvider.TryGetIconPath(lookup, out var texPath) || string.IsNullOrEmpty(texPath))
            return ValueTask.FromResult<WebResourceResponse?>(null);

        var texFile = this.dataManager.GetFile<TexFile>(texPath);
        if (texFile is null || texFile.Header.Width == 0 || texFile.Header.Height == 0)
            return ValueTask.FromResult<WebResourceResponse?>(null);

        var png = EncodeBgraToPng(texFile.ImageData, texFile.Header.Width, texFile.Header.Height);
        if (png.Length == 0)
            return ValueTask.FromResult<WebResourceResponse?>(null);

        this.iconCache.TryAdd(key, png);
        return ValueTask.FromResult<WebResourceResponse?>(Png(png));
    }

    public ValueTask<WebResourceResponse?> HandleMapAsync(WebResourceRequest request, CancellationToken ct)
    {
        var segment = request.Path.Trim('/');
        if (!uint.TryParse(segment, out var territoryId) || territoryId == 0)
            return ValueTask.FromResult<WebResourceResponse?>(null);

        var key = territoryId.ToString();
        if (this.mapCache.TryGetValue(key, out var cached))
            return ValueTask.FromResult<WebResourceResponse?>(Png(cached));

        // 1) Try local HuntHelper map image PNG if already downloaded.
        var mapInfo = this.mapDataManager.FindMap(territoryId);
        if (mapInfo != null && !string.IsNullOrWhiteSpace(mapInfo.MapName))
        {
            var localCandidates = new[]
            {
                Path.Combine(Plugin.PluginDir, "Images", "Maps", $"{mapInfo.MapName}.png"),
                Path.Combine(Plugin.PluginDir, "Images", $"{mapInfo.MapName}.png"),
            };
            foreach (var candidate in localCandidates)
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var bytes = File.ReadAllBytes(candidate);
                    if (bytes.Length > 0)
                    {
                        this.mapCache.TryAdd(key, bytes);
                        return ValueTask.FromResult<WebResourceResponse?>(Png(bytes));
                    }
                }
                catch { }
            }
        }

        // 2) Fallback: decode Lumina map texture directly (zero disk cache, works for every CN zone).
        try
        {
            var territory = this.dataManager.GetExcelSheet<TerritoryType>()?.GetRowOrDefault(territoryId);
            var mapRow = territory?.Map.ValueNullable;
            if (mapRow is not null)
            {
                var rawId = mapRow.Value.Id.ExtractText();
                if (!string.IsNullOrWhiteSpace(rawId))
                {
                    var parts = rawId.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2)
                    {
                        var folder = parts[0];
                        var index = parts[1];
                        var texPaths = new[]
                        {
                            $"ui/map/{folder}/{index}/{folder}{index}_m.tex",
                            $"ui/map/{folder}/{index}/{folder}{index}m_m.tex",
                        };
                        foreach (var texPath in texPaths)
                        {
                            var tex = this.dataManager.GetFile<TexFile>(texPath);
                            if (tex is null || tex.Header.Width == 0 || tex.Header.Height == 0) continue;
                            var png = EncodeBgraToPng(tex.ImageData, tex.Header.Width, tex.Header.Height);
                            if (png.Length == 0) continue;
                            this.mapCache.TryAdd(key, png);
                            return ValueTask.FromResult<WebResourceResponse?>(Png(png));
                        }
                    }
                }
            }
        }
        catch { }

        return ValueTask.FromResult<WebResourceResponse?>(null);
    }

    public ValueTask<WebResourceResponse?> HandleStaticAsync(WebResourceRequest request, CancellationToken ct)
    {
        var name = request.Path.Trim('/').ToLowerInvariant();
        var resourceName = name switch
        {
            "sonar.png" => "HuntHelper.Data.Icons.Sonar.png",
            "nest.png" => "HuntHelper.Data.Icons.Nest.png",
            _ => null,
        };
        if (resourceName is null)
            return ValueTask.FromResult<WebResourceResponse?>(null);

        if (this.staticCache.TryGetValue(resourceName, out var cached))
            return ValueTask.FromResult<WebResourceResponse?>(Png(cached));

        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null)
            return ValueTask.FromResult<WebResourceResponse?>(null);

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var bytes = ms.ToArray();
        this.staticCache.TryAdd(resourceName, bytes);
        return ValueTask.FromResult<WebResourceResponse?>(Png(bytes));
    }

    private static WebResourceResponse Png(byte[] bytes) =>
        new(bytes, "image/png", 200, "public, max-age=86400");

    private static void ParseIconQuery(string query, out bool isHq, out bool hiRes)
    {
        isHq = false;
        hiRes = false;
        if (string.IsNullOrEmpty(query)) return;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("hq=1", StringComparison.OrdinalIgnoreCase) || part.Equals("hq=true", StringComparison.OrdinalIgnoreCase))
                isHq = true;
            else if (part.Equals("hr=1", StringComparison.OrdinalIgnoreCase) || part.Equals("hr=true", StringComparison.OrdinalIgnoreCase))
                hiRes = true;
        }
    }

    private static byte[] EncodeBgraToPng(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return [];

        using var ms = new MemoryStream(Math.Min(width * height, 512 * 1024));
        ms.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(ms, "IHDR"u8, ihdr);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var stride = width * 4;
            var row = new byte[stride + 1];
            row[0] = 0;
            for (var y = 0; y < height; y++)
            {
                var srcRow = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var s = srcRow + (x * 4);
                    var d = 1 + (x * 4);
                    row[d] = bgra[s + 2];
                    row[d + 1] = bgra[s + 1];
                    row[d + 2] = bgra[s];
                    row[d + 3] = bgra[s + 3];
                }
                zlib.Write(row);
            }
        }

        WriteChunk(ms, "IDAT"u8, compressed.ToArray());
        WriteChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream dst, ReadOnlySpan<byte> type4, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        dst.Write(lenBuf);
        dst.Write(type4);
        if (!data.IsEmpty) dst.Write(data);

        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type4);
        crc = UpdateCrc(crc, data);
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, crc ^ 0xFFFFFFFFu);
        dst.Write(lenBuf);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
