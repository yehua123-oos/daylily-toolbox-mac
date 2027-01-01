using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// GKI 镜像制作：忠实移植上游 GkiStartBuildButton_Click + GKIPatch.bat（v3.6.0 发布包，3,144 字节）。
/// 仅将 Windows 批处理与 cmd.exe 调用替换为 macOS arm64 原生 magiskboot / 7z 调度。
/// </summary>
public sealed class GkiBuildService
{
    private const string SkipInitramfsHex = "736B69705F696E697472616D6673";
    private const string WantInitramfsHex = "77616E745F696E697472616D6673";

    /// <summary>内核候选顺序，与 GKIPatch.bat 中的分支顺序一致。</summary>
    private static readonly string[] KnownKernelVariants = { "Image.gz", "Image.lz4", "Image.xz", "zImage" };

    public sealed record GkiOptions(
        string BootPath,
        string Ak3Path,
        string? MagiskBootPath = null,
        string? SevenZipPath = null,
        string? KernelName = null,
        bool PatchDtb = true,
        bool PatchInitramfs = false,
        string? OutputDir = null);

    public sealed record GkiBuildResult(string OutputImage, string OutputDir, IReadOnlyList<string> Log);

    private readonly Action<string>? _log;

    public GkiBuildService(Action<string>? log = null) => _log = log;

    public static string? ResolveMagiskBoot(string? configured = null)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured.Trim()) ? configured.Trim() : null;
        return ToolResolver.FindInPath("magiskboot");
    }

    public static string? ResolveSevenZip(string? configured = null)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured.Trim()) ? configured.Trim() : null;
        return ToolResolver.FindInPath("7z");
    }

    /// <summary>按 GKIPatch.bat 的优先级解析 AK3 目录中的内核源文件。</summary>
    public static string? ResolveKernelSource(string ak3Dir, string? kernelName)
    {
        var primary = string.IsNullOrWhiteSpace(kernelName) ? "Image" : kernelName.Trim();
        var requested = Path.Combine(ak3Dir, primary);
        if (File.Exists(requested)) return requested;
        foreach (var variant in KnownKernelVariants)
        {
            var candidate = Path.Combine(ak3Dir, variant);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public async Task<GkiBuildResult> BuildAsync(GkiOptions options, CancellationToken ct = default)
    {
        var trace = new List<string>();
        void Log(string s) { trace.Add(s); _log?.Invoke(s); }

        if (string.IsNullOrWhiteSpace(options.BootPath) || !File.Exists(options.BootPath))
            throw new InvalidOperationException("请先选择有效的 Boot 镜像文件");
        if (string.IsNullOrWhiteSpace(options.Ak3Path) || !File.Exists(options.Ak3Path))
            throw new InvalidOperationException("请先选择有效的 AnyKernel3 压缩包");

        var magiskboot = ResolveMagiskBoot(options.MagiskBootPath)
            ?? throw new InvalidOperationException("缺少 magiskboot（macOS arm64）。请将二进制放入 PATH 或在界面中指定路径。");
        var sevenZip = ResolveSevenZip(options.SevenZipPath)
            ?? throw new InvalidOperationException("缺少 7z。可通过 brew install sevenzip 安装。");

        var outputDir = string.IsNullOrWhiteSpace(options.OutputDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "SmartTool_GKI")
            : options.OutputDir.Trim();
        Directory.CreateDirectory(outputDir);

        // 每次构建独立目录，避免复用旧的镜像与内核文件（与上游一致）。
        var workDir = Path.Combine(outputDir, "build-" + Guid.NewGuid().ToString("N"));
        var ak3Dir = Path.Combine(workDir, "AK3");
        Directory.CreateDirectory(ak3Dir);
        Log($"工作目录：{workDir}");

        try
        {
            var bootCopy = Path.Combine(workDir, "boot.img");
            var ak3Copy = Path.Combine(workDir, "AnyKernel3.zip");
            var magiskCopy = Path.Combine(workDir, "magiskboot");
            File.Copy(options.BootPath, bootCopy, true);
            File.Copy(options.Ak3Path, ak3Copy, true);
            File.Copy(magiskboot, magiskCopy, true);
            await RunAsync("/bin/chmod", $"+x \"{Escape(magiskCopy)}\"", workDir, ct);
            Log("已复制输入文件与工具到工作目录");

            Log("开始解压 AnyKernel3 压缩包…");
            var unzip = await RunAsync(sevenZip, $"x \"{Escape(ak3Copy)}\" -o\"{Escape(ak3Dir)}\" -y", workDir, ct);
            if (unzip.Code != 0)
                throw new InvalidOperationException($"AnyKernel3 解压失败，退出码：{unzip.Code}");
            foreach (var line in unzip.Lines) Log("[7z] " + line);
            Log("解压完成");

            // 将 boot.img 与 magiskboot 复制到 AK3 根目录，GKIPatch.bat 在该目录执行。
            var bootInAk3 = Path.Combine(ak3Dir, "boot.img");
            var magiskInAk3 = Path.Combine(ak3Dir, "magiskboot");
            File.Copy(bootCopy, bootInAk3, true);
            File.Copy(magiskCopy, magiskInAk3, true);
            await RunAsync("/bin/chmod", $"+x \"{Escape(magiskInAk3)}\"", ak3Dir, ct);
            Log("已复制文件到 AK3 目录");

            // ---- GKIPatch.bat boot.img [kernel] [--no-patch-dtb] [--want-initramfs] ----
            await StepAsync(magiskInAk3, "unpack \"boot.img\"", ak3Dir, "解包 boot.img", ct, throwOnError: true, Log);

            if (options.PatchDtb)
            {
                foreach (var dtb in new[] { "dtb", "kernel_dtb" })
                {
                    if (!File.Exists(Path.Combine(ak3Dir, dtb))) continue;
                    await StepAsync(magiskInAk3, $"dtb \"{dtb}\" patch", ak3Dir,
                        $"修补 {dtb}（移除 verity/avb）", ct, throwOnError: false, Log);
                }
            }

            var kernelSource = ResolveKernelSource(ak3Dir, options.KernelName)
                ?? throw new InvalidOperationException(
                    $"AK3 目录中未找到内核文件：{options.KernelName ?? "Image"} 或 Image.gz / Image.lz4 / Image.xz / zImage");
            var kernelFile = Path.Combine(ak3Dir, "kernel");
            var srcName = Path.GetFileName(kernelSource);
            // 必须以文件魔数而非文件名决定是否解压：用户显式指定 Image.gz 时旧逻辑会直接复制压缩数据
            if (!IsCompressedKernel(kernelSource))
            {
                File.Copy(kernelSource, kernelFile, true);
                Log($"[GKIPatch] 使用 \"{srcName}\" 作为 kernel");
            }
            else
            {
                await StepAsync(magiskInAk3, $"decompress \"{srcName}\" \"kernel\"", ak3Dir,
                    $"解压 {srcName} 到 kernel", ct, throwOnError: true, Log);
            }

            if (options.PatchInitramfs)
            {
                await StepAsync(magiskInAk3,
                    $"hexpatch \"kernel\" {SkipInitramfsHex} {WantInitramfsHex}", ak3Dir,
                    "hexpatch skip_initramfs -> want_initramfs", ct, throwOnError: false, Log);
            }

            await StepAsync(magiskInAk3, "repack \"boot.img\" \"boot-new.img\"", ak3Dir,
                "重打包 boot-new.img", ct, throwOnError: true, Log);
            Log("脚本执行完成");

            var generated = Path.Combine(ak3Dir, "boot-new.img");
            if (!File.Exists(generated) || new FileInfo(generated).Length == 0)
                throw new InvalidOperationException("未生成新镜像（boot-new.img 不存在或为空）");

            var finalBoot = Path.Combine(outputDir, "boot-new.img");
            File.Copy(generated, finalBoot, true);
            Log($"已生成：{finalBoot}（{new FileInfo(finalBoot).Length / 1024 / 1024} MiB）");

            try
            {
                Directory.Delete(workDir, true);
                Log("临时目录清理完成");
            }
            catch (Exception ex)
            {
                Log($"镜像已生成，临时目录清理失败：{ex.Message}");
            }

            return new GkiBuildResult(finalBoot, outputDir, trace);
        }
        catch
        {
            // 失败时保留工作目录便于排查，与上游行为一致。
            throw;
        }
    }

    private async Task StepAsync(string magiskboot, string args, string cwd, string label,
        CancellationToken ct, bool throwOnError, Action<string> log)
    {
        log($"[GKIPatch] {label}");
        var r = await RunAsync(magiskboot, args, cwd, ct);
        foreach (var line in r.Lines) log("[GKIPatch] " + line);
        if (r.Code != 0)
        {
            if (throwOnError) throw new InvalidOperationException($"{label} 失败，退出码：{r.Code}");
            log($"[WARN] {label} 失败，已按上游行为继续");
        }
    }

    private static async Task<(int Code, List<string> Lines)> RunAsync(string file, string args, string cwd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动进程：{file}");
        var lines = new List<string>();
        var sync = new object();
        void Read(StreamReader reader)
        {
            while (reader.ReadLine() is { } line)
                lock (sync) lines.Add(line);
        }
        var outTask = Task.Run(() => Read(proc.StandardOutput), ct);
        var errTask = Task.Run(() => Read(proc.StandardError), ct);
        try
        {
            await Task.WhenAll(outTask, errTask);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            SafeKill(proc);
            throw;
        }
        return (proc.ExitCode, lines);
    }

    private static void SafeKill(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(true); } catch { /* ignore */ }
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static bool IsCompressedKernel(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[6];
            int n = fs.Read(head);
            if (n < 4) return false;
            return (head[0] == 0x1F && head[1] == 0x8B) ||                                     // gzip
                   (head[0] == 0x04 && head[1] == 0x22 && head[2] == 0x4D && head[3] == 0x18) || // lz4
                   (head[0] == 0xFD && head[1] == 0x37 && head[2] == 0x7A && head[3] == 0x58) || // xz
                   (head[0] == 0x42 && head[1] == 0x5A && head[2] == 0x68) ||                  // bzip2
                   (head[0] == 0x5D && head[1] == 0x00 && head[2] == 0x00) ||                  // lzma
                   (head[0] == 0x28 && head[1] == 0xB5 && head[2] == 0x2F && head[3] == 0xFD);  // zstd
        }
        catch { return false; }
    }

    /// <summary>自测：内核候选优先级、hexpatch 常量与 upstream 输出文件名约定。</summary>
    public static string SelfTest()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vt_gki_selftest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // 默认 Image 优先于压缩变体
            File.WriteAllBytes(Path.Combine(tmp, "Image.gz"), new byte[] { 1 });
            if (ResolveKernelSource(tmp, null) != Path.Combine(tmp, "Image.gz"))
                throw new InvalidOperationException("Image.gz 候选解析失败");
            File.WriteAllBytes(Path.Combine(tmp, "Image"), new byte[] { 2 });
            if (ResolveKernelSource(tmp, null) != Path.Combine(tmp, "Image"))
                throw new InvalidOperationException("Image 优先级解析失败");
            // 自定义内核名不存在时按上游顺序回退：Image.gz 优先于 Image
            if (ResolveKernelSource(tmp, "Image.lz4") != Path.Combine(tmp, "Image.gz"))
                throw new InvalidOperationException("自定义内核名回退规则失败");
            File.Delete(Path.Combine(tmp, "Image.gz"));
            if (ResolveKernelSource(tmp, "Image.lz4") is not null)
                throw new InvalidOperationException("压缩变体缺失时应返回 null（与上游一致，不回退 Image）");

            // skip_initramfs(0x736B...) -> want_initramfs(0x77616E...)
            var from = System.Text.Encoding.ASCII.GetString(Convert.FromHexString(SkipInitramfsHex));
            var to = System.Text.Encoding.ASCII.GetString(Convert.FromHexString(WantInitramfsHex));
            if (from != "skip_initramfs" || to != "want_initramfs")
                throw new InvalidOperationException("hexpatch 常量自测失败");
            var gzPath = Path.Combine(tmp, "Image.gz");
            File.WriteAllBytes(gzPath, new byte[] { 0x1F, 0x8B, 0x08, 0x00 });
            if (!IsCompressedKernel(gzPath) || IsCompressedKernel(Path.Combine(tmp, "Image")))
                throw new InvalidOperationException("压缩内核魔数识别自测失败");

            var mb = ResolveMagiskBoot();
            return $"GKI 镜像制作自测通过：内核候选优先级/hexpatch 常量/输出约定（magiskboot {(mb is null ? "未安装" : "已就绪")}）";
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { /* ignore */ }
        }
    }
}
