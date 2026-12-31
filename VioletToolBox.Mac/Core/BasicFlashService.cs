using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 基本刷入服务：移植自上游 MainWindow.xaml.cs 的基础刷入、解锁回锁、格式化、
/// FRP 擦除、ADB 设备信息/端口切换与 OPLUS OCDT 分析。
/// </summary>
public sealed class BasicFlashService
{
    public sealed record OcdtInfo(
        string FileType, ushort Version, uint DataOffset, uint DataLength,
        string ProjectIds, bool ProjectIdsMatch, string Variant,
        string MatchedDevice, string OsigInfo, string OsigMd5,
        bool HasTdcoCopy, bool HasRsaSignature, bool HasBackupOsig);

    private readonly Action<string> _log;
    public BasicFlashService(Action<string> log) => _log = log;

    private static readonly byte[] GeyixueKey = Encoding.ASCII.GetBytes("geyixue");

    private static readonly Dictionary<string, int> ProjectIdMap = new()
    {
        {"LE2100", 20828}, {"LE2110", 19825}, {"PGKM10", 21861}, {"PHP110", 22823},
        {"PJE110", 23801}, {"PGZ110", 22801},
        {"PDEM10", 19065}, {"PDEM30", 19066}, {"PDHM00", 19161}, {"PDPM00", 19015},
        {"PDRM00", 20135}, {"PDSM00", 20131}, {"PDYM20", 20001}, {"PECM20", 20041},
        {"PEDM00", 20061}, {"PEFM00", 20091}, {"PEHM00", 20121}, {"PELM00", 20151},
        {"PENM00", 20161}, {"PEQM00", 20181}, {"PESM10", 21091}, {"PEYM00", 21061},
        {"PFCM00", 21081}, {"PFGM00", 21041}, {"PFJM10", 21031}, {"PFTM20", 21102},
        {"PFVM10", 21037}, {"PGAM10", 21125}, {"PGBM10", 21127}, {"PGCM10", 4256},
        {"PGFM10", 21135}, {"PGJM10", 21143}, {"PHJ110", 22083}, {"PHM110", 22055},
        {"PJB110", 22087}, {"PJU110", 23054}, {"PJV110", 23081},
        {"RMX2117", 20613}, {"RMX3031", 20615}, {"RMX3370", 21619}, {"RMX3372", 21623},
        {"RMX3461", 21644}, {"RMX3560", 21641}, {"RMX3610", 22604}, {"RMX3823", 23603}
    };

    private static readonly HashSet<string> MtkWithOsig = new()
    {
        "PDYM20", "PECM20", "PDSM00", "PELM00", "RMX2117"
    };

    private async Task<string> RunAsync(string tool, string args, CancellationToken ct)
    {
        var resolved = ToolResolver.FindInPath(tool)
                       ?? throw new FileNotFoundException($"未找到 {tool}，请执行 brew install android-platform-tools");
        var isFastboot = tool.Equals("fastboot", StringComparison.OrdinalIgnoreCase);
        if (isFastboot) await DeviceInfoService.FastbootGate.WaitAsync(ct);
        try
        {
            var psi = new ProcessStartInfo(resolved, args)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {tool}");
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(outTask, errTask);
            await proc.WaitForExitAsync(ct);
            var text = (outTask.Result + "\n" + errTask.Result).Trim();
            _log($"$ {tool} {args}\n{text}");
            if (proc.ExitCode != 0 || text.Contains("FAILED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{tool} 执行失败（退出码 {proc.ExitCode}）：{text}");
            return text;
        }
        finally { if (isFastboot) DeviceInfoService.FastbootGate.Release(); }
    }

    private static string Prefix(string serial) => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";

    public Task<string> FlashImageAsync(string partition, string imagePath, string serial = "",
        bool disableVerity = false, CancellationToken ct = default)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("镜像不存在", imagePath);
        var extra = disableVerity && partition.StartsWith("vbmeta", StringComparison.OrdinalIgnoreCase)
            ? "--disable-verity --disable-verification " : "";
        return RunAsync("fastboot", $"{Prefix(serial)}{extra}flash {partition} \"{imagePath}\"", ct);
    }

    public Task<string> UnlockBootloaderAsync(string serial = "", CancellationToken ct = default)
        => RunAsync("fastboot", $"{Prefix(serial)}flashing unlock", ct);

    public Task<string> LockBootloaderAsync(string serial = "", CancellationToken ct = default)
        => RunAsync("fastboot", $"{Prefix(serial)}flashing lock", ct);

    public Task<string> EraseFrpAsync(string serial = "", CancellationToken ct = default)
        => RunAsync("fastboot", $"{Prefix(serial)}erase frp", ct);

    public async Task<string> FormatDeviceAsync(string serial = "", CancellationToken ct = default)
    {
        var meta = await RunAsync("fastboot", $"{Prefix(serial)}erase metadata", ct);
        var user = await RunAsync("fastboot", $"{Prefix(serial)}erase userdata", ct);
        return meta + "\n" + user;
    }

    public Task<string> RebootAsync(string target, string serial = "", CancellationToken ct = default)
    {
        var arg = target.ToLowerInvariant() switch
        {
            "bootloader" => "reboot bootloader",
            "fastboot" => "reboot fastboot",
            "fastbootd" => "reboot-fastboot",
            "recovery" => "reboot recovery",
            _ => "reboot"
        };
        return RunAsync("fastboot", $"{Prefix(serial)}{arg}", ct);
    }

    public async Task<string> RebootAdbAsync(string target, string serial = "", CancellationToken ct = default)
    {
        var arg = target.ToLowerInvariant() switch
        {
            "bootloader" => "reboot bootloader",
            "fastboot" or "fastbootd" => "reboot fastboot",
            "recovery" => "reboot recovery",
            "edl" or "9008" => "reboot edl",
            _ => "reboot"
        };
        return await RunAsync("adb", $"{Prefix(serial)}{arg}", ct);
    }

    public Task<string> ReadOnePlusDdrAsync(string serial = "", CancellationToken ct = default)
        => RunAsync("adb", $"{Prefix(serial)}shell getprop ro.boot.ddr_type", ct);

    public Task<string> EnableDiagPortAsync(string serial = "", CancellationToken ct = default)
        => RunAsync("adb", $"{Prefix(serial)}shell \"su -c 'setprop sys.usb.config diag,adb'\"", ct);

    public Task<string> SwitchToMtpAsync(string serial = "", CancellationToken ct = default)
        => RunAsync("adb", $"{Prefix(serial)}shell \"su -c 'setprop sys.usb.config mtp,adb'\"", ct);

    /// <summary>流式读取 getvar all，避免高通 bootloader 在末尾分区无响应时永久挂起。</summary>
    public async Task<string> FastbootGetVarAllAsync(string serial = "", CancellationToken ct = default)
    {
        var r = await AutumnBoxToolsService.GetFastbootVarsAsync(
            string.IsNullOrWhiteSpace(serial) ? null : serial.Trim(), ct, idleTimeoutSeconds: 3, maxSeconds: 20);
        var text = AutumnBoxToolsService.BuildFastbootSummary(r) + "\n\n--- getvar all ---\n" + r.Raw;
        _log($"$ fastboot {Prefix(serial)}getvar all\n{text}");
        return text;
    }

    // ── OPLUS OCDT 分析（移植自 AnalyzeOcdtButton_Click / GeyixueDecrypt） ────

    public static byte[] GeyixueDecrypt(byte[] data)
    {
        var result = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            int rotated = ((data[i] >> 4) | (data[i] << 4)) & 0xFF;
            result[i] = (byte)(rotated ^ GeyixueKey[i % GeyixueKey.Length]);
        }
        return result;
    }

    public static byte[] GeyixueEncrypt(byte[] data)
    {
        var result = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            int xored = data[i] ^ GeyixueKey[i % GeyixueKey.Length];
            result[i] = (byte)(((xored << 4) | (xored >> 4)) & 0xFF);
        }
        return result;
    }

    public static OcdtInfo AnalyzeOcdt(string filePath)
    {
        var info = new FileInfo(filePath);
        if (info.Length < 0x44) throw new InvalidDataException("OCDT 镜像长度不足，无法读取 TDCO 配置");
        if (info.Length > 64L * 1024 * 1024) throw new InvalidDataException("所选文件超过 64MB，不符合 OCDT 镜像特征");
        var data = File.ReadAllBytes(filePath);
        if (Encoding.ASCII.GetString(data, 0, 4) != "TDCO")
            throw new InvalidDataException("无 TDCO 文件头，无效的 OCDT");

        ushort version = BitConverter.ToUInt16(data, 4);
        uint dataOffset = BitConverter.ToUInt32(data, 8);
        uint dataLength = BitConverter.ToUInt32(data, 12);
        if (dataOffset > data.Length || (ulong)dataOffset + dataLength > (ulong)data.Length)
            throw new InvalidDataException("TDCO 配置偏移或长度超出文件范围");

        var encryptedConfig = new byte[52];
        Buffer.BlockCopy(data, 0x10, encryptedConfig, 0, 52);
        var cfg = GeyixueDecrypt(encryptedConfig);
        int p1 = cfg[0] | (cfg[1] << 8), p2 = cfg[4] | (cfg[5] << 8), p3 = cfg[8] | (cfg[9] << 8);
        bool blank = encryptedConfig.All(b => b == 0x00 || b == 0xFF);
        var projIds = blank || (p1 == 0 && p2 == 0 && p3 == 0) ? "空" : $"{p1}, {p2}, {p3}";
        bool match = p1 == p2 && p1 == p3;
        var variant = cfg[2] == 0x02 ? "fill02" :
            cfg.Skip(22).Any(b => b != 0) && cfg.Skip(22).Take(GeyixueKey.Length).SequenceEqual(GeyixueKey)
                ? "geyixue_fill" : "standard";
        if (!match) variant = "mixed_projid";

        bool is8Mb = info.Length > 1024 * 1024;
        bool hasOsig = data.Length >= 0x1200 && Encoding.ASCII.GetString(data, 0x1000, 4) == "OSIG";
        uint? osigVersion = hasOsig ? BitConverter.ToUInt32(data, 0x1004) : null;
        var fileType = is8Mb ? (hasOsig ? "8MB MTK + OSIG" : "8MB MTK（无OSIG）") : "128KB 高通";

        var matched = ProjectIdMap.FirstOrDefault(kv => kv.Value == p1);
        var matchedDevice = string.IsNullOrEmpty(matched.Key)
            ? $"未收录 | Project ID {p1}"
            : $"{matched.Key} | Project ID {matched.Value}" +
              (MtkWithOsig.Contains(matched.Key) ? "（旧款MTK，需有效OSIG签名）" : "");

        string osigInfo = "无", osigMd5 = "";
        bool hasTdcoCopy = false, hasRsaSignature = false, hasBackupOsig = false;
        if (hasOsig)
        {
            var deviceId = new byte[16];
            Buffer.BlockCopy(data, 0x1010, deviceId, 0, 16);
            osigInfo = $"版本 {osigVersion} | Device ID {Convert.ToHexString(deviceId).ToLowerInvariant()}";
            var md5Bytes = new byte[32];
            Buffer.BlockCopy(data, 0x1020, md5Bytes, 0, 32);
            var md5Text = Encoding.ASCII.GetString(md5Bytes).TrimEnd('\0');
            osigMd5 = md5Text.Length > 0 && md5Text.All(c => c >= 32 && c <= 126)
                ? md5Text : Convert.ToHexString(md5Bytes).ToLowerInvariant();
            var copy = new byte[0x44];
            Buffer.BlockCopy(data, 0x1040, copy, 0, 0x44);
            hasTdcoCopy = copy.Any(b => b != 0);
            var sig = new byte[0x100];
            Buffer.BlockCopy(data, 0x1100, sig, 0, 0x100);
            hasRsaSignature = sig.Any(b => b != 0);
            hasBackupOsig = data.Length >= 0x2200 && Encoding.ASCII.GetString(data, 0x2000, 4) == "OSIG";
        }
        return new OcdtInfo(fileType, version, dataOffset, dataLength, projIds, match,
            variant, matchedDevice, osigInfo, osigMd5, hasTdcoCopy, hasRsaSignature, hasBackupOsig);
    }

    public static string SelfTest()
    {
        var plain = new byte[52];
        void SetId(int offset, int id) { plain[offset] = (byte)(id & 0xFF); plain[offset + 1] = (byte)(id >> 8); }
        SetId(0, 20091); SetId(4, 20091); SetId(8, 20091); // PEHM00
        var data = new byte[0x1000];
        Encoding.ASCII.GetBytes("TDCO").CopyTo(data, 0);
        BitConverter.GetBytes((ushort)1).CopyTo(data, 4);
        BitConverter.GetBytes(0x44U).CopyTo(data, 8);
        BitConverter.GetBytes(52U).CopyTo(data, 12);
        Buffer.BlockCopy(GeyixueEncrypt(plain), 0, data, 0x10, 52);
        var tmp = Path.Combine(Path.GetTempPath(), "violet_ocdt_selftest_" + Guid.NewGuid().ToString("N") + ".img");
        try
        {
            File.WriteAllBytes(tmp, data);
            var r = AnalyzeOcdt(tmp);
            if (r.ProjectIds != "20091, 20091, 20091" || !r.ProjectIdsMatch ||
                !r.MatchedDevice.Contains("PEFM00") || r.FileType != "128KB 高通")
                throw new InvalidOperationException("OCDT 解析自测失败");
            return $"OCDT 解析自测通过：{r.FileType} / {r.MatchedDevice} / 变体 {r.Variant}";
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
}
