using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;
using WpfApp1.Avb;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 脱机修补服务：vbmeta 公钥/签名方案分析、AVB 重签（复用上游 NativeAvbRebuilder）、
/// Magisk boot/init_boot 脱机修补（需 magiskboot，可由 PATH 提供）。
/// </summary>
public sealed class OfflinePatchService
{
    public sealed record VbmetaAnalysis(string MainKeyBits, string MainKeySha256,
        string VbmetaSystemKeySha256, string Scheme, bool OldSchemeAvailable);

    public sealed record AvbSignOptions(
        IReadOnlyDictionary<string, string> PartitionImages,
        string? VbmetaPath,
        string AvbRoot,
        bool ChainedMode,
        bool UseOriginalSalt,
        int KeySelection,
        bool AospNewScheme);

    private const string Vbmeta117PublicKeySha256 = "7728e30f50bfa5cea165f473175a08803f6a8346642b5aa10913e9d9e6defef6";
    private const string Vbmeta229PublicKeySha256 = "7b34b55104c8f0f48ae3763b1b20990aa9f8f5f0dffb838d7e31ef506c819281";

    private readonly Action<string> _log;
    public OfflinePatchService(Action<string> log) => _log = log;

    public VbmetaAnalysis AnalyzeVbmeta(string vbmetaPath)
    {
        var rebuilder = new NativeAvbRebuilder((msg, _) => _log(msg));
        var profile = rebuilder.AnalyzePublicKeys(vbmetaPath);
        string scheme, keyInfo = $"RSA-{profile.MainKey.KeyBits}, SHA-256: {profile.MainKey.Sha256}";
        bool oldOk = false;
        if (string.Equals(profile.MainKey.Sha256, Vbmeta117PublicKeySha256, StringComparison.OrdinalIgnoreCase))
        {
            scheme = "该版本可使用旧方案";
            oldOk = true;
        }
        else if (string.Equals(profile.MainKey.Sha256, Vbmeta229PublicKeySha256, StringComparison.OrdinalIgnoreCase))
            scheme = "请先使用改回 AOSP 签名 + 旧版本 abl";
        else
            scheme = "未知的公钥，无法识别";
        _log($"vbmeta 主公钥：{keyInfo}");
        if (profile.ChainKeys.TryGetValue("vbmeta_system", out var sysKey))
            _log($"vbmeta_system 链式公钥：RSA-{sysKey.KeyBits}, SHA-256: {sysKey.Sha256}");
        _log($"签名方案判定：{scheme}");
        return new VbmetaAnalysis(
            profile.MainKey.KeyBits.ToString(), profile.MainKey.Sha256,
            profile.ChainKeys.TryGetValue("vbmeta_system", out var k) ? k.Sha256 : "",
            scheme, oldOk);
    }

    public void VerifyAvb(string? vbmetaPath, IReadOnlyDictionary<string, string> images)
        => new NativeAvbRebuilder((msg, _) => _log(msg)).Verify(vbmetaPath, images);

    public void RebuildAvb(AvbSignOptions options)
    {
        var rebuilder = new NativeAvbRebuilder((msg, _) => _log(msg));
        if (options.AospNewScheme)
        {
            if (string.IsNullOrEmpty(options.VbmetaPath)) throw new InvalidOperationException("新版本 AOSP 模式需要 vbmeta.img");
            rebuilder.RebuildAospChain(options.PartitionImages, options.VbmetaPath, options.AvbRoot);
        }
        else
        {
            rebuilder.Rebuild(options.PartitionImages, options.VbmetaPath, options.AvbRoot,
                options.UseOriginalSalt, options.ChainedMode, options.KeySelection);
        }
    }

    // ── Magisk 脱机修补（移植自 ExecuteMagiskPatchAsync） ────────────────────

    private static async Task<(int ExitCode, string Output)> RunMagiskbootAsync(string magiskboot, string args, string workDir,
        Dictionary<string, string>? env = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(magiskboot, args)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 magiskboot");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await proc.WaitForExitAsync(ct);
        var o = outTask.Result;
        var e = errTask.Result;
        return (proc.ExitCode, (o + "\n" + e).Trim());
    }

    private static async Task<string> RunMagiskbootCheckedAsync(string magiskboot, string args, string workDir,
        Dictionary<string, string>? env = null, CancellationToken ct = default)
    {
        var (code, output) = await RunMagiskbootAsync(magiskboot, args, workDir, env, ct);
        if (code != 0)
            throw new InvalidOperationException($"magiskboot {args.Split(' ')[0]} 失败（exit={code}）：{output}");
        return output;
    }

    public async Task<string> PatchBootWithMagiskAsync(
        string bootPath, string magiskApkPath, string outputPath,
        bool keepVerity = false, bool keepForceEncrypt = false, bool patchVbmetaFlag = false,
        string arch = "arm64-v8a", CancellationToken ct = default)
    {
        if (!File.Exists(bootPath)) throw new FileNotFoundException("boot/init_boot 镜像不存在", bootPath);
        if (!File.Exists(magiskApkPath)) throw new FileNotFoundException("Magisk APK 不存在", magiskApkPath);
        var magiskboot = ToolResolver.FindInPath("magiskboot")
                         ?? throw new FileNotFoundException("未找到 magiskboot，请安装 macOS 版 magiskboot 并放入 PATH");

        var workDir = Path.Combine(Path.GetTempPath(), "violet_patch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            // 1. 从 Magisk APK 提取 arm64 库；Magisk v28+ 不再自带 assets/stub.apk
            using (var zip = ZipFile.OpenRead(magiskApkPath))
            {
                void ExtractRequired(string entryName, string target)
                {
                    var entry = zip.GetEntry(entryName)
                                ?? throw new InvalidOperationException($"Magisk APK 缺少必要条目：{entryName}");
                    entry.ExtractToFile(target, true);
                    _log($"提取 {entryName}");
                }
                ExtractRequired($"lib/{arch}/libmagiskinit.so", Path.Combine(workDir, "magiskinit"));
                ExtractRequired($"lib/{arch}/libmagisk.so", Path.Combine(workDir, "magisk"));
                ExtractRequired($"lib/{arch}/libinit-ld.so", Path.Combine(workDir, "init-ld"));
                var stub = zip.GetEntry("assets/stub.apk");
                if (stub is not null)
                {
                    stub.ExtractToFile(Path.Combine(workDir, "stub.apk"), true);
                    _log("提取 assets/stub.apk（旧版 Magisk）");
                }
            }
            bool hasStub = File.Exists(Path.Combine(workDir, "stub.apk"));

            // 2. xz 压缩（与 Magisk 官方 boot_patch.sh 一致）
            var toCompress = hasStub
                ? new[] { ("magisk", "magisk.xz"), ("init-ld", "init-ld.xz"), ("stub.apk", "stub.xz") }
                : new[] { ("magisk", "magisk.xz"), ("init-ld", "init-ld.xz") };
            foreach (var (src, dst) in toCompress)
                _log(await RunMagiskbootCheckedAsync(magiskboot, $"compress=xz \"{src}\" \"{dst}\"", workDir, ct: ct));

            // 3. 解包 boot / vendor_boot 镜像（exit 3 表示 vendor boot，与官方脚本一致）
            var unpack = await RunMagiskbootAsync(magiskboot, $"unpack \"{bootPath}\"", workDir, ct: ct);
            if (unpack.ExitCode is not (0 or 3))
                throw new InvalidOperationException($"boot 解包失败（exit={unpack.ExitCode}）：{unpack.Output}");
            _log(unpack.Output);
            var ramdisk = new[] { "ramdisk.cpio", "vendor_ramdisk/init_boot.cpio", "vendor_ramdisk/ramdisk.cpio" }
                .Select(n => Path.Combine(workDir, n)).FirstOrDefault(File.Exists)
                ?? throw new InvalidOperationException("未找到 ramdisk，boot 解包失败");

            // 4. 检查 ramdisk 状态：0=原版，1=已 Magisk 修补，2=不支持
            var status = await RunMagiskbootAsync(magiskboot, $"cpio \"{ramdisk}\" test", workDir, ct: ct);
            if (status.ExitCode == 2)
                throw new InvalidOperationException("boot 镜像已被不支持的程序修补，请先恢复原版镜像");
            if (status.ExitCode is not (0 or 1))
                throw new InvalidOperationException($"ramdisk 状态检测失败（exit={status.ExitCode}）：{status.Output}");
            if (status.ExitCode == 1)
                _log(await RunMagiskbootCheckedAsync(magiskboot,
                    $"cpio \"{ramdisk}\" \"extract .backup/.magisk config.orig\" \"restore\"", workDir, ct: ct));

            var sha1 = Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(bootPath))).ToLowerInvariant();
            var origConfig = Path.Combine(workDir, "config.orig");
            if (File.Exists(origConfig))
            {
                var prev = File.ReadAllLines(origConfig).FirstOrDefault(l => l.StartsWith("SHA1=", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(prev)) sha1 = prev["SHA1=".Length..].Trim();
            }
            File.Copy(ramdisk, Path.Combine(workDir, "ramdisk.cpio.orig"), true);
            File.WriteAllLines(Path.Combine(workDir, "config"), new[]
            {
                $"KEEPVERITY={keepVerity.ToString().ToLowerInvariant()}",
                $"KEEPFORCEENCRYPT={keepForceEncrypt.ToString().ToLowerInvariant()}",
                "RECOVERYMODE=false",
                $"VENDORBOOT={(unpack.ExitCode == 3 ? "true" : "false")}",
                $"SHA1={sha1}"
            });

            // 5. 注入 Magisk 到 ramdisk
            var cpioParts = new List<string>
            {
                $"\"add 0750 init magiskinit\"",
                "\"mkdir 0750 overlay.d\"",
                "\"mkdir 0750 overlay.d/sbin\"",
                "\"add 0644 overlay.d/sbin/magisk.xz magisk.xz\"",
                "\"add 0644 overlay.d/sbin/init-ld.xz init-ld.xz\""
            };
            if (hasStub) cpioParts.Add("\"add 0644 overlay.d/sbin/stub.xz stub.xz\"");
            cpioParts.Add("\"patch\"");
            if (status.ExitCode == 0) cpioParts.Add("\"backup ramdisk.cpio.orig\"");
            cpioParts.Add("\"mkdir 000 .backup\"");
            cpioParts.Add("\"add 000 .backup/.magisk config\"");
            _log(await RunMagiskbootCheckedAsync(magiskboot, $"cpio \"{ramdisk}\" " + string.Join(" ", cpioParts), workDir, ct: ct));

            // 6. 验证修补确实写入 ramdisk，再重新打包
            var verify = await RunMagiskbootAsync(magiskboot, $"cpio \"{ramdisk}\" test", workDir, ct: ct);
            if (verify.ExitCode != 1)
                throw new InvalidOperationException($"Magisk 注入校验失败（cpio test exit={verify.ExitCode}）：{verify.Output}");
            var env = patchVbmetaFlag ? new Dictionary<string, string> { ["PATCHVBMETAFLAG"] = "true" } : null;
            _log(await RunMagiskbootCheckedAsync(magiskboot, $"repack \"{bootPath}\" \"{outputPath}\"", workDir, env, ct));
            if (!File.Exists(outputPath)) throw new InvalidOperationException("重打包失败：输出文件未生成");
            var result = $"修补完成 → {outputPath}（SHA1 {sha1}）";
            _log(result);
            return result;
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }
}
