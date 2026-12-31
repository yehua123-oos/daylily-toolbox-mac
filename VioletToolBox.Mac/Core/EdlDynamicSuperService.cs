using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AFlashTool.Modular.Super;
using AFlashTool.Modular.Super.LpMake;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 上游 MainWindow.EdlDynamicSuper.cs「super 免合并写入」的 macOS 移植。
/// 复用上游 DynamicSuperPlanner / SuperDefParser / LpMake 构建元数据与 extent 布局，
/// 再经 bkerler/edl 的 ws（按扇区写）逐段直写，无需先合并出完整 super.img。
/// </summary>
public sealed class EdlDynamicSuperService
{
    private readonly Action<string> _log;
    public EdlDynamicSuperService(Action<string> log) => _log = log;

    public static string? FindDefinition(string programDirectory)
        => DynamicSuperPlanner.FindDefinition(programDirectory);

    public static DynamicSuperPlan Analyze(string programDirectory)
    {
        var definition = DynamicSuperPlanner.FindDefinition(programDirectory)
                         ?? throw new FileNotFoundException("未找到 META/super_def*.json，无法执行 super 免合并写入");
        var plan = DynamicSuperPlanner.Create(programDirectory, definition);
        return plan;
    }

    public static List<string> Describe(DynamicSuperPlan plan)
    {
        var lines = new List<string>
        {
            $"定义文件：{plan.DefinitionPath}",
            $"块设备容量：{plan.BlockDeviceSize:N0} B（{plan.BlockDeviceSize / 1024 / 1024} MB）",
            $"metadata：slots={plan.Metadata.Geometry.MetadataSlotCount}, version={plan.Metadata.Header.MajorVersion}.{plan.Metadata.Header.MinorVersion}, flags=0x{plan.Metadata.Header.Flags:X}, size={plan.MetadataImage.LongLength:N0} B",
            $"动态分区：{plan.Images.Count} 个，预计写入 {plan.TotalWriteBytes:N0} B"
        };
        foreach (var img in plan.Images)
            lines.Add($"  · {img.PartitionName,-20} expanded={img.ExpandedSize:N0} B  allocated={img.AllocatedSize:N0} B  sparse={img.IsSparse}  source={(string.IsNullOrEmpty(img.SourcePath) ? "空分区" : Path.GetFileName(img.SourcePath))}");
        return lines;
    }

    /// <summary>按上游 WriteDynamicSuperPlan 流程经 edl ws 写入 metadata 与全部 extent。</summary>
    public async Task FlashAsync(EdlBackendService edl, EdlBackendService.EdlOptions options,
        EdlBackendService.EdlPartition superPartition, DynamicSuperPlan plan,
        CancellationToken ct = default, int chunkSectors = 2048)
    {
        if (superPartition.SectorSize <= 0) throw new InvalidOperationException("super 分区扇区大小无效");
        int sectorSize = superPartition.SectorSize;
        long superStartSector = superPartition.OffsetBytes / sectorSize;
        long physicalBytes = checked(superPartition.LengthBytes);
        if (plan.BlockDeviceSize > (ulong)physicalBytes)
            throw new InvalidOperationException($"super_def 定义容量大于设备物理分区：{plan.BlockDeviceSize} > {physicalBytes}");
        if (plan.MetadataImage.LongLength % sectorSize != 0)
            throw new InvalidOperationException("metadata 镜像未按 Firehose 扇区对齐");

        var tempDir = Path.Combine(Path.GetTempPath(), "Violet_DynamicSuper", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            _log($"动态 Super 直写开始：LUN{superPartition.Lun} 起始扇区 {superStartSector}，扇区大小 {sectorSize}");
            long metadataSectors = plan.MetadataImage.LongLength / sectorSize;
            var metaFile = Path.Combine(tempDir, "metadata.bin");
            await File.WriteAllBytesAsync(metaFile, plan.MetadataImage, ct);
            var r = await edl.WriteSectorsAsync(superStartSector, metaFile, options, ct);
            if (r.ExitCode != 0) throw new IOException($"写入 super metadata 失败：{r.Output}");
            _log($"metadata 已写入（{metadataSectors} 扇区）");

            long totalWritten = 0;
            foreach (var image in plan.Images)
            {
                ct.ThrowIfCancellationRequested();
                var lp = plan.Metadata.Partitions.First(p => p.Name.Equals(image.PartitionName, StringComparison.Ordinal));
                long sourceRemaining = image.ExpandedSize;
                _log($"写入动态分区 {image.PartitionName}（{image.ExpandedSize:N0} B）...");
                using var source = DynamicSuperPlanner.OpenExpandedImage(image);
                for (uint i = 0; i < lp.NumExtents; i++)
                {
                    var extent = plan.Metadata.Extents[(int)(lp.FirstExtentIndex + i)];
                    if (extent.TargetType != LpMakeConstants.LP_TARGET_TYPE_LINEAR) continue;
                    if (extent.TargetSource != 0)
                        throw new NotSupportedException($"{image.PartitionName} 使用了不支持的块设备 TargetSource={extent.TargetSource}");

                    long extentOffsetBytes = checked((long)extent.TargetData * LpMakeConstants.LP_SECTOR_SIZE);
                    long extentBytes = checked((long)extent.NumSectors * LpMakeConstants.LP_SECTOR_SIZE);
                    if (extentOffsetBytes % sectorSize != 0 || extentBytes % sectorSize != 0)
                        throw new InvalidOperationException($"{image.PartitionName} 的 extent 未按 {sectorSize} 扇区对齐");

                    long physicalStart = checked(superStartSector + extentOffsetBytes / sectorSize);
                    long chunkBytes = Math.Max(sectorSize, chunkSectors * sectorSize);
                    long written = 0;
                    while (written < extentBytes)
                    {
                        ct.ThrowIfCancellationRequested();
                        int take = (int)Math.Min(chunkBytes, extentBytes - written);
                        var buf = new byte[take];
                        if (sourceRemaining > 0)
                        {
                            int srcTake = (int)Math.Min(take, sourceRemaining);
                            int read = 0;
                            while (read < srcTake)
                            {
                                int n = source.Read(buf, read, srcTake - read);
                                if (n == 0) throw new EndOfStreamException($"{image.PartitionName} 镜像数据提前结束");
                                read += n;
                            }
                            sourceRemaining -= srcTake;
                        }
                        var chunkFile = Path.Combine(tempDir, "chunk.bin");
                        await File.WriteAllBytesAsync(chunkFile, buf, ct);
                        var wr = await edl.WriteSectorsAsync(physicalStart + written / sectorSize, chunkFile, options, ct);
                        if (wr.ExitCode != 0) throw new IOException($"{image.PartitionName} 写入失败 @ sector {physicalStart + written / sectorSize}：{wr.Output}");
                        written += take;
                        totalWritten += take;
                        _log($"  {image.PartitionName}：{written}/{extentBytes} B");
                    }
                }
                if (sourceRemaining != 0)
                    throw new EndOfStreamException($"{image.PartitionName} 未能完整写入 super extent（剩余 {sourceRemaining} B）");
            }
            _log($"动态 Super 直写完成，共写入 {totalWritten:N0} B + metadata");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* 忽略 */ }
        }
    }

    /// <summary>将规划结果导出为完整 super.img（便于离线检视或常规 EDL 写入）。</summary>
    public static async Task ExportSuperImageAsync(DynamicSuperPlan plan, string outputPath,
        Action<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await using var outStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None,
            1024 * 1024, FileOptions.Asynchronous);
        outStream.SetLength((long)plan.BlockDeviceSize);

        outStream.Position = 0;
        await outStream.WriteAsync(plan.MetadataImage, ct);
        progress?.Invoke($"metadata 已写入（{plan.MetadataImage.LongLength:N0} B）");

        foreach (var image in plan.Images)
        {
            ct.ThrowIfCancellationRequested();
            var lp = plan.Metadata.Partitions.First(p => p.Name.Equals(image.PartitionName, StringComparison.Ordinal));
            long sourceRemaining = image.ExpandedSize;
            using var source = DynamicSuperPlanner.OpenExpandedImage(image);
            var buf = new byte[1024 * 1024];
            for (uint i = 0; i < lp.NumExtents; i++)
            {
                var extent = plan.Metadata.Extents[(int)(lp.FirstExtentIndex + i)];
                if (extent.TargetType != LpMakeConstants.LP_TARGET_TYPE_LINEAR || extent.TargetSource != 0) continue;
                long offset = checked((long)extent.TargetData * LpMakeConstants.LP_SECTOR_SIZE);
                long length = checked((long)extent.NumSectors * LpMakeConstants.LP_SECTOR_SIZE);
                outStream.Position = offset;
                long written = 0;
                while (written < length)
                {
                    int take = (int)Math.Min(buf.Length, length - written);
                    int src = (int)Math.Min(take, sourceRemaining);
                    Array.Clear(buf, 0, take);
                    if (src > 0)
                    {
                        int read = 0;
                        while (read < src)
                        {
                            int n = source.Read(buf, read, src - read);
                            if (n == 0) throw new EndOfStreamException($"{image.PartitionName} 镜像提前结束");
                            read += n;
                        }
                        sourceRemaining -= src;
                    }
                    await outStream.WriteAsync(buf.AsMemory(0, take), ct);
                    written += take;
                }
            }
            progress?.Invoke($"已写入 {image.PartitionName}");
        }
        await outStream.FlushAsync(ct);
    }

    public static string SelfTest()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Violet_DynSuper_Selftest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, "META"));
        try
        {
            // 构造最小的 super_def 与一个 1MB 动态分区镜像，验证规划与 metadata 生成链路
            var def = """
            {
              "super_meta": { "path": "../IMAGES/super_meta.raw", "size": 1048576 },
              "block_devices": [{ "name": "super", "size": 8388608, "block_size": 4096, "alignment": 1048576 }],
              "groups": [{ "name": "qti_dynamic_partitions", "maximum_size": 7340032 }],
              "partitions": [{ "name": "system_a", "group_name": "qti_dynamic_partitions", "is_dynamic": true, "size": 1048576, "path": "system_a.img" }]
            }
            """;
            File.WriteAllText(Path.Combine(tempDir, "META", "super_def.json"), def);
            File.WriteAllBytes(Path.Combine(tempDir, "system_a.img"), new byte[1048576]);
            var found = FindDefinition(tempDir);
            if (found is null) throw new InvalidOperationException("未检测到 super_def.json");
            var plan = Analyze(tempDir);
            if (plan.Images.Count != 1 || plan.Images[0].PartitionName != "system_a" ||
                plan.MetadataImage.Length <= 0 || plan.Metadata.Partitions.Count != 1)
                throw new InvalidOperationException("动态 Super 规划自测失败");
            var lines = Describe(plan);
            if (lines.Count < 5) throw new InvalidOperationException("动态 Super 描述自测失败");
            return $"动态 Super 自测通过：super_def 解析/LP metadata 生成/extent 规划（{plan.Metadata.Partitions.Count} 分区）";
        }
        finally { try { Directory.Delete(tempDir, true); } catch { /* 忽略 */ } }
    }
}
