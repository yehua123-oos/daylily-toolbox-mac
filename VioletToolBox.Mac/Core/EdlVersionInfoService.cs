using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Yu.Modular.Qualcomm.Firehose.Parsers;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 上游 MainWindow.EdlFlash.cs「读取设备版本信息」的 macOS 移植。
/// 复用 EdlVersionInfo（ErofsReader / Ext4Reader / LpMetadataParser / Lz4Decompressor / EdlBuildPropReader），
/// 通过 bkerler/edl 的 rs 按需读取扇区，或直接从本地 dump 的 super / 物理分区镜像解析 build.prop。
/// </summary>
public sealed class EdlVersionInfoService
{
    private static readonly string[] PriorityPartitions =
    {
        "my_manifest", "odm", "my_product", "vendor", "product", "system_ext", "system"
    };

    private readonly Action<string> _log;
    public EdlVersionInfoService(Action<string> log) => _log = log;

    /// <summary>本地文件 IByteReader，按扇区粒度读取，避免大 super 镜像一次性载入内存。</summary>
    private sealed class FileByteReader : IByteReader, IDisposable
    {
        private readonly FileStream _stream;
        private readonly int _sectorSize;
        private readonly Dictionary<long, byte[]> _cache = new();

        public FileByteReader(string path, int sectorSize = 512)
        {
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess);
            _sectorSize = sectorSize;
        }

        public byte[]? ReadBytes(long offset, int length)
        {
            if (offset < 0 || length < 0) return null;
            if (length == 0) return Array.Empty<byte>();
            long first = offset / _sectorSize;
            long last = (offset + length - 1) / _sectorSize;
            for (long s = first; s <= last; s++)
            {
                if (_cache.ContainsKey(s)) continue;
                _stream.Position = s * _sectorSize;
                var buf = new byte[_sectorSize];
                int read = _stream.Read(buf, 0, _sectorSize);
                if (read < _sectorSize) return null;
                _cache[s] = buf;
            }
            var result = new byte[length];
            long cur = offset;
            for (int i = 0; i < length;)
            {
                long s = cur / _sectorSize;
                int off = (int)(cur % _sectorSize);
                int n = Math.Min(length - i, _sectorSize - off);
                Buffer.BlockCopy(_cache[s], off, result, i, n);
                cur += n;
                i += n;
            }
            return result;
        }

        public void Dispose() => _stream.Dispose();
    }

    /// <summary>通过 edl rs 按需扇区读取的 IByteReader；只为解析过的扇区发起请求。</summary>
    private sealed class EdlRemoteByteReader : IByteReader
    {
        private readonly EdlBackendService _edl;
        private readonly EdlBackendService.EdlOptions _options;
        private readonly int _sectorSize;
        private readonly string _tempDir;
        private readonly Dictionary<long, byte[]> _cache = new();
        private readonly CancellationToken _ct;
        private long _requests;

        public EdlRemoteByteReader(EdlBackendService edl, EdlBackendService.EdlOptions options,
            int sectorSize, string tempDir, CancellationToken ct)
        {
            _edl = edl;
            _options = options;
            _sectorSize = sectorSize;
            _tempDir = tempDir;
            _ct = ct;
        }

        public long RequestCount => _requests;

        public byte[]? ReadBytes(long offset, int length)
        {
            if (offset < 0 || length < 0) return null;
            if (length == 0) return Array.Empty<byte>();
            long first = offset / _sectorSize;
            long last = (offset + length - 1) / _sectorSize;
            for (long s = first; s <= last; s++)
            {
                if (_cache.ContainsKey(s)) continue;
                var file = Path.Combine(_tempDir, $"sec_{s}.bin");
                var r = _edl.ReadSectorsAsync(s, 1, file, _options, _ct).GetAwaiter().GetResult();
                if (r.ExitCode != 0 || !File.Exists(file) || new FileInfo(file).Length < _sectorSize)
                    return null;
                _cache[s] = File.ReadAllBytes(file)[.._sectorSize];
                try { File.Delete(file); } catch { /* 忽略临时文件清理失败 */ }
                _requests++;
            }
            var result = new byte[length];
            long cur = offset;
            for (int i = 0; i < length;)
            {
                long s = cur / _sectorSize;
                int off = (int)(cur % _sectorSize);
                int n = Math.Min(length - i, _sectorSize - off);
                Buffer.BlockCopy(_cache[s], off, result, i, n);
                cur += n;
                i += n;
            }
            return result;
        }
    }

    /// <summary>只读解析本地 super 镜像（或仅含 metadata 区域的头部转储）中的 LP 分区表。</summary>
    public static List<LpPartitionInfo> ParseSuperMetadata(string path, int sectorSize = 512)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("super 镜像不存在", path);
        using var reader = new FileByteReader(path, sectorSize);
        return LpMetadataParser.Parse(reader) ?? new List<LpPartitionInfo>();
    }

    /// <summary>从本地 EROFS / EXT4 物理分区镜像（或前若干 MB 的头部转储）解析 build.prop。</summary>
    public static BuildPropResult ReadPhysicalImage(string path, string partitionName = "", Action<string>? status = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("镜像不存在", path);
        using var reader = new FileByteReader(path);
        var result = new BuildPropResult();
        new EdlBuildPropReader().ReadFromPhysical(result,
            string.IsNullOrWhiteSpace(partitionName) ? Path.GetFileNameWithoutExtension(path) : partitionName,
            reader, status);
        return result;
    }

    /// <summary>从本地 super.img（动态分区）或物理分区镜像解析 build.prop。</summary>
    public static BuildPropResult ReadFromLocalImage(string path, Action<string>? status = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("镜像不存在", path);
        using var reader = new FileByteReader(path);
        var parser = new EdlBuildPropReader();
        if (LpMetadataParser.Parse(reader) is { Count: > 0 })
            return parser.ReadFromSuper(reader, status);
        var result = new BuildPropResult();
        parser.ReadFromPhysical(result, Path.GetFileNameWithoutExtension(path), reader, status);
        return result;
    }

    /// <summary>从本地多个物理分区镜像按上游优先级解析 build.prop。</summary>
    public static BuildPropResult ReadFromLocalImages(IEnumerable<string> paths, Action<string>? status = null)
    {
        var result = new BuildPropResult();
        var parser = new EdlBuildPropReader();
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Where(File.Exists))
        {
            var baseName = NormalizeName(Path.GetFileNameWithoutExtension(path));
            if (!byName.ContainsKey(baseName)) byName[baseName] = path;
        }
        foreach (var target in PriorityPartitions.Concat(new[] { "super" }))
        {
            if (!byName.TryGetValue(target, out var path)) continue;
            using var reader = new FileByteReader(path);
            if (target == "super" || LpMetadataParser.Parse(reader) is { Count: > 0 })
            {
                var superResult = parser.ReadFromSuper(reader, status);
                foreach (var kv in superResult.PartitionProps) result.PartitionProps[kv.Key] = kv.Value;
                foreach (var kv in superResult.Properties) result.Properties.TryAdd(kv.Key, kv.Value);
                foreach (var fs in superResult.FileSystems) result.FileSystems.Add(fs);
            }
            else parser.ReadFromPhysical(result, target, reader, status);
        }
        return result;
    }

    /// <summary>在线从 9008 设备读取版本信息：优先 super 动态分区，否则按优先级读物理分区头部。</summary>
    public async Task<(BuildPropResult Result, long SectorRequests)> ReadFromDeviceAsync(
        EdlBackendService edl, EdlBackendService.EdlOptions options,
        List<EdlBackendService.EdlPartition> partitions, CancellationToken ct = default)
    {
        if (partitions.Count == 0) throw new InvalidOperationException("请先读取设备分区表");
        var tempDir = Path.Combine(Path.GetTempPath(), "Violet_EdlVersion", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var super = partitions.FirstOrDefault(p => NormalizeName(p.Name).Equals("super", StringComparison.OrdinalIgnoreCase));
            int sectorSize = partitions.Max(p => p.SectorSize);
            if (sectorSize <= 0) sectorSize = 4096;
            var reader = new EdlRemoteByteReader(edl, options, sectorSize, tempDir, ct);
            var parser = new EdlBuildPropReader();
            BuildPropResult result;
            if (super is not null)
            {
                _log("解析 super 动态分区元数据（按需读取扇区）...");
                result = parser.ReadFromSuper(reader, s => _log(s));
            }
            else
            {
                result = new BuildPropResult();
                foreach (var target in PriorityPartitions)
                {
                    var part = partitions.FirstOrDefault(p => NormalizeName(p.Name).Equals(target, StringComparison.OrdinalIgnoreCase));
                    if (part is null) continue;
                    parser.ReadFromPhysical(result, part.Name, reader, s => _log(s));
                    if (result.Properties.Count > 0) break;
                }
            }
            return (result, reader.RequestCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* 忽略 */ }
        }
    }

    /// <summary>与上游 LogVersionSummaryRow 一致的 11 行字段提取顺序。</summary>
    public static List<(string Label, string Value)> FormatSummary(BuildPropResult result)
    {
        string? brand = result.Get("ro.product.brand", "ro.product.odm.brand", "ro.product.vendor.brand");
        string? marketName = result.Get("ro.vendor.oplus.market.enname", "ro.vendor.oplus.market.name", "ro.config.marketing_name");
        string? model = result.Get("ro.product.model", "ro.product.odm.model", "ro.product.vendor.model");
        string? device = result.Get("ro.product.device", "ro.product.odm.device", "ro.product.vendor.device", "ro.vendor.product.device.oem");
        string? project = result.Get("ro.separate.soft", "ro.vendor.product.oem");
        string? platform = result.Get("ro.board.platform", "ro.product.oplus.cpuinfo");
        string? android = result.Get("ro.build.version.release", "ro.product.build.version.release", "ro.build.version.release_or_codename");
        string? systemVersion = result.Get("ro.build.display.id.show", "ro.build.display.id", "ro.build.version.oplusrom", "ro.build.version.oplusrom.display");
        string? ota = result.Get("ro.build.version.ota", "ro.build.display.ota");
        string? securityPatch = result.Get("ro.build.version.security_patch", "ro.vendor.build.security_patch");
        string? region = result.Get("ro.vendor.oplus.regionmark", "ro.oplus.image.system_ext.area");
        string? buildDate = result.Get("ro.build.date", "ro.product.build.date", "ro.system.build.date", "ro.vendor.build.date");
        string? fingerprint = result.Get("ro.build.fingerprint", "ro.product.build.fingerprint", "ro.system.build.fingerprint", "ro.vendor.build.fingerprint");

        var rows = new List<(string, string)>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) rows.Add((label, value.Trim()));
        }
        Add("设备", Join(" · ", marketName, model));
        Add("品牌", brand);
        Add("代号", Join(" · ", device, Prefix("项目", project)));
        Add("平台", platform);
        Add("Android", Join(" · ", android, result.FileSystems.Count > 0 ? string.Join(" / ", result.FileSystems.OrderBy(x => x)) : null));
        Add("系统版本", systemVersion);
        Add("OTA版本", ota);
        Add("安全补丁", securityPatch);
        Add("地区", region);
        Add("编译日期", buildDate);
        Add("系统指纹", fingerprint);
        return rows;
    }

    private static string NormalizeName(string name)
    {
        if (name.EndsWith("_a", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
            return name[..^2];
        return name;
    }

    private static string? Join(string sep, params string?[] values)
    {
        var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        return list.Count == 0 ? null : string.Join(sep, list);
    }

    private static string? Prefix(string label, string? value)
        => string.IsNullOrWhiteSpace(value) ? null : $"{label}: {value.Trim()}";

    public static string SelfTest()
    {
        var result = new BuildPropResult();
        result.Properties["ro.product.brand"] = "OnePlus";
        result.Properties["ro.product.model"] = "PJD110";
        result.Properties["ro.build.version.release"] = "15";
        result.Properties["ro.build.display.id"] = "ColorOS 15.0.0.700";
        result.Properties["ro.build.fingerprint"] = "OnePlus/PJD110/OP4D7L:15/AP3A.240905.015";
        result.FileSystems.Add("EROFS");
        var rows = FormatSummary(result);
        if (rows.Count != 5 || rows[0].Value != "PJD110" || rows[2].Value != "15 · EROFS" ||
            rows[3].Label != "系统版本" || rows[4].Label != "系统指纹")
            throw new InvalidOperationException("EDL 版本信息字段汇总自测失败");
        return "EDL 版本信息自测通过：BuildPropResult → 上游 11 项字段映射";
    }
}
