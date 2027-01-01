using System;
using System.Collections.Generic;
using System.IO;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// v3.7「新增语言切换，点击右下角图标可在简体中文和 English 之间自由切换」的 macOS 实现。
/// 覆盖主窗口导航、分组标题、页头与状态栏文案；偏好持久化到 ~/.daylily-toolbox/lang。
/// </summary>
public sealed class LocalizationService
{
    public static readonly LocalizationService Instance = new();

    private static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".daylily-toolbox", "lang");

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        // 导航分组
        ["主页"] = "Home", ["投屏"] = "Scrcpy", ["刷写功能"] = "Flashing",
        ["实用功能"] = "Utilities", ["刷机资源"] = "Resources", ["关于"] = "About",
        ["刷写功能分组"] = "Flashing",
        // 导航项
        ["基本刷入"] = "Basic Flash", ["可视刷写"] = "Visual Flash", ["欧加线刷"] = "OPLUS Flash",
        ["EDL刷写"] = "EDL 9008", ["降级助手"] = "Downgrade", ["Super 真死修复"] = "Super Repair",
        ["模块专区"] = "Modules", ["断点续传"] = "Resumable Download", ["文件传输"] = "File Transfer",
        ["脱机修补"] = "Offline Patch", ["应用管理"] = "App Manager", ["安卓通用"] = "Android Toolkit",
        ["Payload"] = "Payload", ["备份助手"] = "Backup", ["一键 Root"] = "Auto Root",
        ["离线镜像处理"] = "Offline Images", ["下载专区"] = "Download Zone", ["Rom专区"] = "ROM Zone",
        ["拓展"] = "Extensions",
        // 状态栏 / 通用
        ["就绪"] = "Ready", ["执行中："] = "Running: ", ["工具链："] = "Toolchain: ",
        ["未检测到外部工具"] = "No external tools found", ["日志"] = "Logs",
        ["打开终端"] = "Terminal", ["系统信息(USB)"] = "System Info (USB)", ["状态："] = "Status: ",
        ["黄花菜工具箱 · Apple Silicon 版"] = "Daylily Toolbox · Apple Silicon",
        ["原生"] = "Native", ["部分原生"] = "Partial Native",
        // 主题
        ["亮色"] = "Light", ["暗色"] = "Dark", ["跟随系统"] = "System", ["主题"] = "Theme",
        ["设置"] = "Settings", ["日志查看器"] = "Log Viewer", ["导出日志"] = "Export Logs",
        ["打开日志目录"] = "Open Log Folder",
        // 导航项副标题
        ["设备信息、存储/内存用量、连接模式、无线调试、切换槽位与重启"] =
            "Device info, storage/memory, mode detection, wireless debugging, slot switch & reboot",
        ["scrcpy 投屏参数与进程控制"] = "scrcpy mirroring options and process control",
        ["boot / init_boot 刷入、解锁回锁、格式化、ADB 快捷指令、OCDT 分析"] =
            "boot / init_boot flash, unlock/relock, format, ADB shortcuts, OCDT analysis",
        ["ADB / Fastboot 分区表读写擦、GPT 备份与 rawprogram XML 生成"] =
            "ADB / Fastboot partition read/write/erase, GPT backup & rawprogram XML",
        ["Payload 解包、普通/仅 FastbootD/强力/AB 线刷（含 Super 重构）、ARB 检测"] =
            "Payload extraction, Normal/FastbootD/Force/AB flash (Super rebuild), ARB check",
        ["bkerler/edl + libusb：GPT 读写、版本信息、动态 Super、基带指纹、QFIL"] =
            "bkerler/edl + libusb: GPT, version info, dynamic Super, baseband fingerprint, QFIL",
        ["ColorOS DUID 认证、降级包查询与 aria2c 多线程下载"] =
            "ColorOS DUID auth, downgrade package lookup & aria2c multi-thread download",
        ["云端售后包 nv_id 校验、原厂 LP metadata、空 Super 生成校验与 Fastboot 刷入"] =
            "Cloud nv_id check, stock LP metadata, empty Super build/verify & Fastboot flash",
        ["批量安装模块、隐藏 ROOT 环境一键流程"] =
            "Batch module install & one-click ROOT hiding",
        ["aria2c 多线程下载、链接过期替换续传、ROM API 直链解析"] =
            "aria2c multi-thread download, expired-link resume, ROM API direct links",
        ["ADB 文件管理器：目录浏览、Root 中转、批量传入/传出、增删改"] =
            "ADB file manager: browse, staging, batch push/pull, create/rename/delete",
        ["vbmeta 签名分析、AVB 重签、Magisk 脱机修补、GKI 镜像制作"] =
            "vbmeta key analysis, AVB resign, offline Magisk patch, GKI image build",
        ["应用列表、冻结/解冻、卸载、清除数据、APK 提取与安装、系统更新冻结"] =
            "Package list, freeze/unfreeze, uninstall, clear data, APK extract/install",
        ["OFP/OPS 解包、Super 合并、Payload 转换"] =
            "OFP/OPS extraction, Super merge, Payload conversion",
        ["全量包 ZIP 信息读取与按需提取"] = "Full OTA ZIP info & on-demand extraction",
        ["照片/视频/联系人备份与恢复"] = "Photo / video / contacts backup & restore",
        ["一加全自动 ROOT：云端 ROM 提取、Alpha/APatch/KernelSU/SukiSU LKM 修补与刷入"] =
            "OnePlus auto ROOT: cloud ROM extraction, LKM patch & flash",
        ["OFP / OPS 解包、分段 Super 合并、AVB 分析、ADB/Fastboot 命令台"] =
            "OFP / OPS extraction, segmented Super merge, AVB analysis, ADB/Fastboot console",
        ["8 类云更新刷机文件清单（驱动/ROOT/AK3/实用软件/用户上传）与断点续传下载"] =
            "8 cloud-updated file catalogs (drivers/ROOT/AK3/utilities/uploads) & resumable download",
        ["ROM API 品牌/系列/机型/版本查询与售后包直链下载"] =
            "ROM API brand/series/device/version lookup & after-sales direct download",
        ["黄花菜工具箱 · Apple Silicon 移植进度与工具链自检"] =
            "Daylily Toolbox · Apple Silicon port status & toolchain self-check",
        ["DPM 授权、网络调试、DPI、Fastboot 与在线资源（移植自 zsh2401/AutumnBox）"] =
            "DPM, wireless debugging, DPI, Fastboot & online resources (ported from zsh2401/AutumnBox)"
    };

    private string _lang = "zh";

    private LocalizationService()
    {
        try
        {
            if (File.Exists(ConfigPath) && File.ReadAllText(ConfigPath).Trim().Equals("en", StringComparison.OrdinalIgnoreCase))
                _lang = "en";
        }
        catch { /* 忽略配置读取失败 */ }
    }

    public string Language => _lang;
    public bool IsEnglish => _lang == "en";
    public event Action? Changed;

    public void Toggle()
    {
        _lang = IsEnglish ? "zh" : "en";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, _lang);
        }
        catch { /* 忽略配置保存失败 */ }
        Changed?.Invoke();
        MessageBus.Publish(MessageBus.LanguageChanged, IsEnglish);
    }

    public string T(string zh)
    {
        if (!IsEnglish) return zh;
        return English.TryGetValue(zh, out var en) ? en : zh;
    }

    public static string SelfTest()
    {
        // 仅检查词条表，不调用 Toggle，避免自测改写 ~/.daylily-toolbox/lang 的用户偏好
        var required = new[]
        {
            "主页", "投屏", "刷写功能", "实用功能", "刷机资源", "关于",
            "基本刷入", "可视刷写", "欧加线刷", "EDL刷写", "降级助手", "Super 真死修复",
            "模块专区", "断点续传", "文件传输", "脱机修补", "应用管理", "安卓通用",
            "Payload", "备份助手", "一键 Root", "离线镜像处理", "下载专区", "Rom专区", "拓展",
            "就绪", "执行中：", "工具链：", "未检测到外部工具", "日志", "打开终端", "系统信息(USB)", "状态：",
            "设置", "日志查看器", "导出日志", "打开日志目录"
        };
        var missing = required.Where(k => !English.ContainsKey(k)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException("英文词条缺失：" + string.Join(", ", missing));
        if (English["主页"] != "Home" || English["欧加线刷"] != "OPLUS Flash" ||
            English["Super 真死修复"] != "Super Repair" || English["下载专区"] != "Download Zone")
            throw new InvalidOperationException("英文词条映射自测失败");
        return "语言切换自测通过：简中 / English 导航与状态栏映射";
    }
}
