using System.IO;
using System.IO.Compression;
using LivelyCraft.Controls;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;
using LivelyCraft.Views;

// 极简自检：不依赖测试框架，失败即以非 0 退出码结束。
// 覆盖那些「一旦回归就会丢数据 / 装错文件」的纯逻辑：NBT、路径安全、镜像映射、servers.dat、强调色映射。
var failures = 0;
var checks = 0;

void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (ok) return;
    failures++;
    Console.WriteLine($"FAIL  {name}{(detail.Length > 0 ? "  —  " + detail : "")}");
}

void CheckEqual(string name, string expected, string actual)
    => Check(name, string.Equals(expected, actual, StringComparison.Ordinal), $"期望 {expected}，实际 {actual}");

/* ---------------- 版本修复文件校验 ---------------- */

var verifyRoot = Path.Combine(Path.GetTempPath(), "lcl-verify-" + Guid.NewGuid().ToString("N"));
try
{
    var versionDir = Path.Combine(verifyRoot, "versions", "1.20.1");
    Directory.CreateDirectory(versionDir);
    var plain = new Instance { Name = "Verify", Version = "1.20.1", Loader = "vanilla" };
    Check("修复校验：缺版本 JSON", LauncherService.VerifyInstanceFiles(plain, verifyRoot).Contains("版本 JSON"));
    File.WriteAllText(Path.Combine(versionDir, "1.20.1.json"), "{}");
    Check("修复校验：缺客户端 jar", LauncherService.VerifyInstanceFiles(plain, verifyRoot).Contains("客户端 jar"));
    File.WriteAllBytes(Path.Combine(versionDir, "1.20.1.jar"), new byte[] { 0x50, 0x4B });
    Check("修复校验：原版文件齐全", LauncherService.VerifyInstanceFiles(plain, verifyRoot).Count == 0);

    var loaderDir = Path.Combine(verifyRoot, "versions", "fabric-loader-1.20.1");
    Directory.CreateDirectory(loaderDir);
    File.WriteAllText(Path.Combine(loaderDir, "fabric-loader-1.20.1.json"), """{"inheritsFrom":"1.20.1"}""");
    var loader = new Instance { Name = "VerifyLoader", Version = "fabric-loader-1.20.1", Loader = "fabric" };
    Check("修复校验：加载器继承基础 jar", LauncherService.VerifyInstanceFiles(loader, verifyRoot).Count == 0);

    var brokenId = new Instance { Name = "Bad", Version = "..", Loader = "vanilla" };
    Check("修复校验：非法版本号", LauncherService.VerifyInstanceFiles(brokenId, verifyRoot).Contains("Minecraft 版本号无效"));
}
finally
{
    try { Directory.Delete(verifyRoot, true); } catch { /* 忽略 */ }
}

/* ---------------- 服务器行版本选择 / 全局进度 ---------------- */

var qaInstance = new Instance { Name = "QA 版本", Version = "1.20.1" };
var qaEntry = new ServerEntry { Name = "QA 服务器", Address = "example.com" };
var qaRow = new ServerRow(qaEntry, new[] { qaInstance }, qaInstance.Id);
Check("服务器行默认选中当前版本", qaRow.SelectedInstanceOption?.Id == qaInstance.Id, qaRow.SelectedInstanceOption?.Name ?? "null");
Check("服务器行不再提供跟随当前版本选项", qaRow.InstanceOptions.All(o => o.Id is not null), string.Join(",", qaRow.InstanceOptions.Select(o => o.Name)));
qaRow.CommitOption(qaRow.InstanceOptions[0]);
Check("服务器行选择版本写入 InstanceId", qaEntry.InstanceId == qaInstance.Id, qaEntry.InstanceId ?? "null");

var gid = GlobalProgress.Begin("QA 进度");
GlobalProgress.Report(gid, 50, "第一步");
GlobalProgress.Report(gid, 20, "回退");
Check("全局进度不后退", Math.Abs(GlobalProgress.Current.Percent - 50) < 0.001, GlobalProgress.Current.Percent.ToString("0"));
GlobalProgress.End(gid);

/* ---------------- 路径安全 ---------------- */

var sandbox = Path.Combine(Path.GetTempPath(), "lcl-checks");
Check("CombineInside 接受普通子路径",
    string.Equals(Paths.CombineInside(sandbox, "mods/a.jar"),
        Path.Combine(Path.GetFullPath(sandbox), "mods", "a.jar"), StringComparison.OrdinalIgnoreCase));
Check("CombineInside 接受正斜杠",
    Paths.CombineInside(sandbox, "saves/world/level.dat") is not null);
Check("CombineInside 拒绝 ../ 逃逸", Paths.CombineInside(sandbox, "../evil.txt") is null);
Check("CombineInside 拒绝嵌套 ../", Paths.CombineInside(sandbox, "mods/../../evil.txt") is null);
Check("CombineInside 拒绝绝对路径", Paths.CombineInside(sandbox, @"C:\Windows\System32\evil.dll") is null);
Check("CombineInside 拒绝空路径", Paths.CombineInside(sandbox, "   ") is null);
Check("CombineInside 拒绝前缀相近的兄弟目录", Paths.CombineInside(sandbox, "../lcl-checks2/x.txt") is null);

CheckEqual("SafeFolderName 去掉 ..", "_", Paths.SafeFolderName(".."));
CheckEqual("SafeFolderName 替换非法字符", "a_b", Paths.SafeFolderName("a:b"));
CheckEqual("SafeFolderName 空值回退", "instance", Paths.SafeFolderName("  "));
Check("IsSafeVersionId 接受 1.20.1", Paths.IsSafeVersionId("1.20.1"));
Check("IsSafeVersionId 拒绝 ..", !Paths.IsSafeVersionId(".."));
Check("IsSafeVersionId 拒绝路径分隔符", !Paths.IsSafeVersionId("a/b"));
Check("IsSafeVersionId 拒绝结尾点", !Paths.IsSafeVersionId("1.20."));

/* ---------------- 下载源映射 ---------------- */

const string officialMeta = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
Check("Mirror 官方源不改写", string.Equals(Downloader.Mirror(officialMeta, "official"), officialMeta, StringComparison.Ordinal));
Check("Mirror 镜像源改写版本清单",
    Downloader.Mirror(officialMeta, "bmclapi").StartsWith("https://bmclapi2.bangbang93.com/", StringComparison.OrdinalIgnoreCase));
Check("Mirror 改写资源文件",
    Downloader.Mirror("https://resources.download.minecraft.net/ab/abcdef", "bmclapi")
        .StartsWith("https://bmclapi2.bangbang93.com/assets/", StringComparison.OrdinalIgnoreCase));
Check("MirrorLoaderMeta 改写 Fabric 元数据",
    Downloader.MirrorLoaderMeta("https://meta.fabricmc.net/v2/versions/loader", "bmclapi")
        .StartsWith(Downloader.FabricMetaMirrorBase, StringComparison.OrdinalIgnoreCase));
Check("MirrorLoaderMeta 不改写 Quilt 元数据",
    string.Equals(Downloader.MirrorLoaderMeta("https://meta.quiltmc.org/v3/versions", "bmclapi"),
        "https://meta.quiltmc.org/v3/versions", StringComparison.Ordinal));
const string fabricMeta = "https://meta.fabricmc.net/v2/x";
Check("MirrorLoaderMeta 幂等",
    string.Equals(Downloader.MirrorLoaderMeta(Downloader.MirrorLoaderMeta(fabricMeta, "bmclapi"), "bmclapi"),
        Downloader.MirrorLoaderMeta(fabricMeta, "bmclapi"), StringComparison.OrdinalIgnoreCase));

var candidatesBmcl = Downloader.Candidates(officialMeta, "bmclapi").ToList();
Check("Candidates bmclapi 先镜像后官方", candidatesBmcl.Count == 2
    && candidatesBmcl[0].Contains("bmclapi", StringComparison.OrdinalIgnoreCase)
    && string.Equals(candidatesBmcl[1], officialMeta, StringComparison.Ordinal));
var candidatesAuto = Downloader.Candidates(officialMeta, "auto").ToList();
Check("Candidates auto 先官方后镜像", candidatesAuto.Count == 2
    && string.Equals(candidatesAuto[0], officialMeta, StringComparison.Ordinal));

/* ---------------- servers.dat 往返 ---------------- */

var datPath = Path.Combine(Path.GetTempPath(), $"lcl-check-{Guid.NewGuid():N}.dat");
try
{
    ServerDatIO.Write(datPath, new[]
    {
        new ServerDatIO.ServerRecord { Name = "生存服", Ip = "mc.example.com:25565" },
        new ServerDatIO.ServerRecord { Name = "空名称", Ip = "127.0.0.1" },
    });
    Check("servers.dat 不残留临时文件", !File.Exists(datPath + ".tmp"));
    var records = ServerDatIO.Read(datPath);
    Check("servers.dat 条目数", records.Count == 2, $"实际 {records.Count}");
    Check("servers.dat 名称往返", records[0].Name == "生存服" && records[0].Ip == "mc.example.com:25565");
    Check("servers.dat 第二条", records[1].Name == "空名称" && records[1].Ip == "127.0.0.1");
}
catch (Exception ex)
{
    Check("servers.dat 往返异常", false, ex.Message);
}
finally
{
    try { File.Delete(datPath); } catch { /* 忽略 */ }
}

/* ---------------- 外观 / 代理等纯映射 ---------------- */

    // 「浅粉」已在 0.96.0 从外观选项移除：旧名称应回退到粉色。
    CheckEqual("强调色 旧浅粉 → pink", "pink", ThemeService.AccentKeyOf("浅粉"));
CheckEqual("强调色 蓝色 → blue", "blue", ThemeService.AccentKeyOf("蓝色"));
CheckEqual("强调色 未知值回退 pink", "pink", ThemeService.AccentKeyOf("不存在的颜色"));
CheckEqual("强调色 key 直接传入", "green", ThemeService.AccentKeyOf("green"));
    CheckEqual("AccentLabelOf blush（旧 key）回退粉色", "粉色", ThemeService.AccentLabelOf("blush"));
CheckEqual("代理模式归一化", AppServices.ProxyModeNone, AppServices.NormalizeProxyMode("  不使用 "));
Check("代理地址校验接受 http", AppServices.TryParseProxyUrl("http://127.0.0.1:7890", out _));
Check("代理地址校验拒绝 socks5", !AppServices.TryParseProxyUrl("socks5://127.0.0.1:1080", out _));
Check("代理地址校验拒绝空值", !AppServices.TryParseProxyUrl("  ", out _));
Check("样式归一化回退 glass", ThemeService.NormalizeStyle("???") == "glass");

/* ---------------- 离线 UUID ---------------- */

var offline = Store.OfflineUuid("Notch");
Check("离线 UUID 格式", offline.Length == 36 && offline.Count(ch => ch == '-') == 4, offline);
Check("离线 UUID 版本位为 3", offline[14] == '3', offline);
Check("离线 UUID 稳定", offline == Store.OfflineUuid("Notch"));
Check("离线 UUID 区分大小写输入", offline != Store.OfflineUuid("notch"));

/* ---------------- 远程皮肤缓存 / 头像来源 ---------------- */

// 只测不联网的纯逻辑：随机 URL 保证缓存未命中，不会真正发起下载。
// 把数据根固定到临时目录，避免测试读取 / 迁移真实用户的数据目录（这里只做纯路径计算，不会创建目录）。
Environment.SetEnvironmentVariable("LCL_DATA_DIR", Path.Combine(Path.GetTempPath(), $"lcl-check-data-{Guid.NewGuid():N}"));
var remoteSkinUrl = "https://example.invalid/skins/" + Guid.NewGuid().ToString("N") + ".png";
var missFirst = SkinCache.LocalPath(remoteSkinUrl);
var missSecond = SkinCache.LocalPath(remoteSkinUrl);
Check("SkinCache.LocalPath 未命中返回 null", missFirst is null && missSecond is null,
    missFirst ?? missSecond ?? "");
CheckEqual("SkinCache.LocalPath 同一 URL 两次结果一致", missFirst ?? "", missSecond ?? "");

var localSkin = Path.Combine(Path.GetTempPath(), $"lcl-check-skin-{Guid.NewGuid():N}.png");
File.WriteAllBytes(localSkin, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
try
{
    CheckEqual("SkinCache.LocalPath 本地路径原样返回", localSkin, SkinCache.LocalPath(localSkin) ?? "");

    var withLocalAvatar = new Account { AvatarPath = localSkin, SkinPath = remoteSkinUrl };
    CheckEqual("ResolveLocalHeadSource 优先本地 AvatarPath", localSkin,
        AccountSkins.ResolveLocalHeadSource(withLocalAvatar) ?? "");

    var remoteOnly = new Account { SkinPath = remoteSkinUrl };
    Check("ResolveLocalHeadSource 未缓存的远程皮肤返回 null",
        AccountSkins.ResolveLocalHeadSource(remoteOnly) is null);

    var missingAvatar = new Account
    {
        AvatarPath = Path.Combine(Path.GetTempPath(), $"lcl-check-missing-{Guid.NewGuid():N}.png"),
        SkinPath = localSkin,
    };
    CheckEqual("ResolveLocalHeadSource 头像缺失时回退 SkinPath", localSkin,
        AccountSkins.ResolveLocalHeadSource(missingAvatar) ?? "");
}
finally
{
    try { File.Delete(localSkin); } catch { /* 忽略 */ }
}

/* ---------------- 拖拽登录：authlib 服务器解析 ---------------- */

var authlibJson = Path.Combine(Path.GetTempPath(), $"lcl-check-authlib-{Guid.NewGuid():N}.json");
var authlibTxt = Path.Combine(Path.GetTempPath(), $"lcl-check-authlib-{Guid.NewGuid():N}.txt");
var authlibUrl = Path.Combine(Path.GetTempPath(), $"lcl-check-authlib-{Guid.NewGuid():N}.url");
try
{
    File.WriteAllText(authlibJson, """{"apiRoot":"https://littleskin.cn/api/yggdrasil"}""");
    File.WriteAllText(authlibTxt, "  \n https://example.com/api/yggdrasil \n");
    File.WriteAllText(authlibUrl, "[InternetShortcut]\r\nURL=https://littleskin.cn/");
    CheckEqual("authlib JSON 文件解析 apiRoot", "https://littleskin.cn/api/yggdrasil",
        AuthlibServerParser.Extract(new[] { authlibJson }, null) ?? "");
    CheckEqual("authlib txt 文件解析首行地址", "https://example.com/api/yggdrasil",
        AuthlibServerParser.Extract(new[] { authlibTxt }, null) ?? "");
    CheckEqual("authlib 文本直接解析", "https://example.com/api/yggdrasil",
        AuthlibServerParser.Extract(null, "  https://example.com/api/yggdrasil  ") ?? "");
    Check("authlib 非地址文本返回 null", AuthlibServerParser.Extract(null, "不是地址") is null);
    Check("authlib ftp 地址返回 null", AuthlibServerParser.Extract(null, "ftp://example.com/x") is null);
    Check("authlib file 地址返回 null", AuthlibServerParser.Extract(null, "file:///C:/x.json") is null);
    Check("authlib 缺失文件返回 null", AuthlibServerParser.Extract(new[] { authlibJson + ".missing" }, null) is null);
CheckEqual("authlib LittleSkin 根地址补全", "https://littleskin.cn/api/yggdrasil",
    AuthlibServerParser.Extract(null, "https://littleskin.cn/") ?? "");
CheckEqual("authlib 裸域名补全协议", "https://littleskin.cn/api/yggdrasil",
    AuthlibServerParser.Extract(null, "littleskin.cn") ?? "");
    CheckEqual("authlib LittleSkin 去掉末尾斜杠", "https://littleskin.cn/api/yggdrasil",
        AuthlibServerParser.Extract(null, "https://littleskin.cn/api/yggdrasil/") ?? "");
    CheckEqual("authlib 普通站点根地址不补全", "https://example.com",
        AuthlibServerParser.Extract(null, "https://example.com/") ?? "");
    CheckEqual("authlib .url 快捷方式解析", "https://littleskin.cn/api/yggdrasil",
        AuthlibServerParser.Extract(new[] { authlibUrl }, null) ?? "");
    CheckEqual("authlib 文本中夹带标题仍能提取链接", "https://littleskin.cn/api/yggdrasil",
        AuthlibServerParser.Extract(null, "LittleSkin 官网 https://littleskin.cn/ 欢迎使用") ?? "");
    CheckEqual("authlib HTML 片段提取链接", "https://littleskin.cn/api/yggdrasil",
        AuthlibServerParser.Extract(null, """<a href="https://littleskin.cn/">LittleSkin</a>""") ?? "");
}
finally
{
    try { File.Delete(authlibJson); } catch { /* 忽略 */ }
    try { File.Delete(authlibTxt); } catch { /* 忽略 */ }
    try { File.Delete(authlibUrl); } catch { /* 忽略 */ }
}

/* ---------------- 拖拽整合包识别：PackKind ---------------- */

string MakeZip(string fileName, Action<System.IO.Compression.ZipArchive> fill)
{
    var path = Path.Combine(Path.GetTempPath(), $"lcl-check-pack-{Guid.NewGuid():N}-{fileName}");
    using (var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
    {
        fill(archive);
    }
    return path;
}

void AddEntry(System.IO.Compression.ZipArchive archive, string name, string text)
{
    var entry = archive.CreateEntry(name);
    using var writer = new StreamWriter(entry.Open());
    writer.Write(text);
}

var modrinthPack = MakeZip("pack.mrpack", archive => AddEntry(archive, "modrinth.index.json", "{\"formatVersion\":1}"));
var curseforgePack = MakeZip("pack.zip", archive =>
{
    AddEntry(archive, "manifest.json", "{\"minecraft\":{\"version\":\"1.20.1\"},\"files\":[],\"overrides\":\"overrides\"}");
    AddEntry(archive, "overrides/config/x.txt", "x");
});
var plainZip = MakeZip("plain.zip", archive => AddEntry(archive, "readme.txt", "hello"));
var notZip = Path.Combine(Path.GetTempPath(), $"lcl-check-notzip-{Guid.NewGuid():N}.zip");
try
{
    File.WriteAllText(notZip, "not a zip");
    Check("PackKind: Modrinth mrpack", ModPackInstaller.DetectKind(modrinthPack) == PackKind.ModrinthMrpack);
    Check("PackKind: CurseForge zip", ModPackInstaller.DetectKind(curseforgePack) == PackKind.CurseForgeZip);
    Check("PackKind: 普通 zip 视为 Unknown", ModPackInstaller.DetectKind(plainZip) == PackKind.Unknown);
    Check("PackKind: 损坏文件视为 Unknown", ModPackInstaller.DetectKind(notZip) == PackKind.Unknown);
    Check("PackKind: 不存在文件视为 Unknown",
        ModPackInstaller.DetectKind(Path.Combine(Path.GetTempPath(), "lcl-no-such-pack.zip")) == PackKind.Unknown);
}
finally
{
    foreach (var path in new[] { modrinthPack, curseforgePack, plainZip, notZip })
    {
        try { File.Delete(path); } catch { /* 忽略 */ }
    }
}

/* ---------------- CFPA 汉化资源包选择 ---------------- */

// 只测纯映射，不联网：资产名按 CFPA 最新发布（tag=autobuild，2026-12）的真实命名构造。
// 注意 zip 用 dash 版本（1-20），校验文件用点分版本（1.20.md5 / 1.20-fabric.md5）。
var cfpaAssets = new List<string>
{
    "1.6.md5",
    "1.10.2.md5",
    "1.12.2.md5",
    "1.16.md5",
    "1.16-fabric.md5",
    "1.18.md5",
    "1.18-fabric.md5",
    "1.19.md5",
    "1.20.md5",
    "1.20-fabric.md5",
    "1.21.md5",
    "1.21-fabric.md5",
    "26.1.md5",
    "26.1-fabric.md5",
    "Minecraft-Mod-Language-Modpack-1-6.zip",
    "Minecraft-Mod-Language-Modpack-1-10-2.zip",
    "Minecraft-Mod-Language-Modpack-1-12-2.zip",
    "Minecraft-Mod-Language-Modpack-1-16.zip",
    "Minecraft-Mod-Language-Modpack-1-16-Fabric.zip",
    "Minecraft-Mod-Language-Modpack-1-18.zip",
    "Minecraft-Mod-Language-Modpack-1-18-Fabric.zip",
    "Minecraft-Mod-Language-Modpack-1-19.zip",
    "Minecraft-Mod-Language-Modpack-1-20.zip",
    "Minecraft-Mod-Language-Modpack-1-20-Fabric.zip",
    "Minecraft-Mod-Language-Modpack-1-21.zip",
    "Minecraft-Mod-Language-Modpack-1-21-Fabric.zip",
    "Minecraft-Mod-Language-Modpack-26-1.zip",
    "Minecraft-Mod-Language-Modpack-26-1-Fabric.zip",
    "Minecraft-Mod-Language-Modpack.zip",
    "Minecraft-Mod-Language-Modpack.zip.md5",
};

CheckEqual("CFPA 1.20.1 + Fabric 选 -Fabric 变体", "Minecraft-Mod-Language-Modpack-1-20-Fabric.zip",
    ModLanguagePackService.PickAsset(cfpaAssets, "1.20.1", fabric: true) ?? "");
CheckEqual("CFPA 1.20.1 + 非 Fabric 选普通包", "Minecraft-Mod-Language-Modpack-1-20.zip",
    ModLanguagePackService.PickAsset(cfpaAssets, "1.20.1", fabric: false) ?? "");
// 26.4 没有 26-4 资产：回退到不高于当前版本的全量最新包 26.1（26-1）。
CheckEqual("CFPA 26.4 回退到最新版本包", "Minecraft-Mod-Language-Modpack-26-1.zip",
    ModLanguagePackService.PickAsset(cfpaAssets, "26.4", fabric: false) ?? "");
// 1.7.10 既没有 1-7 也没有 1-7-x：最新包（26.1）比游戏新不能装，最后落到通用包。
CheckEqual("CFPA 1.7.10 回退到通用包", "Minecraft-Mod-Language-Modpack.zip",
    ModLanguagePackService.PickAsset(cfpaAssets, "1.7.10", fabric: false) ?? "");
// 1.10.2 没有 1-10，但同一 1.10 行有补丁包 1-10-2（对应 MC 1.10.2）。
CheckEqual("CFPA 1.10.2 选同大版本的补丁包", "Minecraft-Mod-Language-Modpack-1-10-2.zip",
    ModLanguagePackService.PickAsset(cfpaAssets, "1.10.2", fabric: false) ?? "");
// 只给 .md5 时不能把校验文件当成资源包装上；没有通用包时直接返回 null。
var cfpaMd5Only = new List<string>
{
    "1.20.md5",
    "1.20-fabric.md5",
    "Minecraft-Mod-Language-Modpack-1-20.zip.md5",
    "Minecraft-Mod-Language-Modpack-1-20-Fabric.zip.md5",
    "Minecraft-Mod-Language-Modpack.zip.md5",
};
Check("CFPA 只会选中 .zip 不会选中 .md5",
    ModLanguagePackService.PickAsset(cfpaMd5Only, "1.20.1", fabric: true) is null);

/* ---------------- JVM 参数预设 ---------------- */

var aikarFlags = LauncherService.JvmPresetArguments("Aikar（性能优化）");
Check("Aikar 预设包含 G1GC", aikarFlags.Contains("-XX:+UseG1GC"));
Check("Aikar 预设包含 AlwaysPreTouch", aikarFlags.Contains("-XX:+AlwaysPreTouch"));
Check("Aikar 预设带标记参数", aikarFlags.Any(flag => flag.StartsWith("-Dusing.aikars.flags=", StringComparison.Ordinal)));
Check("G1 预设包含 MaxGCPauseMillis", LauncherService.JvmPresetArguments("G1（低延迟）").Contains("-XX:MaxGCPauseMillis=50"));
Check("ZGC 预设只加 UseZGC", LauncherService.JvmPresetArguments("ZGC（大内存）").SequenceEqual(new[] { "-XX:+UseZGC" }));
Check("默认预设为空", LauncherService.JvmPresetArguments("默认").Length == 0);
Check("未知预设回退为空", LauncherService.JvmPresetArguments("不存在的预设").Length == 0);

/* ---------------- 备份列表：自动备份与手动备份 ---------------- */

var backupsDir = Path.Combine(Paths.Root, "backups");
Directory.CreateDirectory(backupsDir);
var demoInstance = new Instance { Name = "BackupDemo", Path = Path.Combine(Path.GetTempPath(), $"lcl-check-instance-{Guid.NewGuid():N}") };
Directory.CreateDirectory(demoInstance.Path);
File.WriteAllText(Path.Combine(demoInstance.Path, "options.txt"), "fov:85\n");
var manualBackup = Path.Combine(backupsDir, "BackupDemo-20260101-000000.zip");
var autoBackup = Path.Combine(backupsDir, $"auto-BackupDemo-20260102-000000.zip");
var otherBackup = Path.Combine(backupsDir, "OtherInstance-20260103-000000.zip");
try
{
    File.WriteAllText(manualBackup, "manual");
    File.WriteAllText(autoBackup, "auto");
    File.WriteAllText(otherBackup, "other");

    var service = new BackupService();
    var listed = service.List(demoInstance);
    Check("备份列表包含手动备份与自动备份", listed.Count == 2, $"实际 {listed.Count}");
    Check("备份列表不包含其它版本", listed.All(item => !item.Name.Contains("OtherInstance", StringComparison.Ordinal)));
    var autoInfo = listed.FirstOrDefault(item => item.Name.StartsWith(BackupService.AutoPrefix, StringComparison.Ordinal));
    Check("备份列表识别自动备份标记", autoInfo?.IsAuto == true);
    Check("手动备份不会被标记为自动", listed.Any(item => !item.IsAuto));

    // 自动备份保留策略：keep=1 时只保留最新一份自动备份，手动备份必须原样保留。
    service.CreateAuto(null!, demoInstance, keep: 1);
    service.CreateAuto(null!, demoInstance, keep: 1);
    var autoFiles = Directory.EnumerateFiles(backupsDir, $"{BackupService.AutoPrefix}BackupDemo-*.zip").ToList();
    Check("自动备份按保留份数清理", autoFiles.Count == 1, $"实际 {autoFiles.Count} 份");
    Check("清理自动备份时不动手动备份", File.Exists(manualBackup) && File.Exists(otherBackup));
    Check("自动备份 zip 内容非空", new FileInfo(autoFiles[0]).Length > 0);

    // 恢复前安全备份：带 before-restore- 前缀、单独识别、不参与自动清理；恢复后可回退到恢复前内容。
    var safety = service.CreateBeforeRestore(null!, demoInstance);
    var safetyListed = service.List(demoInstance).FirstOrDefault(item => item.Name == safety.Name);
    Check("安全备份：出现在列表并识别为安全备份", safetyListed?.IsSafety == true && safetyListed?.IsAuto == false);
    Check("安全备份：显示名去掉前缀", safetyListed?.DisplayName.StartsWith("BackupDemo-", StringComparison.Ordinal) == true,
        safetyListed?.DisplayName ?? "null");
    Check("安全备份：位于备份目录内", BackupService.IsInsideBackupDirectory(safety.Path));
    Check("安全备份：备份根目录本身不算目录内", !BackupService.IsInsideBackupDirectory(backupsDir));

    service.CreateAuto(null!, demoInstance, keep: 1);
    Check("自动清理不删除恢复前安全备份", File.Exists(safety.Path));
    Check("自动清理不删除手动备份", File.Exists(manualBackup));

    File.WriteAllText(Path.Combine(demoInstance.Path, "options.txt"), "fov:99\n");
    service.Restore(null!, demoInstance, safety.Path);
    CheckEqual("恢复安全备份：回到恢复前内容", "fov:85\n", File.ReadAllText(Path.Combine(demoInstance.Path, "options.txt")));

    service.Delete(safety);
    Check("删除备份：文件被移除且列表不再包含", !File.Exists(safety.Path) && service.List(demoInstance).All(item => item.Name != safety.Name));
    var outsideDeleteRejected = false;
    try
    {
        service.Delete(new BackupInfo { Path = Path.Combine(Path.GetTempPath(), "not-a-backup.zip"), Name = "not-a-backup.zip" });
    }
    catch (InvalidOperationException)
    {
        outsideDeleteRejected = true;
    }
    Check("删除备份：拒绝备份目录之外的路径", outsideDeleteRejected);
}
finally
{
    foreach (var path in new[] { manualBackup, autoBackup, otherBackup })
    {
        try { File.Delete(path); } catch { /* 忽略 */ }
    }
    foreach (var path in Directory.EnumerateFiles(backupsDir, $"{BackupService.AutoPrefix}BackupDemo-*.zip").ToList())
    {
        try { File.Delete(path); } catch { /* 忽略 */ }
    }
    foreach (var path in Directory.EnumerateFiles(backupsDir, $"{BackupService.BeforeRestorePrefix}BackupDemo-*.zip").ToList())
    {
        try { File.Delete(path); } catch { /* 忽略 */ }
    }
    try { Directory.Delete(demoInstance.Path, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 备份恢复闭环 ---------------- */

var restoreDir = Path.Combine(Path.GetTempPath(), $"lcl-restore-{Guid.NewGuid():N}");
Directory.CreateDirectory(Path.Combine(restoreDir, "config"));
var restoreInstance = new Instance { Name = "RestoreDemo", Path = restoreDir };
var restoreOptions = Path.Combine(restoreDir, "options.txt");
var restoreConfig = Path.Combine(restoreDir, "config", "test.cfg");
var restoreExtra = Path.Combine(restoreDir, "newer-file.txt");
BackupInfo? restoreBackup = null;
try
{
    File.WriteAllText(restoreOptions, "fov:85\n");
    File.WriteAllText(restoreConfig, "a=1\n");
    var backupService = new BackupService();
    restoreBackup = backupService.Create(null!, restoreInstance);
    Check("备份恢复：备份文件存在", File.Exists(restoreBackup.Path));
    File.WriteAllText(restoreOptions, "fov:120\n");
    File.WriteAllText(restoreConfig, "a=2\n");
    File.WriteAllText(restoreExtra, "newer");
    var restoredCount = backupService.Restore(null!, restoreInstance, restoreBackup.Path);
    CheckEqual("备份恢复：options.txt 恢复为备份内容", "fov:85\n", File.ReadAllText(restoreOptions));
    CheckEqual("备份恢复：config 恢复为备份内容", "a=1\n", File.ReadAllText(restoreConfig));
    Check("备份恢复：不删除备份中没有的较新文件", File.Exists(restoreExtra));
    Check("备份恢复：恢复文件数大于 0", restoredCount >= 2, $"实际 {restoredCount}");
}
finally
{
    try { if (restoreBackup is not null) File.Delete(restoreBackup.Path); } catch { /* 忽略 */ }
    try { Directory.Delete(restoreDir, recursive: true); } catch { /* 忽略 */ }
}
/* ---------------- 整合包更新：来源元数据与无网络分支 ---------------- */

Check("普通实例没有整合包来源", !new Instance { Name = "Plain", Version = "1.20.1" }.HasModpackSource);
Check("Modrinth 整合包有来源",
    new Instance { ModpackSource = "modrinth", ModpackProjectId = "abc" }.HasModpackSource);
Check("CurseForge 整合包有来源",
    new Instance { ModpackSource = "curseforge", ModpackProjectId = "1" }.HasModpackSource);
Check("缺少 project id 不算有来源",
    !new Instance { ModpackSource = "modrinth" }.HasModpackSource);

// 这两个分支不联网：非平台整合包直接返回提示；CurseForge 未配置 Key 直接返回引导。
// AppServices.Initialize 只会在临时数据目录里读写配置，不启动任何联网任务。
AppServices.Initialize();
var noSourceUpdate = await ModpackUpdateService.CheckAsync(new Instance { Name = "Local", Version = "1.20.1" });
Check("本地整合包不检查更新",
    !noSourceUpdate.CanCheck && noSourceUpdate.Message.Contains("不是从", StringComparison.Ordinal), noSourceUpdate.Message);
var noKeyUpdate = await ModpackUpdateService.CheckAsync(
    new Instance { Name = "CF", Version = "1.20.1", ModpackSource = "curseforge", ModpackProjectId = "1" });
Check("CurseForge 无 Key 给出引导",
    !noKeyUpdate.CanCheck && noKeyUpdate.Message.Contains("API Key", StringComparison.Ordinal), noKeyUpdate.Message);

/* ---------------- 服务器 SRV（DoH JSON）解析 ---------------- */

const string srvJson = """
{"Status":0,"Answer":[{"name":"_minecraft._tcp.mcawa.xin.","type":33,"TTL":600,"data":"0 5 24694 x.sjcmc.cn."}]}
""";
var srv = ServerPingService.ParseSrvJson(srvJson);
Check("SRV 解析目标主机", srv?.Target == "x.sjcmc.cn", srv?.Target ?? "(null)");
Check("SRV 解析端口", srv?.Port == 24694, srv?.Port.ToString() ?? "(null)");
Check("SRV 无答案返回 null", ServerPingService.ParseSrvJson("""{"Status":3}""") is null);
Check("SRV 非法 JSON 返回 null", ServerPingService.ParseSrvJson("not json") is null);
Check("SRV 忽略非 SRV 记录", ServerPingService.ParseSrvJson("""{"Answer":[{"type":1,"data":"1.2.3.4"}]}""") is null);
Check("SRV 端口越界返回 null",
    ServerPingService.ParseSrvJson("""{"Answer":[{"type":33,"data":"0 5 70000 example.com."}]}""") is null);

/* ---------------- 游戏语言代码 ---------------- */

var mcLang = LocaleService.MinecraftLanguage();
Check("Minecraft 语言代码格式正确", mcLang.Length >= 4 && mcLang.Contains('_') && mcLang.All(c => char.IsLower(c) || c == '_'), mcLang);

/* ---------------- 第三方（Yggdrasil）皮肤 textures 解析 ---------------- */

string Base64Of(string json) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
var skinValue = Base64Of("""{"timestamp":1700000000000,"profileId":"abc","profileName":"Steve","textures":{"SKIN":{"url":"https://littleskin.cn/textures/skin.png"},"CAPE":{"url":"https://littleskin.cn/textures/cape.png"}}}""");
Check("textures 解析成功", YggdrasilAuth.TryParseTextureValue(skinValue, out var skinUrl, out var capeUrl), "");
CheckEqual("textures 解析 SKIN", "https://littleskin.cn/textures/skin.png", skinUrl ?? "");
CheckEqual("textures 解析 CAPE", "https://littleskin.cn/textures/cape.png", capeUrl ?? "");
// 缺 padding 的 base64（LittleSkin 偶尔不带 =）
var noPadding = skinValue.TrimEnd('=');
Check("textures 容忍缺失 padding", YggdrasilAuth.TryParseTextureValue(noPadding, out var skinNoPad, out _) && skinNoPad == skinUrl);
Check("textures 非法 base64 返回 false", !YggdrasilAuth.TryParseTextureValue("这不是 base64", out _, out _));
Check("textures 非法 JSON 返回 false", !YggdrasilAuth.TryParseTextureValue(Base64Of("not json"), out _, out _));
Check("textures 非 http 地址被忽略",
    !YggdrasilAuth.TryParseTextureValue(Base64Of("""{"textures":{"SKIN":{"url":"ftp://x/y.png"}}}"""), out _, out _));
Check("textures 空字符串返回 false", !YggdrasilAuth.TryParseTextureValue("", out _, out _));

/* ---------------- 模组冲突扫描：嵌套 jar / Forge 依赖 / 损坏判断 ---------------- */

byte[] MakeJar(params (string Name, string Text)[] entries)
{
    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var (name, text) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), System.Text.Encoding.UTF8);
            writer.Write(text);
        }
    }
    return ms.ToArray();
}

var scanRoot = Path.Combine(Path.GetTempPath(), "lcl-scan-" + Guid.NewGuid().ToString("N"));
try
{
    var modsDir = Path.Combine(scanRoot, "mods");
    Directory.CreateDirectory(modsDir);

    // 模拟 Fabric API：外层只有 id=fabric-api，真正的模块在 META-INF/jars 里
    var nestedJar = MakeJar(
        ("fabric.mod.json", """{"id":"nested-module","version":"1.0.0"}"""));
    var outerPath = Path.Combine(modsDir, "fabric-like.jar");
    using (var fs = File.Create(outerPath))
    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
    {
        var modJson = zip.CreateEntry("fabric.mod.json");
        using (var sw = new StreamWriter(modJson.Open(), System.Text.Encoding.UTF8))
            sw.Write("""{"id":"fabric-like","version":"1.0.0","provides":["fabric"]}""");
        var nested = zip.CreateEntry("META-INF/jars/nested-module.jar");
        using var ns = nested.Open();
        ns.Write(nestedJar, 0, nestedJar.Length);
    }
    File.WriteAllBytes(Path.Combine(modsDir, "depends-on-module.jar"), MakeJar(
        ("fabric.mod.json", """{"id":"dependent","version":"1.0.0","depends":{"minecraft":"*","fabricloader":">=0.14","nested-module":"*"}}""")));
    var nestedIssues = ModScanner.Scan(scanRoot);
    Check("冲突扫描：嵌套 jar 内模块算已安装", nestedIssues.Count == 0,
        string.Join(" | ", nestedIssues.Select(i => i.Title)));
    Check("冲突扫描：正常可启动包不误报缺失前置", nestedIssues.All(i => !i.Title.StartsWith("缺少前置")),
        string.Join(" | ", nestedIssues.Select(i => i.Title)));

    // 重复模组仍应报出
    File.Copy(outerPath, Path.Combine(modsDir, "fabric-like-copy.jar"), overwrite: true);
    var duplicateIssues = ModScanner.Scan(scanRoot);
    Check("冲突扫描：重复模组仍报错", duplicateIssues.Any(i => i.Title.StartsWith("重复模组：fabric-like")),
        string.Join(" | ", duplicateIssues.Select(i => i.Title)));
    File.Delete(Path.Combine(modsDir, "fabric-like-copy.jar"));

    // Forge：mandatory 缺省(true) 应报缺失；type=optional 不报
    var forgeRoot = Path.Combine(scanRoot, "forge");
    var forgeMods = Path.Combine(forgeRoot, "mods");
    Directory.CreateDirectory(forgeMods);
    File.WriteAllBytes(Path.Combine(forgeMods, "forge-required.jar"), MakeJar(
        ("META-INF/mods.toml", """
modLoader="javafml"
[[mods]]
modId="forge_required"
displayName="Required Mod"
version="1.0"
[[dependencies.forge_required]]
modId="missing_core"
versionRange="[1,)"
""" )));
    var forgeIssues = ModScanner.Scan(forgeRoot);
    Check("冲突扫描：Forge 缺省 mandatory 缺前置会报", forgeIssues.Any(i => i.Title.Contains("missing_core")),
        string.Join(" | ", forgeIssues.Select(i => i.Title)));
    File.Delete(Path.Combine(forgeMods, "forge-required.jar"));
    File.WriteAllBytes(Path.Combine(forgeMods, "forge-optional.jar"), MakeJar(
        ("META-INF/mods.toml", """
modLoader="javafml"
[[mods]]
modId="forge_optional"
displayName="Optional Mod"
version="1.0"
[[dependencies.forge_optional]]
modId="missing_core"
mandatory=false
""" )));
    var forgeOptionalIssues = ModScanner.Scan(forgeRoot);
    Check("冲突扫描：Forge optional 依赖不误报", forgeOptionalIssues.Count == 0,
        string.Join(" | ", forgeOptionalIssues.Select(i => i.Title)));

    // 损坏文件：只有真的不是 zip 才报；没有模组元数据的普通 jar 不报
    File.WriteAllText(Path.Combine(modsDir, "broken.jar"), "not a zip");
    File.WriteAllBytes(Path.Combine(modsDir, "plain-lib.jar"), MakeJar(("hello.txt", "hi")));
    var damagedIssues = ModScanner.Scan(scanRoot);
    Check("冲突扫描：损坏 jar 报 warn", damagedIssues.Any(i => i.Title == "文件损坏" && i.Detail.Contains("broken.jar")),
        string.Join(" | ", damagedIssues.Select(i => i.Title)));
    Check("冲突扫描：无元数据的普通 jar 不报损坏", damagedIssues.All(i => !i.Detail.Contains("plain-lib.jar")),
        string.Join(" | ", damagedIssues.Select(i => i.Title)));
}
finally
{
    try { Directory.Delete(scanRoot, true); } catch { /* 忽略 */ }
}

/* ---------------- 资源包启用状态（options.txt） ---------------- */

var rpRoot = Path.Combine(Path.GetTempPath(), "lcl-rp-" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(rpRoot);
    var options = Path.Combine(rpRoot, "options.txt");
    File.WriteAllLines(options, new[] { "lang:zh_cn", """resourcePacks:["vanilla"]""", "fov:0.0" }, new System.Text.UTF8Encoding(false));

    var (enableOk, enableError) = ResourcePackOptionsService.SetEnabled(options, "测试资源包.zip", true);
    Check("资源包启用：写入成功", enableOk, enableError);
    var (enabledNames, readError) = ResourcePackOptionsService.ReadEnabled(options);
    Check("资源包启用：读取到本地资源包", enabledNames.Contains("测试资源包.zip"), readError + " / " + string.Join(",", enabledNames));
    var lines = File.ReadAllLines(options);
    Check("资源包启用：保留其它选项与内置包", lines.Contains("lang:zh_cn") && lines.Contains("fov:0.0")
        && lines.Any(line => line.StartsWith("resourcePacks:") && line.Contains("\"vanilla\"")),
        string.Join(" | ", lines));

    var (disableOk, disableError) = ResourcePackOptionsService.SetEnabled(options, "测试资源包.zip", false);
    Check("资源包禁用：移除成功", disableOk, disableError);
    Check("资源包禁用：列表不再包含", !ResourcePackOptionsService.ReadEnabled(options).Enabled.Contains("测试资源包.zip"));

    // 资源包更新：文件名变化时启用项在原地跟着改名，其它顺序不变；未启用 / 非法名保持安全。
    File.WriteAllLines(options, new[] { "lang:zh_cn", """resourcePacks:["vanilla","file/旧包.zip","file/其它.zip"]""", "fov:0.0" }, new System.Text.UTF8Encoding(false));
    var (renameOk, renameError) = ResourcePackOptionsService.RenameEnabled(options, "旧包.zip", "新包.zip");
    Check("资源包重命名：写入成功", renameOk, renameError);
    var renameLine = File.ReadAllLines(options).First(line => line.StartsWith("resourcePacks:", StringComparison.Ordinal));
    Check("资源包重命名：替换为新文件名", renameLine.Contains("\"file/新包.zip\"") && !renameLine.Contains("\"file/旧包.zip\""), renameLine);
    Check("资源包重命名：保留内置包与其它顺序",
        renameLine.IndexOf("\"vanilla\"", StringComparison.Ordinal) < renameLine.IndexOf("\"file/新包.zip\"", StringComparison.Ordinal)
        && renameLine.IndexOf("\"file/新包.zip\"", StringComparison.Ordinal) < renameLine.IndexOf("\"file/其它.zip\"", StringComparison.Ordinal), renameLine);
    var beforeNoOp = File.ReadAllText(options);
    var (noOpOk, noOpError) = ResourcePackOptionsService.RenameEnabled(options, "未启用.zip", "任意.zip");
    Check("资源包重命名：未启用包 no-op 成功且不改文件", noOpOk && noOpError.Length == 0 && File.ReadAllText(options) == beforeNoOp);
    var (badNameOk, badNameError) = ResourcePackOptionsService.RenameEnabled(options, "新包.zip", "../逃逸.zip");
    Check("资源包重命名：拒绝带路径的名称", !badNameOk && badNameError.Length > 0 && File.ReadAllText(options) == beforeNoOp);
    File.WriteAllLines(options, new[] { """resourcePacks:["file/A.zip","file/B.zip"]""" }, new System.Text.UTF8Encoding(false));
    ResourcePackOptionsService.RenameEnabled(options, "A.zip", "B.zip");
    var dedupLine = File.ReadAllLines(options).First(line => line.StartsWith("resourcePacks:", StringComparison.Ordinal));
    Check("资源包重命名：目标名已存在时去重",
        !dedupLine.Contains("\"file/A.zip\"") && dedupLine.Split("file/B.zip").Length - 1 == 1, dedupLine);

    File.WriteAllText(options, "resourcePacks:not-json");
    var (badOk, badError) = ResourcePackOptionsService.SetEnabled(options, "x.zip", true);
    Check("资源包启用：损坏的 resourcePacks 保持原样", !badOk && badError.Length > 0, badError);
    Check("资源包启用：受损文件内容未改写", File.ReadAllText(options) == "resourcePacks:not-json");
}
finally
{
    try { Directory.Delete(rpRoot, true); } catch { /* 忽略 */ }
}

/* ---------------- 版本展示名去重 ---------------- */

CheckEqual("版本展示名：名称已包含版本与加载器时不重复",
    "26.4 Fabric",
    PageUi.InstanceDisplayName(new Instance { Name = "26.4 Fabric", Version = "26.4", Loader = "fabric" }));
CheckEqual("版本展示名：缺少版本与加载器时补全",
    "我的世界 · 1.20.1 · Forge",
    PageUi.InstanceDisplayName(new Instance { Name = "我的世界", Version = "1.20.1", Loader = "forge" }));

/* ---------------- 主页设置迁移 ---------------- */

var homeSettings = new Settings { HomeShowCurrentInstance = false };
Check("主页设置迁移：旧开关关闭时 Hero 保持关闭", homeSettings.MigrateHomeHeroSwitch() && !homeSettings.HomeShowHero);
Check("主页设置迁移：迁移后标记完成且不重复执行", !homeSettings.MigrateHomeHeroSwitch() && homeSettings.HomeHeroMigrated);
var defaultHomeSettings = new Settings();
defaultHomeSettings.MigrateHomeHeroSwitch();
Check("主页设置默认：Hero 与统计条默认显示", defaultHomeSettings.HomeShowHero && defaultHomeSettings.HomeShowStats);

/* ---------------- 本地资源包 / 光影更新模型 ---------------- */

var sameNameUpdate = new ModrinthClient.ModUpdate
{
    FilePath = Path.Combine("mods", "demo.zip"),
    Version = "2.0",
    DownloadFileName = "demo.zip",
};
Check("本地包更新：同名时目标文件回退原文件名", sameNameUpdate.TargetFileName == "demo.zip");
Check("本地包更新：同名时不显示改名提示", sameNameUpdate.RenameHint.Length == 0, sameNameUpdate.RenameHint);
var renamedUpdate = new ModrinthClient.ModUpdate
{
    FilePath = Path.Combine("resourcepacks", "Demo 1.0.zip"),
    Version = "2.0",
    DownloadFileName = "Demo 2.0.zip",
};
Check("本地包更新：新文件名不同时给出目标名", renamedUpdate.TargetFileName == "Demo 2.0.zip");
Check("本地包更新：改名提示包含新文件名", renamedUpdate.RenameHint.Contains("Demo 2.0.zip", StringComparison.Ordinal), renamedUpdate.RenameHint);
var packClient = new ModrinthClient();
var emptyPackUpdates = packClient.CheckLocalPackUpdatesAsync(Array.Empty<string>(), "1.21.4").GetAwaiter().GetResult();
Check("本地包更新：空文件列表直接返回空结果", emptyPackUpdates.Count == 0);

/* ---------------- 世界管理增强（搜索 / 重命名 / 复制 / 导出） ---------------- */

Check("存档搜索：按名称匹配", GamesView.MatchesSaveQuery("生存世界", "测试 Fabric", @"C:\saves\生存世界", "生存"));
Check("存档搜索：按版本匹配", GamesView.MatchesSaveQuery("生存世界", "测试 Fabric", @"C:\saves\生存世界", "fabric"));
Check("存档搜索：按路径匹配", GamesView.MatchesSaveQuery("生存世界", "测试 Fabric", @"D:\worlds\生存世界", "worlds"));
Check("存档搜索：空关键词匹配全部", GamesView.MatchesSaveQuery("生存世界", "测试 Fabric", @"C:\saves\生存世界", "  "));
Check("存档搜索：不匹配返回 false", !GamesView.MatchesSaveQuery("生存世界", "测试 Fabric", @"C:\saves\生存世界", "创造"));
Check("存档保留名：CON 被识别", GamesView.IsReservedSaveName("CON"));
Check("存档保留名：nul.txt 被识别", GamesView.IsReservedSaveName("nul.txt"));
Check("存档保留名：普通名称放行", !GamesView.IsReservedSaveName("生存世界"));
CheckEqual("存档副本命名：第一份", "生存世界 - 副本", GamesView.DuplicateSaveName("生存世界", 1));
CheckEqual("存档副本命名：第二份", "生存世界 - 副本 (2)", GamesView.DuplicateSaveName("生存世界", 2));

var saveTestRoot = Path.Combine(Path.GetTempPath(), "lcl-savetest-" + Guid.NewGuid().ToString("N"));
try
{
    var savesDir = Path.Combine(saveTestRoot, "saves");
    var oldWorld = Path.Combine(savesDir, "World");
    Directory.CreateDirectory(Path.Combine(oldWorld, "region"));
    File.WriteAllText(Path.Combine(oldWorld, "level.dat"), "level-data");
    File.WriteAllText(Path.Combine(oldWorld, "region", "r.0.0.mca"), "region-data");

    // 校验：合法、非法字符、保留名、同名、已存在、仅大小写变化
    var error = GamesView.ValidateSaveName("新的世界", oldWorld, out var newTarget, out var caseOnly);
    Check("存档重命名：合法名称通过", error is null && newTarget.EndsWith("新的世界", StringComparison.Ordinal) && !caseOnly, error ?? "null");
    Check("存档重命名：空名称拒绝", GamesView.ValidateSaveName("   ", oldWorld, out _, out _) is not null);
    Check("存档重命名：非法字符拒绝", GamesView.ValidateSaveName("a/b", oldWorld, out _, out _) is not null);
    Check("存档重命名：尾部点拒绝", GamesView.ValidateSaveName("世界.", oldWorld, out _, out _) is not null);
    Check("存档重命名：保留名拒绝", GamesView.ValidateSaveName("CON", oldWorld, out _, out _) is not null);
    Check("存档重命名：同名提示未变化", GamesView.ValidateSaveName("World", oldWorld, out _, out _) is not null);
    Directory.CreateDirectory(Path.Combine(savesDir, "已存在"));
    Check("存档重命名：目标已存在拒绝", GamesView.ValidateSaveName("已存在", oldWorld, out _, out _) is not null);
    var caseError = GamesView.ValidateSaveName("world", oldWorld, out var caseTarget, out var caseFlag);
    Check("存档重命名：仅大小写变化放行", caseError is null && caseFlag && caseTarget.EndsWith("world", StringComparison.Ordinal), caseError ?? "null");

    // 路径同步：收藏 / 隐藏列表更新并去重
    var paths = new List<string> { oldWorld, Path.Combine(savesDir, "其它"), oldWorld, caseTarget };
    var replacedPaths = GamesView.ReplacePathInList(paths, oldWorld, caseTarget);
    Check("存档重命名：收藏/隐藏路径同步", replacedPaths == 3 && paths.Count == 2
        && paths.Contains(caseTarget, StringComparer.OrdinalIgnoreCase) && paths.Contains(Path.Combine(savesDir, "其它")),
        string.Join(" | ", paths));
    Check("存档重命名：同步后新路径只保留一条", paths.Count(p => string.Equals(p, caseTarget, StringComparison.OrdinalIgnoreCase)) == 1, string.Join(" | ", paths));

    // 仅大小写重命名：先改到临时目录再改目标，内容保留
    GamesView.MoveSaveDirectory(oldWorld, caseTarget, caseOnlyChange: true);
    var worldDirs = Directory.EnumerateDirectories(savesDir, "*", SearchOption.TopDirectoryOnly)
        .Where(dir => string.Equals(Path.GetFileName(dir), "world", StringComparison.OrdinalIgnoreCase)).ToList();
    Check("存档重命名：仅大小写变化后目录与内容存在",
        Directory.Exists(caseTarget) && File.Exists(Path.Combine(caseTarget, "level.dat"))
        && worldDirs.Count == 1 && string.Equals(Path.GetFileName(worldDirs[0]), "world", StringComparison.Ordinal)
        && !Directory.EnumerateDirectories(savesDir, ".lcl-rename-*").Any());

    // 复制：生成「原名 - 副本」，内容完整，源不受影响
    var copyTarget = GamesView.ResolveDuplicateTargetDir(savesDir, "world");
    Check("存档复制：副本目录名", Path.GetFileName(copyTarget) == "world - 副本", copyTarget);
    var skipped = GamesView.CopySaveDirectory(caseTarget, copyTarget);
    Check("存档复制：文件完整且无跳过",
        skipped == 0 && File.ReadAllText(Path.Combine(copyTarget, "region", "r.0.0.mca")) == "region-data"
        && File.Exists(Path.Combine(caseTarget, "level.dat")));
    var secondCopy = GamesView.ResolveDuplicateTargetDir(savesDir, "world");
    CheckEqual("存档复制：第二份副本名", "world - 副本 (2)", Path.GetFileName(secondCopy));

    // 导出 zip：level.dat 在根，可再用现有导入逻辑读取
    var exportZip = Path.Combine(saveTestRoot, "导出世界.zip");
    var (exportedFiles, exportSkipped) = GamesView.ExportSaveToZip(caseTarget, exportZip);
    using (var zip = ZipFile.OpenRead(exportZip))
    {
        Check("存档导出：zip 根目录包含 level.dat",
            exportedFiles == 2 && exportSkipped == 0 && zip.Entries.Any(e => e.FullName == "level.dat"));
    }
    var insideExportRejected = false;
    try { GamesView.ExportSaveToZip(caseTarget, Path.Combine(caseTarget, "out.zip")); }
    catch (Exception) { insideExportRejected = true; }
    Check("存档导出：拒绝导出到存档目录内部", insideExportRejected);
}
finally
{
    try { Directory.Delete(saveTestRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 光影前置检测与版本选择 ---------------- */

Check("光影前置：iris.jar 为启用 jar", ShaderPrerequisiteService.IsActiveJarName("iris.jar"));
Check("光影前置：大写扩展名也算 jar", ShaderPrerequisiteService.IsActiveJarName("IRIS.JAR"));
Check("光影前置：.disabled 不算启用", !ShaderPrerequisiteService.IsActiveJarName("iris.jar.disabled"));
Check("光影前置：非 jar 不算", !ShaderPrerequisiteService.IsActiveJarName("iris.txt"));
Check("光影前置：识别 Iris", ShaderPrerequisiteService.IsIrisJar("iris-fabric-1.8.0.jar"));
Check("光影前置：Sodium 须以 sodium 开头", ShaderPrerequisiteService.IsSodiumJar("sodium-fabric-0.6.0.jar")
    && !ShaderPrerequisiteService.IsSodiumJar("extrasodium-1.0.jar"));
Check("光影前置：识别 Fabric API", ShaderPrerequisiteService.IsFabricApiJar("fabric-api-0.100.0.jar")
    && ShaderPrerequisiteService.IsFabricApiJar("fabric_api-0.100.jar"));
Check("光影前置：识别 OptiFine", ShaderPrerequisiteService.IsOptiFineJar("OptiFine_1.21.4_HD_U_J1.jar"));

var shaderTestRoot = Path.Combine(Path.GetTempPath(), "lcl-shadertest-" + Guid.NewGuid().ToString("N"));
try
{
    var modsDir = Path.Combine(shaderTestRoot, "mods");
    Directory.CreateDirectory(modsDir);
    var fabricEmpty = ShaderPrerequisiteService.Detect(shaderTestRoot, "fabric", "1.21.4");
    Check("光影前置：Fabric 缺三项时可自动安装",
        fabricEmpty.AutoInstallSupported && fabricEmpty.MissingAutoInstall.Count == 3 && !fabricEmpty.IsReady
        && fabricEmpty.StateText == "缺少 3 项", fabricEmpty.StateText);
    Check("光影前置：Fabric 缺失项顺序 Iris→Sodium→Fabric API",
        string.Join(",", fabricEmpty.MissingAutoInstall.Select(i => i.Key)) == "iris,sodium,fabric-api",
        string.Join(",", fabricEmpty.MissingAutoInstall.Select(i => i.Key)));
    Check("光影前置：Fabric 缺失项为必需红标", fabricEmpty.Items.All(i => i.Required && !i.Installed));

    File.WriteAllText(Path.Combine(modsDir, "iris-fabric-1.8.0.jar"), "x");
    File.WriteAllText(Path.Combine(modsDir, "sodium-fabric-0.6.0.jar"), "x");
    File.WriteAllText(Path.Combine(modsDir, "iris-old.jar.disabled"), "x");
    var fabricTwo = ShaderPrerequisiteService.Detect(shaderTestRoot, "fabric", "1.21.4");
    Check("光影前置：已装 Iris + Sodium，仅缺 Fabric API",
        !fabricTwo.IsReady && fabricTwo.MissingAutoInstall.Count == 1 && fabricTwo.MissingAutoInstall[0].Key == "fabric-api",
        string.Join(",", fabricTwo.MissingAutoInstall.Select(i => i.Key)));
    Check("光影前置：禁用文件不参与检测", ShaderPrerequisiteService.CountModJars(shaderTestRoot) == 2);

    File.WriteAllText(Path.Combine(modsDir, "fabric-api-0.100.0.jar"), "x");
    var fabricReady = ShaderPrerequisiteService.Detect(shaderTestRoot, "fabric", "1.21.4");
    Check("光影前置：Fabric 三项齐全即就绪",
        fabricReady.IsReady && fabricReady.MissingAutoInstall.Count == 0 && fabricReady.StateText == "前置齐全", fabricReady.StateText);
    Check("光影前置：读取启用 jar 排序", ShaderPrerequisiteService.ReadActiveJarNames(shaderTestRoot).SequenceEqual(
        new[] { "fabric-api-0.100.0.jar", "iris-fabric-1.8.0.jar", "sodium-fabric-0.6.0.jar" }));

    var emptyShaderDir = Path.Combine(shaderTestRoot, "empty-instance");
    Directory.CreateDirectory(Path.Combine(emptyShaderDir, "mods"));
    var forgeReport = ShaderPrerequisiteService.Detect(emptyShaderDir, "forge", "1.21.4");
    Check("光影前置：Forge 不自动安装且需引导", !forgeReport.AutoInstallSupported && !forgeReport.IsReady
        && forgeReport.Items.Any(i => i.Key == "optifine"));
    var neoforgeReport = ShaderPrerequisiteService.Detect(emptyShaderDir, "neoforge", "1.21.4");
    Check("光影前置：NeoForge 不自动安装", !neoforgeReport.AutoInstallSupported && !neoforgeReport.IsReady);
    var vanillaReport = ShaderPrerequisiteService.Detect(emptyShaderDir, "vanilla", "1.21.4");
    Check("光影前置：原版需先装加载器", !vanillaReport.AutoInstallSupported && !vanillaReport.IsReady
        && vanillaReport.StateText.Contains("加载器", StringComparison.Ordinal), vanillaReport.StateText);
    var optifineReport = ShaderPrerequisiteService.Detect(shaderTestRoot, "optifine", "1.21.4");
    Check("光影前置：OptiFine 加载器视为已就绪", optifineReport.IsReady
        && optifineReport.Items.First(i => i.Key == "optifine").Installed, optifineReport.StateText);

    Check("光影前置：Fabric 查询加载器", ShaderPrerequisiteService.CandidateLoaders("fabric", "iris").SequenceEqual(new[] { "fabric" }));
    Check("光影前置：Quilt 项目先 quilt 后 fabric", ShaderPrerequisiteService.CandidateLoaders("quilt", "iris").SequenceEqual(new[] { "quilt", "fabric" }));
    Check("光影前置：Quilt 的 Fabric API 先 fabric", ShaderPrerequisiteService.CandidateLoaders("quilt", "fabric-api").SequenceEqual(new[] { "fabric", "quilt" }));
    Check("光影前置：Forge 不返回自动安装加载器", ShaderPrerequisiteService.CandidateLoaders("forge", "iris").Count == 0);

    ResourceVersion V(string type, string date, string url = "https://example.com/a.jar")
        => new() { VersionId = Guid.NewGuid().ToString("N")[..8], VersionNumber = type + "-" + date, VersionType = type, DownloadUrl = url, DatePublished = date };
    var releaseOld = V("release", "2025-01-01T00:00:00Z");
    var releaseNew = V("release", "2026-01-01T00:00:00Z");
    var betaNewer = V("beta", "2026-06-01T00:00:00Z");
    var betaOld = V("beta", "2025-06-01T00:00:00Z");
    Check("光影前置：优先选最新 release",
        ReferenceEquals(ShaderPrerequisiteService.SelectLatestInstallableVersion(new[] { betaNewer, releaseOld, releaseNew }), releaseNew));
    Check("光影前置：无 release 回退到最新 beta",
        ReferenceEquals(ShaderPrerequisiteService.SelectLatestInstallableVersion(new[] { betaOld, betaNewer }), betaNewer));
    Check("光影前置：过滤空下载地址",
        ShaderPrerequisiteService.SelectLatestInstallableVersion(new[] { V("beta", "2026-02-01T00:00:00Z", ""), releaseOld }) == releaseOld);
    var noDateFirst = V("release", "");
    Check("光影前置：无日期保持列表顺序",
        ReferenceEquals(ShaderPrerequisiteService.SelectLatestInstallableVersion(new[] { noDateFirst, V("release", "") }), noDateFirst));
    Check("光影前置：空列表返回 null", ShaderPrerequisiteService.SelectLatestInstallableVersion(Array.Empty<ResourceVersion>()) is null);
}
finally
{
    try { Directory.Delete(shaderTestRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 世界数据包管理 ---------------- */

var dpRoot = Path.Combine(Path.GetTempPath(), "lcl-dptest-" + Guid.NewGuid().ToString("N"));
try
{
    var worldDir = Path.Combine(dpRoot, "world");
    var worldDp = WorldDatapackService.DatapacksDir(worldDir);
    var instDir = Path.Combine(dpRoot, "instance");
    var poolDir = WorldDatapackService.DatapacksDir(instDir);
    Directory.CreateDirectory(worldDp);
    Directory.CreateDirectory(poolDir);
    Directory.CreateDirectory(Path.Combine(worldDp, "FolderPack"));
    File.WriteAllText(Path.Combine(worldDp, "FolderPack", "pack.mcmeta"), "{}");
    File.WriteAllText(Path.Combine(worldDp, "a.zip"), "world-a");
    File.WriteAllText(Path.Combine(worldDp, "notes.txt"), "ignore");
    File.WriteAllText(Path.Combine(poolDir, "a.zip"), "pool-a");
    File.WriteAllText(Path.Combine(poolDir, "pool.zip"), "pool-only");
    Directory.CreateDirectory(Path.Combine(poolDir, "PoolFolder"));
    File.WriteAllText(Path.Combine(poolDir, "PoolFolder", "data.json"), "{}");

    Check("数据包路径：根目录拼接", WorldDatapackService.DatapacksDir(worldDir).EndsWith("datapacks", StringComparison.OrdinalIgnoreCase));
    Check("数据包路径：合法顶层名", WorldDatapackService.SafeTargetPath(worldDp, "new.zip") is not null);
    Check("数据包路径：拒绝 ../ 越界", WorldDatapackService.SafeTargetPath(worldDp, "../evil.zip") is null);
    Check("数据包路径：拒绝子目录分隔符", WorldDatapackService.SafeTargetPath(worldDp, "sub/new.zip") is null);
    Check("数据包路径：拒绝保留名", WorldDatapackService.SafeTargetPath(worldDp, "CON.zip") is null);
    Check("数据包路径：拒绝 . 与 ..", WorldDatapackService.SafeTargetPath(worldDp, "..") is null);
    Check("数据包删除：拒绝目录外路径",
        !WorldDatapackService.DeleteDatapack(worldDp, Path.Combine(poolDir, "pool.zip"), out _));

    var scan = WorldDatapackService.ScanDatapacks(worldDp);
    Check("数据包扫描：识别 zip 与文件夹并忽略杂项",
        scan.DirExists && scan.Items.Count == 2
        && scan.Items.Any(i => i.Name == "a.zip" && !i.IsDirectory)
        && scan.Items.Any(i => i.Name == "FolderPack" && i.IsDirectory),
        string.Join(",", scan.Items.Select(i => i.Name)));
    Check("数据包扫描：目录缺失不抛异常",
        WorldDatapackService.ScanDatapacks(Path.Combine(dpRoot, "missing")).Items.Count == 0);
    CheckEqual("数据包唯一名：zip 冲突加序号", "a (2).zip", WorldDatapackService.UniqueTargetName(worldDp, "a.zip"));
    CheckEqual("数据包唯一名：文件夹冲突加序号", "FolderPack (2)", WorldDatapackService.UniqueTargetName(worldDp, "FolderPack"));
    CheckEqual("数据包文件名清洗：非法字符", "a_b.zip", WorldDatapackService.SafeUpdateFileName("a*b.zip", "old.zip"));
    CheckEqual("数据包文件名清洗：非 zip 回退旧名", "old.zip", WorldDatapackService.SafeUpdateFileName("new.jar", "old.zip"));

    // 版本池：排除世界已有同名项，导入只复制不删池文件
    var pool = WorldDatapackService.ScanPoolDatapacks(worldDp, poolDir);
    Check("数据包池：排除世界已有同名项", pool.Items.Count == 2 && pool.Items.All(i => i.Name != "a.zip"),
        string.Join(",", pool.Items.Select(i => i.Name)));
    var poolItems = pool.Items.ToList();
    var poolImport = WorldDatapackService.ImportPoolItems(worldDp, poolDir, poolItems);
    Check("数据包池：导入 zip 与文件夹", poolImport.Imported == 2 && poolImport.Failed == 0
        && File.Exists(Path.Combine(worldDp, "pool.zip"))
        && File.Exists(Path.Combine(worldDp, "PoolFolder", "data.json")),
        $"imported={poolImport.Imported} failed={poolImport.Failed} {string.Join(",", poolImport.Errors)}");
    Check("数据包池：导入不删除池文件", File.Exists(Path.Combine(poolDir, "pool.zip")) && File.Exists(Path.Combine(poolDir, "a.zip")));
    Check("数据包池：导入后池列表清空", WorldDatapackService.ScanPoolDatapacks(worldDp, poolDir).Items.Count == 0);
    var poolImportAgain = WorldDatapackService.ImportPoolItems(worldDp, poolDir, poolItems);
    Check("数据包池：重复导入被跳过", poolImportAgain.Imported == 0 && poolImportAgain.Failed == 0, $"imported={poolImportAgain.Imported}");

    // 本地导入：同名同内容跳过，同名不同内容加序号
    var importSourceDir = Path.Combine(dpRoot, "downloads");
    Directory.CreateDirectory(importSourceDir);
    var srcSame = Path.Combine(importSourceDir, "pool.zip");
    File.Copy(Path.Combine(worldDp, "pool.zip"), srcSame);
    var srcDiff = Path.Combine(importSourceDir, "new.zip");
    File.WriteAllText(srcDiff, "new-pack");
    File.WriteAllText(Path.Combine(importSourceDir, "new (2).zip"), "new-pack-copy");
    var localImport = WorldDatapackService.ImportLocalZips(worldDp, new[] { srcSame, srcDiff, srcDiff });
    Check("数据包本地导入：同内容跳过、同名不同内容加序号",
        localImport.Imported >= 1 && localImport.Skipped >= 1
        && File.Exists(Path.Combine(worldDp, "new.zip"))
        && WorldDatapackService.SameFileContent(srcSame, Path.Combine(worldDp, "pool.zip")),
        $"imported={localImport.Imported} skipped={localImport.Skipped} failed={localImport.Failed}");
    Check("数据包本地导入：非 zip 失败", WorldDatapackService.ImportLocalZips(worldDp, new[] { Path.Combine(importSourceDir, "missing.zip") }).Failed == 1);

    // 更新目标校验：同名可替换、异名新目标、冲突拒绝、越界拒绝
    var oldZip = Path.Combine(worldDp, "a.zip");
    var sameTarget = WorldDatapackService.ResolveUpdateTarget(worldDp, oldZip, "a.zip");
    Check("数据包更新：同名目标允许", sameTarget.Ok && string.Equals(Path.GetFullPath(sameTarget.TargetPath), Path.GetFullPath(oldZip), StringComparison.OrdinalIgnoreCase));
    var renamedTarget = WorldDatapackService.ResolveUpdateTarget(worldDp, oldZip, "a-v2.zip");
    Check("数据包更新：异名目标落到新文件", renamedTarget.Ok && renamedTarget.TargetName == "a-v2.zip");
    var conflictTarget = WorldDatapackService.ResolveUpdateTarget(worldDp, oldZip, "pool.zip");
    Check("数据包更新：新名被其它文件占用时拒绝", !conflictTarget.Ok);
    Check("数据包更新：非法新名拒绝", !WorldDatapackService.ResolveUpdateTarget(worldDp, oldZip, "../a.zip").Ok);
    Check("数据包更新：旧文件不在 datapacks 拒绝", !WorldDatapackService.ResolveUpdateTarget(worldDp, Path.Combine(poolDir, "a.zip"), "a.zip").Ok);

    // 删除：仅删除世界 datapacks 顶层项
    var deleteOk = WorldDatapackService.DeleteDatapack(worldDp, oldZip, out var deleteError);
    Check("数据包删除：删除世界顶层 zip", deleteOk && !File.Exists(oldZip) && deleteError.Length == 0, deleteError);
    var deleteFolderOk = WorldDatapackService.DeleteDatapack(worldDp, Path.Combine(worldDp, "FolderPack"), out _);
    Check("数据包删除：删除世界顶层文件夹", deleteFolderOk && !Directory.Exists(Path.Combine(worldDp, "FolderPack")));
}
finally
{
    try { Directory.Delete(dpRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 日志分享上传解析 ---------------- */

var shareOk = LogShareService.ParseUploadResponse("""{"success":true,"url":"https://mclo.gs/AbCdEf"}""");
Check("日志分享：解析成功响应", shareOk.Ok && shareOk.Url == "https://mclo.gs/AbCdEf", shareOk.Error);
var shareBadHost = LogShareService.ParseUploadResponse("""{"success":true,"url":"https://evil.example/AbCdEf"}""");
Check("日志分享：拒绝非 mclo.gs 链接", !shareBadHost.Ok && shareBadHost.Error.Length > 0);
var shareHttp = LogShareService.ParseUploadResponse("""{"success":true,"url":"http://mclo.gs/AbCdEf"}""");
Check("日志分享：拒绝非 https 链接", !shareHttp.Ok);
var shareFail = LogShareService.ParseUploadResponse("""{"success":false,"error":"Rate limited"}""");
Check("日志分享：保留服务端错误原因", !shareFail.Ok && shareFail.Error.Contains("Rate limited", StringComparison.Ordinal), shareFail.Error);
var shareInvalid = LogShareService.ParseUploadResponse("not-json");
Check("日志分享：非法 JSON 给出可读错误", !shareInvalid.Ok && shareInvalid.Error.Length > 0);
var tooLarge = LogShareService.UploadAsync(new string('x', LogShareService.MaxContentBytes + 1)).GetAwaiter().GetResult();
Check("日志分享：超过大小上限时不发请求", !tooLarge.Ok && tooLarge.Error.Contains("过大", StringComparison.Ordinal), tooLarge.Error);

/* ---------------- 陶瓦房间码与邀请 ---------------- */

static int TerracottaRoomValueMod7(string code)
{
    // 独立按官方文档校验：U/ 后 16 位，字母表 0-9A-HJ-NP-Z，小端 34 进制。
    const string alphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    var body = code[2..].Replace("-", "");
    long value = 0, place = 1;
    foreach (var ch in body)
    {
        value = (value + alphabet.IndexOf(ch) * place) % 7;
        place = place * 34 % 7;
    }
    return (int)value;
}

var officialRoom = "U/YNZE-U61D-2206-HXRG";
Check("陶瓦房间码：官方示例合法", TerracottaRoomCode.IsValid(officialRoom));
Check("陶瓦房间码：官方示例校验和", TerracottaRoomValueMod7(officialRoom) == 0);
var generatedRooms = Enumerable.Range(0, 300).Select(_ => TerracottaRoomCode.Generate()).ToList();
Check("陶瓦房间码：生成格式与校验和", generatedRooms.All(code =>
    TerracottaRoomCode.IsValid(code)
    && code.StartsWith("U/", StringComparison.Ordinal)
    && code.Length == 21
    && TerracottaRoomValueMod7(code) == 0));
Check("陶瓦房间码：生成结果不重复", generatedRooms.Distinct(StringComparer.Ordinal).Count() == generatedRooms.Count);
Check("陶瓦房间码：拒绝非法前缀", !TerracottaRoomCode.IsValid("X/YNZE-U61D-2206-HXRG"));
Check("陶瓦房间码：拒绝 I/O 字符", !TerracottaRoomCode.IsValid("U/INZE-U61D-2206-HXRG"));
Check("陶瓦房间码：拒绝错误校验位", !TerracottaRoomCode.IsValid("U/YNZE-U61D-2206-HXRH"));
Check("陶瓦房间码：拒绝错误长度", !TerracottaRoomCode.IsValid("U/YNZE-U61D-2206"));
CheckEqual("陶瓦房间码：宽松规范化", officialRoom, TerracottaRoomCode.Normalize("ynze u61d 2206 hxrg") ?? "");
Check("陶瓦房间码：非法输入规范化为 null", TerracottaRoomCode.Normalize("not-a-room") is null);

var invite = GamesView.BuildTerracottaInviteText(officialRoom, "1.21.4 · Fabric", "192.168.1.20:25565", roomReady: true);
Check("陶瓦邀请：包含房间码与版本", invite.Contains(officialRoom, StringComparison.Ordinal) && invite.Contains("1.21.4 · Fabric", StringComparison.Ordinal));
Check("陶瓦邀请：包含 PCL2 / HMCL / Lively Craft 加入说明", invite.Contains("PCL2 / HMCL", StringComparison.Ordinal) && invite.Contains("Lively Craft", StringComparison.Ordinal));
Check("陶瓦邀请：就绪状态与局域网备用地址", invite.Contains("房主已开好房", StringComparison.Ordinal) && invite.Contains("192.168.1.20:25565", StringComparison.Ordinal));
var invitePending = GamesView.BuildTerracottaInviteText(officialRoom, "1.21.4 · Fabric", null, roomReady: false);
Check("陶瓦邀请：未就绪提示且不写局域网地址", invitePending.Contains("等待房主开好房", StringComparison.Ordinal) && !invitePending.Contains("备用地址", StringComparison.Ordinal));

var savedPort = Environment.GetEnvironmentVariable("LCL_TERRACOTTA_PORT");
try
{
    Environment.SetEnvironmentVariable("LCL_TERRACOTTA_PORT", "41234");
    Check("陶瓦端口：QA 环境变量覆盖", TerracottaBridge.ReadPort() == 41234);
    Environment.SetEnvironmentVariable("LCL_TERRACOTTA_PORT", "off");
    Check("陶瓦端口：QA 非法值视为未运行", TerracottaBridge.ReadPort() is null);
}
finally
{
    Environment.SetEnvironmentVariable("LCL_TERRACOTTA_PORT", savedPort);
}
var badHost = TerracottaBridge.StartHostingAsync(1, "not-a-room").GetAwaiter().GetResult();
Check("陶瓦开房：非法房间码不发请求", !badHost);

/* ---------------- 第三方皮肤/披风来源 ---------------- */

string cachePath = Path.Combine(Path.GetTempPath(), "lcl-checks-" + Guid.NewGuid().ToString("N"), "skins", "remote-0123456789abcdef.png");
var thirdParty = new Account
{
    Type = "thirdparty",
    Name = "Third",
    SkinPath = cachePath,
    AvatarPath = "https://example.invalid/textures/skin.png",
    CapePath = cachePath.Replace("remote-0123456789abcdef", "remote-fedcba9876543210"),
};
Check("第三方皮肤：缓存路径识别为第三方已缓存", AccountSkins.ClassifySkinSource(thirdParty) == AccountSkins.AccountTextureKind.ThirdPartyCached);
Check("第三方披风：缓存路径识别为第三方已缓存", AccountSkins.ClassifyCapeSource(thirdParty) == AccountSkins.AccountTextureKind.ThirdPartyCached);
CheckEqual("第三方皮肤：徽标文案", "皮肤：第三方账户（已缓存）", AccountSkins.DescribeSkinSource(thirdParty));
CheckEqual("第三方披风：徽标文案", "披风：第三方账户（已缓存）", AccountSkins.DescribeCapeSource(thirdParty));
Check("第三方披风：地址文案不称本地文件", !AccountSkins.DescribeCapeAddress(thirdParty).Contains("本地", StringComparison.Ordinal)
    && AccountSkins.DescribeCapeAddress(thirdParty).Contains("第三方披风缓存", StringComparison.Ordinal), AccountSkins.DescribeCapeAddress(thirdParty));
Check("第三方皮肤/披风：提示不含本地皮肤/本地文件", !AccountSkins.DescribeSkinToolTip(thirdParty).Contains("本地皮肤", StringComparison.Ordinal)
    && !AccountSkins.DescribeCapeToolTip(thirdParty).Contains("本地文件", StringComparison.Ordinal));
var thirdPending = new Account { Type = "thirdparty", SkinPath = "https://example.invalid/textures/pending.png" };
Check("第三方皮肤：未缓存远程地址显示待下载", AccountSkins.ClassifySkinSource(thirdPending) == AccountSkins.AccountTextureKind.ThirdPartyPending);
var thirdLegacy = new Account { Type = "thirdparty", SkinPath = Path.Combine(Path.GetTempPath(), "lcl-legacy-skin.png") };
Check("第三方皮肤：旧本地覆盖识别为旧皮肤", AccountSkins.ClassifySkinSource(thirdLegacy) == AccountSkins.AccountTextureKind.ThirdPartyLocal);
Check("第三方皮肤：旧皮肤文案不含本地", !AccountSkins.DescribeSkinSource(thirdLegacy).Contains("本地", StringComparison.Ordinal));
var remoteSkin = "https://example.invalid/textures/same.png";
var sameRemote = new Account { Type = "thirdparty", SkinPath = remoteSkin, AvatarPath = remoteSkin };
var cachedSkin = Path.Combine(Path.GetTempPath(), "skins", "remote-aaaaaaaaaaaaaaaa.png");
CheckEqual("第三方头像：同源远程 URL 跟随缓存", cachedSkin, AccountSkins.SyncedAvatarPath(sameRemote, remoteSkin, cachedSkin) ?? "");
var legacyAvatar = new Account { Type = "thirdparty", SkinPath = cachedSkin, AvatarPath = remoteSkin };
CheckEqual("第三方头像：旧远程头像跟随皮肤缓存", cachedSkin, AccountSkins.SyncedAvatarPath(legacyAvatar, cachedSkin, null) ?? "");
var differentRemote = new Account { Type = "thirdparty", SkinPath = cachedSkin, AvatarPath = "https://example.invalid/textures/other.png" };
Check("第三方头像：无关远程地址无缓存时不同步", AccountSkins.SyncedAvatarPath(differentRemote, remoteSkin, cachedSkin) is null);

/* ---------------- 弹层滚轮隔离 ---------------- */

Check("滚轮隔离：弹层来源应隔离", WheelScrollIsolation.ShouldIsolate(originalSourceInPopup: true, currentViewerInPopup: false));
Check("滚轮隔离：弹层内 ScrollViewer 应隔离", WheelScrollIsolation.ShouldIsolate(originalSourceInPopup: false, currentViewerInPopup: true));
Check("滚轮隔离：页面内滚轮不拦截", !WheelScrollIsolation.ShouldIsolate(originalSourceInPopup: false, currentViewerInPopup: false));
Check("滚轮隔离：系统行数非法时回退 3 行", WheelScrollIsolation.NormalizeWheelLines(0) == 3 && WheelScrollIsolation.NormalizeWheelLines(-1) == 3
    && WheelScrollIsolation.NormalizeWheelLines(50) == 10);
Check("滚轮隔离：向下滚动偏移计算", Math.Abs(WheelScrollIsolation.ComputeTargetOffset(100, 500, -120, 3) - 244) < 0.001);
Check("滚轮隔离：向上滚动到顶", Math.Abs(WheelScrollIsolation.ComputeTargetOffset(100, 500, 120, 3)) < 0.001);
Check("滚轮隔离：到底部 Clamp", Math.Abs(WheelScrollIsolation.ComputeTargetOffset(450, 500, -120, 3) - 500) < 0.001);
Check("滚轮隔离：无滚动高度保持 0", Math.Abs(WheelScrollIsolation.ComputeTargetOffset(5, 0, -120, 3)) < 0.001);
Check("滚轮隔离：逻辑项滚动 3 项", Math.Abs(WheelScrollIsolation.ComputeTargetOffset(0, 20, -120, 3, logicalScroll: true) - 3) < 0.001);
Check("滚轮隔离：逻辑项滚动到底 Clamp", Math.Abs(WheelScrollIsolation.ComputeTargetOffset(0, 2, -120, 3, logicalScroll: true) - 2) < 0.001);
Check("滚轮隔离：未挂载元素不在弹层", !WheelScrollIsolation.IsInPopup(null));
Check("滚轮隔离：打开列表弹层时弹层外滚轮也消费", WheelScrollIsolation.ShouldConsumeOpenPopupWheel(true, -120)
    && !WheelScrollIsolation.ShouldConsumeOpenPopupWheel(true, 0)
    && !WheelScrollIsolation.ShouldConsumeOpenPopupWheel(false, -120));
Check("滚轮隔离：列表弹层分类", WheelScrollIsolation.ClassifyListOverlayPopup(isComboBoxPopup: true, hasListContent: false, isMenuOrTooltip: false)
    && WheelScrollIsolation.ClassifyListOverlayPopup(isComboBoxPopup: false, hasListContent: true, isMenuOrTooltip: false)
    && !WheelScrollIsolation.ClassifyListOverlayPopup(isComboBoxPopup: false, hasListContent: true, isMenuOrTooltip: true)
    && !WheelScrollIsolation.ClassifyListOverlayPopup(isComboBoxPopup: true, hasListContent: false, isMenuOrTooltip: true));

/* ---------------- 默认外观（默认预设 = 玻璃 + 浅色 + 粉色） ---------------- */

CheckEqual("外观默认：Settings.UiStyle 默认玻璃", "glass", new Settings().UiStyle);
CheckEqual("外观默认：Settings.AppearancePreset 默认 fresh", "fresh", new Settings().AppearancePreset);
CheckEqual("外观默认：ThemeService.DefaultUiStyle", "glass", ThemeService.DefaultUiStyle);
CheckEqual("外观默认：ThemeService.DefaultAppearancePreset", "fresh", ThemeService.DefaultAppearancePreset);
Check("外观默认：内置预设判定", ThemeService.IsBuiltinPreset("fresh") && ThemeService.IsBuiltinPreset("night") && !ThemeService.IsBuiltinPreset("none"));
CheckEqual("外观默认：内置预设强制玻璃", "glass", ThemeService.NormalizeStyleForPreset("fresh", "flat"));
CheckEqual("外观默认：自定义保留简约", "flat", ThemeService.NormalizeStyleForPreset("none", "flat"));
CheckEqual("外观默认：简约风格使内置预设回到自定义", "none", ThemeService.NormalizePresetForStyle("flat", "fresh"));
CheckEqual("外观默认：玻璃风格保持内置预设", "fresh", ThemeService.NormalizePresetForStyle("glass", "fresh"));
var legacyAppearance = new Settings { UiStyle = "flat", AppearancePreset = "fresh", Theme = "light", AccentColor = "pink" };
Check("外观默认：旧配置 fresh+flat 迁移为玻璃", ThemeService.MigrateLegacyUiStyle(legacyAppearance) && legacyAppearance.UiStyle == "glass");
var customAppearance = new Settings { UiStyle = "flat", AppearancePreset = "none" };
Check("外观默认：自定义 flat 不被迁移", !ThemeService.MigrateLegacyUiStyle(customAppearance) && customAppearance.UiStyle == "flat");
var migratedAppearance = new Settings { UiStyle = "glass", AppearancePreset = "field" };
Check("外观默认：已是玻璃不重复迁移", !ThemeService.MigrateLegacyUiStyle(migratedAppearance) && migratedAppearance.UiStyle == "glass");

/* ---------------- 删除版本：删除游戏文件的安全预检 ---------------- */

var delRoot = Path.Combine(Path.GetTempPath(), "lcl-del-checks-" + Guid.NewGuid().ToString("N"));
var delGame = Path.Combine(delRoot, "game");
var delData = Path.Combine(delRoot, "data");
var delLauncher = Path.Combine(delRoot, "launcher");
Directory.CreateDirectory(delGame);
Directory.CreateDirectory(delData);
Directory.CreateDirectory(delLauncher);
try
{
    var safeDir = Path.Combine(delGame, "versions", "safe");
    Directory.CreateDirectory(Path.Combine(safeDir, "saves", "w1"));
    Directory.CreateDirectory(Path.Combine(safeDir, "saves", "w2"));
    File.WriteAllText(Path.Combine(safeDir, "saves", "w1", "level.dat"), "");
    var readOnlyFile = Path.Combine(safeDir, "readonly.txt");
    File.WriteAllText(readOnlyFile, "ro");
    File.SetAttributes(readOnlyFile, FileAttributes.ReadOnly);
    var sentinel = Path.Combine(delRoot, "sentinel.txt");
    File.WriteAllText(sentinel, "keep");
    var rootDir = delGame;
    var customDir = Path.Combine(delRoot, "custom-version");
    Directory.CreateDirectory(Path.Combine(customDir, "mods"));
    var missingDir = Path.Combine(delGame, "versions", "missing");
    var sharedA = Path.Combine(delGame, "versions", "shared-a");
    var sharedB = sharedA;
    Directory.CreateDirectory(sharedA);
    Directory.CreateDirectory(sharedB);
    var parentDir = Path.Combine(delGame, "versions", "parent");
    var childDir = Path.Combine(parentDir, "child");
    Directory.CreateDirectory(childDir);

    var safeInst = new Instance { Id = "safe", Name = "安全版本", Path = safeDir };
    var rootInst = new Instance { Id = "root", Name = "根目录版本", Path = rootDir };
    var customInst = new Instance { Id = "custom", Name = "自定义目录版本", Path = customDir };
    var missingInst = new Instance { Id = "missing", Name = "缺失版本", Path = missingDir };
    var sharedAInst = new Instance { Id = "sa", Name = "共享A", Path = sharedA };
    var sharedBInst = new Instance { Id = "sb", Name = "共享B", Path = sharedB };
    var parentInst = new Instance { Id = "p", Name = "父版本", Path = parentDir };
    var childInst = new Instance { Id = "c", Name = "子版本", Path = childDir };
    var all = new List<Instance> { safeInst, rootInst, customInst, missingInst, sharedAInst, sharedBInst, parentInst, childInst };

    InstanceDeletionContext MakeContext(IReadOnlyList<string>? running = null) => new()
    {
        MainGameDir = delGame,
        GameDirs = new[] { delGame },
        AllInstances = all,
        RunningInstanceIds = running ?? Array.Empty<string>(),
        DataRoot = delData,
        LauncherDir = delLauncher,
    };

    var safeCheck = InstanceDeletionService.Check(safeInst, MakeContext());
    Check("删除预检：游戏 versions 下的独立版本可删", safeCheck.CanDeleteFiles, safeCheck.Reason);
    Check("删除预检：统计存档数", safeCheck.SaveCount == 2, $"saveCount={safeCheck.SaveCount}");
    Check("删除预检：选项文案含删除游戏文件", InstanceDeletionService.OptionText.Contains("删除游戏文件", StringComparison.Ordinal));
    var customCheck = InstanceDeletionService.Check(customInst, MakeContext());
    Check("删除预检：游戏目录外的独立自定义目录可删", customCheck.CanDeleteFiles, customCheck.Reason);
    var rootCheck = InstanceDeletionService.Check(rootInst, MakeContext());
    Check("删除预检：拒绝游戏根目录", !rootCheck.CanDeleteFiles && rootCheck.Reason.Length > 0, rootCheck.Reason);
    var missingCheck = InstanceDeletionService.Check(missingInst, MakeContext());
    Check("删除预检：拒绝不存在的目录", !missingCheck.CanDeleteFiles && missingCheck.Reason.Length > 0, missingCheck.Reason);
    var sharedCheck = InstanceDeletionService.Check(sharedAInst, MakeContext());
    Check("删除预检：拒绝与其它版本共用目录", !sharedCheck.CanDeleteFiles && sharedCheck.Reason.Length > 0, sharedCheck.Reason);
    var parentCheck = InstanceDeletionService.Check(parentInst, MakeContext());
    var childCheck = InstanceDeletionService.Check(childInst, MakeContext());
    Check("删除预检：拒绝包含 / 位于其它版本目录", !parentCheck.CanDeleteFiles && !childCheck.CanDeleteFiles, parentCheck.Reason + " | " + childCheck.Reason);
    var runningCheck = InstanceDeletionService.Check(safeInst, MakeContext(new[] { "SAFE" }));
    Check("删除预检：运行中的版本不可删文件", !runningCheck.CanDeleteFiles && runningCheck.Reason.Contains("运行", StringComparison.Ordinal), runningCheck.Reason);
    var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    var desktopInst = new Instance { Id = "desktop", Name = "桌面", Path = desktop };
    var desktopCheck = InstanceDeletionService.Check(desktopInst, new InstanceDeletionContext
    {
        MainGameDir = delGame,
        GameDirs = new[] { delGame },
        AllInstances = new[] { desktopInst },
        DataRoot = delData,
        LauncherDir = delLauncher,
    });
    Check("删除预检：拒绝系统特殊目录", !desktopCheck.CanDeleteFiles, desktopCheck.Reason);

    var modrinthProfileDir = Path.Combine(delRoot, "ModrinthApp", "profiles", "共享整合");
    Directory.CreateDirectory(modrinthProfileDir);
    File.WriteAllText(Path.Combine(modrinthProfileDir, "profile.json"), """{"name":"共享整合","game_version":"1.21.4","loader":"fabric"}""");
    var modrinthProfileInst = new Instance { Id = "mr", Name = "共享整合", Path = modrinthProfileDir, VersionIsolation = false };
    var modrinthCheck = InstanceDeletionService.Check(modrinthProfileInst, MakeContext());
    Check("删除预检：拒绝删除 Modrinth App 共享 profile 目录", !modrinthCheck.CanDeleteFiles && modrinthCheck.Reason.Contains("Modrinth", StringComparison.Ordinal), modrinthCheck.Reason);
    var modrinthDelete = InstanceDeletionService.DeleteFiles(modrinthProfileInst, MakeContext());
    Check("删除文件：拒绝删除 Modrinth profile 目录且保留内容", !modrinthDelete.Ok && File.Exists(Path.Combine(modrinthProfileDir, "profile.json")), modrinthDelete.Error);

    var plan = InstanceDeletionService.CheckMany(new[] { safeInst, rootInst, customInst }, MakeContext());
    Check("删除预检：批量含不安全版本时整批禁用勾选", !plan.AllCanDeleteFiles && plan.BlockedNames.Count == 1 && plan.BlockedNames[0] == "根目录版本");
    Check("删除预检：批量仅统计可删版本的存档", plan.SaveCount == 2, $"saveCount={plan.SaveCount}");
    var safePlan = InstanceDeletionService.CheckMany(new[] { safeInst, customInst }, MakeContext());
    Check("删除预检：批量全部安全时允许勾选", safePlan.AllCanDeleteFiles && safePlan.BlockedNames.Count == 0);

    var rootDelete = InstanceDeletionService.DeleteFiles(rootInst, MakeContext());
    Check("删除文件：拒绝删除游戏根目录且保留内容", !rootDelete.Ok && Directory.Exists(delGame) && File.Exists(sentinel));
    var runningDelete = InstanceDeletionService.DeleteFiles(safeInst, MakeContext(new[] { "safe" }));
    Check("删除文件：运行中拒绝删除", !runningDelete.Ok && Directory.Exists(safeDir), runningDelete.Error);
    var safeDelete = InstanceDeletionService.DeleteFiles(safeInst, MakeContext());
    Check("删除文件：安全版本目录被递归删除（含只读文件）", safeDelete.Ok && !Directory.Exists(safeDir), safeDelete.Error);
    Check("删除文件：只删目标目录，保留外部哨兵文件", File.Exists(sentinel) && Directory.Exists(customDir));
    var customDelete = InstanceDeletionService.DeleteFiles(customInst, MakeContext());
    Check("删除文件：游戏目录外自定义目录可删除", customDelete.Ok && !Directory.Exists(customDir), customDelete.Error);
}
finally
{
    try { Directory.Delete(delRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 其它启动器实例导入（Prism / MultiMC） ---------------- */

var extRoot = Path.Combine(Path.GetTempPath(), "lcl-extimp-checks-" + Guid.NewGuid().ToString("N"));
try
{
    var prismRoot = Path.Combine(extRoot, "Prism 测试实例");
    var prismMc = Path.Combine(prismRoot, ".minecraft");
    Directory.CreateDirectory(Path.Combine(prismMc, "versions", "1.21.4"));
    File.WriteAllText(Path.Combine(prismRoot, "instance.cfg"), "[General]\nname=\"Prism 测试实例\"\nInstanceType=OneSix\n");
    File.WriteAllText(Path.Combine(prismRoot, "mmc-pack.json"), "{}");

    var detected = ExternalInstanceImportService.DetectPrismInstance(prismMc);
    Check("外部实例：识别 Prism / MultiMC 实例", detected is not null && detected.SharedRoot);
    CheckEqual("外部实例：读取 instance.cfg 名称（去引号）", "Prism 测试实例", detected?.Name ?? "");
    Check("外部实例：GameRoot 指向 .minecraft 且 InstanceRoot 为实例根",
        detected is not null
        && string.Equals(Path.GetFullPath(detected.GameRoot).TrimEnd('\\'), Path.GetFullPath(prismMc).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFullPath(detected.InstanceRoot).TrimEnd('\\'), Path.GetFullPath(prismRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    CheckEqual("外部实例：启动器标识", "Prism / MultiMC", detected?.Launcher ?? "");

    var plainMc = Path.Combine(extRoot, "Plain", ".minecraft");
    Directory.CreateDirectory(Path.Combine(plainMc, "versions", "1.21.4"));
    Check("外部实例：普通 .minecraft 不误判为 Prism", ExternalInstanceImportService.DetectPrismInstance(plainMc) is null);

    var mmcOnly = Path.Combine(extRoot, "mmc-only", ".minecraft");
    Directory.CreateDirectory(mmcOnly);
    File.WriteAllText(Path.Combine(extRoot, "mmc-only", "mmc-pack.json"), "{}");
    var mmcInfo = ExternalInstanceImportService.DetectPrismInstance(mmcOnly);
    Check("外部实例：仅 mmc-pack.json 也识别，名称回退目录名", mmcInfo is not null && mmcInfo.Name == "mmc-only", mmcInfo?.Name ?? "");

    var weirdRoot = Path.Combine(extRoot, "weird");
    var weirdMc = Path.Combine(weirdRoot, ".minecraft");
    Directory.CreateDirectory(weirdMc);
    File.WriteAllText(Path.Combine(weirdRoot, "instance.cfg"), "[Other]\nname=不应读取\n[General]\nname='单引号名'\n");
    CheckEqual("外部实例：只读取 [General] 分区并去单引号", "单引号名",
        ExternalInstanceImportService.ReadInstanceName(Path.Combine(weirdRoot, "instance.cfg")) ?? "");
    File.WriteAllText(Path.Combine(weirdRoot, "instance.cfg"), "[General]\nname=\n");
    var emptyNameInfo = ExternalInstanceImportService.DetectPrismInstance(weirdMc);
    CheckEqual("外部实例：空名称回退实例目录名", "weird", emptyNameInfo?.Name ?? "");

    CheckEqual("外部实例：导入名优先用实例名", "我的实例",
        ExternalInstanceImportService.PickImportName(new PrismInstanceInfo { Name = "我的实例" }, "1.21.4", Array.Empty<string>()));
    CheckEqual("外部实例：实例名冲突时附加版本名", "我的实例 · 1.21.4",
        ExternalInstanceImportService.PickImportName(new PrismInstanceInfo { Name = "我的实例" }, "1.21.4", new[] { "我的实例" }));
    CheckEqual("外部实例：再冲突时追加序号", "我的实例 · 1.21.4 (2)",
        ExternalInstanceImportService.PickImportName(new PrismInstanceInfo { Name = "我的实例" }, "1.21.4", new[] { "我的实例", "我的实例 · 1.21.4" }));
    CheckEqual("外部实例：普通导入保持版本显示名", "1.21.4",
        ExternalInstanceImportService.PickImportName(null, "1.21.4", new[] { "别的版本" }));
    Check("外部实例：IsPrismInstanceRoot 识别实例根",
        ExternalInstanceImportService.IsPrismInstanceRoot(prismRoot)
        && !ExternalInstanceImportService.IsPrismInstanceRoot(plainMc));
}
finally
{
    try { Directory.Delete(extRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- Modrinth App profile 识别与命名 ---------------- */

var mrRoot = Path.Combine(Path.GetTempPath(), "lcl-modrinth-checks-" + Guid.NewGuid().ToString("N"));
try
{
    var mrProfiles = Path.Combine(mrRoot, "ModrinthApp", "profiles");
    var flatDir = Path.Combine(mrProfiles, "生存整合");
    var oldDir = Path.Combine(mrProfiles, "旧版配置");
    var vanillaDir = Path.Combine(mrProfiles, "原版配置");
    var badDir = Path.Combine(mrProfiles, "坏配置");
    var emptyDir = Path.Combine(mrProfiles, "无配置");
    foreach (var dir in new[] { flatDir, oldDir, vanillaDir, badDir, emptyDir }) Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(flatDir, "profile.json"), """{"name":"生存整合","game_version":"1.21.4","loader":"fabric","loader_version":"0.16.14","format_version":1}""");
    File.WriteAllText(Path.Combine(oldDir, "profile.json"), """{"uuid":"11111111-1111-1111-1111-111111111111","metadata":{"name":"旧版配置","game_version":"1.20.1","loader":"forge","loader_version":{"id":"47.3.0"},"format_version":1}}""");
    File.WriteAllText(Path.Combine(vanillaDir, "profile.json"), "\uFEFF" + """{"game_version":"1.21.4","loader":"neo_forge","name":""}""");
    File.WriteAllText(Path.Combine(badDir, "profile.json"), "{not json");

    var flat = ExternalInstanceImportService.DetectModrinthProfile(flatDir);
    Check("Modrinth：识别新版扁平 profile", flat is not null && flat.Name == "生存整合" && flat.GameVersion == "1.21.4"
        && flat.Loader == "fabric" && flat.LoaderVersion == "0.16.14" && flat.Launcher == "Modrinth App", flat?.Name ?? "");
    var legacy = ExternalInstanceImportService.DetectModrinthProfile(oldDir);
    Check("Modrinth：兼容旧版 metadata 嵌套与对象 loader_version", legacy is not null && legacy.Name == "旧版配置"
        && legacy.GameVersion == "1.20.1" && legacy.Loader == "forge" && legacy.LoaderVersion == "47.3.0");
    var bomProfile = ExternalInstanceImportService.DetectModrinthProfile(vanillaDir);
    Check("Modrinth：BOM 容错、name 回退目录名、loader 归一化", bomProfile is not null
        && bomProfile.Name == "原版配置" && bomProfile.Loader == "neoforge" && bomProfile.LoaderVersion == "");
    Check("Modrinth：坏 JSON / 无 profile.json 不误识别",
        ExternalInstanceImportService.DetectModrinthProfile(badDir) is null
        && ExternalInstanceImportService.DetectModrinthProfile(emptyDir) is null
        && ExternalInstanceImportService.DetectModrinthProfile(mrRoot) is null);

    var profiles = ExternalInstanceImportService.DetectModrinthProfiles(mrProfiles, out var unreadable);
    Check("Modrinth：profiles 目录扫描按目录名排序并统计无法解析",
        profiles.Count == 3 && unreadable == 1
        && profiles.Select(p => p.Name).SequenceEqual(new[] { "原版配置", "旧版配置", "生存整合" }),
        $"count={profiles.Count} unreadable={unreadable} names={string.Join(",", profiles.Select(p => p.Name))}");
    var fromRoot = ExternalInstanceImportService.DetectModrinthProfiles(Path.Combine(mrRoot, "ModrinthApp"));
    Check("Modrinth：数据根（含 profiles 子目录）同样识别", fromRoot.Count == 3);
    Check("Modrinth：直接选单 profile 目录只返回一个", ExternalInstanceImportService.DetectModrinthProfiles(flatDir).Count == 1);
    Check("Modrinth：普通目录不误识别", ExternalInstanceImportService.DetectModrinthProfiles(extRoot).Count == 0);

    CheckEqual("Modrinth：导入名优先用配置名", "生存整合",
        ExternalInstanceImportService.PickModrinthImportName(flat!, Array.Empty<string>()));
    CheckEqual("Modrinth：配置名冲突时附加游戏版本", "生存整合 · 1.21.4",
        ExternalInstanceImportService.PickModrinthImportName(flat!, new[] { "生存整合" }));
    CheckEqual("Modrinth：再冲突时追加序号", "生存整合 · 1.21.4 (2)",
        ExternalInstanceImportService.PickModrinthImportName(flat!, new[] { "生存整合", "生存整合 · 1.21.4" }));
    CheckEqual("Modrinth：未知 loader 按原版处理", "vanilla", ExternalInstanceImportService.NormalizeModrinthLoader("liteloader-x"));
}
finally
{
    try { Directory.Delete(mrRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 加载器版本 JSON 定位与修复校验（Fabric/Forge/NeoForge/共享 profile） ---------------- */

var loaderRoot = Path.Combine(Path.GetTempPath(), "lcl-loader-verify-" + Guid.NewGuid().ToString("N"));
try
{
    var versionsDir = Path.Combine(loaderRoot, "versions");
    var baseDir = Path.Combine(versionsDir, "1.21.4");
    Directory.CreateDirectory(baseDir);
    File.WriteAllBytes(Path.Combine(baseDir, "1.21.4.jar"), new byte[] { 1, 2, 3 });

    var fabricId = "fabric-loader-0.16.14-1.21.4";
    var fabricDir = Path.Combine(versionsDir, fabricId);
    Directory.CreateDirectory(fabricDir);
    File.WriteAllText(Path.Combine(fabricDir, fabricId + ".json"), """{"id":"fabric-loader-0.16.14-1.21.4","inheritsFrom":"1.21.4"}""");
    var fabric = new Instance { Name = "Fabric", Version = "1.21.4", Loader = "fabric", LoaderVersion = "0.16.14" };
    Check("修复校验：Fabric 实例无需基础版本 JSON 也能定位加载器 JSON",
        string.Equals(LauncherService.FindInstanceVersionJson(fabric, loaderRoot), Path.Combine(fabricDir, fabricId + ".json"), StringComparison.OrdinalIgnoreCase));
    Check("修复校验：Fabric 加载器实例文件齐全（无基础版本 JSON）",
        LauncherService.VerifyInstanceFiles(fabric, loaderRoot).Count == 0,
        string.Join("、", LauncherService.VerifyInstanceFiles(fabric, loaderRoot)));
    File.Delete(Path.Combine(baseDir, "1.21.4.jar"));
    Check("修复校验：Fabric 加载器缺基础版本 jar",
        LauncherService.VerifyInstanceFiles(fabric, loaderRoot).Contains("基础版本 1.21.4 的客户端 jar"));
    File.WriteAllBytes(Path.Combine(baseDir, "1.21.4.jar"), new byte[] { 1, 2, 3 });

    var forgeId = "1.21.4-forge-54.1.0";
    var forgeDir = Path.Combine(versionsDir, forgeId);
    Directory.CreateDirectory(forgeDir);
    File.WriteAllText(Path.Combine(forgeDir, forgeId + ".json"), """{"id":"1.21.4-forge-54.1.0","inheritsFrom":"1.21.4"}""");
    var forge = new Instance { Name = "Forge", Version = "1.21.4", Loader = "forge", LoaderVersion = "54.1.0" };
    Check("修复校验：Forge 加载器实例定位与校验", LauncherService.VerifyInstanceFiles(forge, loaderRoot).Count == 0);

    var neoId = "neoforge-21.4.100";
    var neoDir = Path.Combine(versionsDir, neoId);
    Directory.CreateDirectory(neoDir);
    File.WriteAllText(Path.Combine(neoDir, neoId + ".json"), """{"id":"neoforge-21.4.100","inheritsFrom":"1.21.4"}""");
    var neo = new Instance { Name = "NeoForge", Version = "1.21.4", Loader = "neoforge", LoaderVersion = "21.4.100" };
    Check("修复校验：NeoForge 加载器实例定位与校验", LauncherService.VerifyInstanceFiles(neo, loaderRoot).Count == 0);

    // Modrinth App profile：profile.json 不是版本 JSON；修复后版本文件落在当前游戏目录
    var profileRoot = Path.Combine(loaderRoot, "ModrinthApp", "profiles", "Fabric 整合");
    Directory.CreateDirectory(profileRoot);
    File.WriteAllText(Path.Combine(profileRoot, "profile.json"), """{"name":"Fabric 整合","game_version":"1.21.4","loader":"vanilla"}""");
    var profileInstance = new Instance { Name = "Fabric 整合", Version = "1.21.4", Loader = "vanilla", Path = profileRoot, VersionIsolation = false };
    Check("修复校验：Modrinth profile.json 不被当成版本 JSON",
        LauncherService.FindInstanceVersionJson(profileInstance, loaderRoot) is null
        && LauncherService.VerifyInstanceFiles(profileInstance, loaderRoot).Contains("版本 JSON"));
    Check("修复目录：profile 根无 versions 且当前游戏目录无版本 JSON 时保持 profile 根",
        string.Equals(LauncherService.ResolveVerificationGameDir(profileInstance, profileRoot, loaderRoot), profileRoot, StringComparison.OrdinalIgnoreCase));
    File.WriteAllText(Path.Combine(baseDir, "1.21.4.json"), """{"id":"1.21.4","type":"release","mainClass":"net.minecraft.client.main.Main","libraries":[],"arguments":{"game":[],"jvm":[]}}""");
    Check("修复校验：Modrinth profile 在修复（版本文件装入当前游戏目录）后通过",
        LauncherService.VerifyInstanceFiles(profileInstance, loaderRoot).Count == 0);
    Check("修复目录：当前游戏目录已有版本 JSON 时回退到当前游戏目录",
        string.Equals(LauncherService.ResolveVerificationGameDir(profileInstance, profileRoot, loaderRoot), loaderRoot, StringComparison.OrdinalIgnoreCase));
    Check("修复目录：当前游戏目录已有加载器版本 JSON 时 profile 根回退（Fabric）",
        string.Equals(LauncherService.ResolveVerificationGameDir(
            new Instance { Name = "MR Fabric", Version = "1.21.4", Loader = "fabric", LoaderVersion = "0.16.14", Path = profileRoot },
            profileRoot, loaderRoot), loaderRoot, StringComparison.OrdinalIgnoreCase));

    // Prism / MultiMC 共享根：版本 JSON 位于实例 .minecraft/versions，游戏目录即实例根
    var sharedRoot = Path.Combine(loaderRoot, "Prism", ".minecraft");
    Directory.CreateDirectory(Path.Combine(sharedRoot, "versions", "1.21.4"));
    File.Copy(Path.Combine(baseDir, "1.21.4.json"), Path.Combine(sharedRoot, "versions", "1.21.4", "1.21.4.json"));
    File.Copy(Path.Combine(baseDir, "1.21.4.jar"), Path.Combine(sharedRoot, "versions", "1.21.4", "1.21.4.jar"));
    var sharedInstance = new Instance { Name = "Prism", Version = "1.21.4", Loader = "vanilla", Path = sharedRoot, VersionIsolation = false };
    Check("修复校验：Prism 共享根实例通过", LauncherService.VerifyInstanceFiles(sharedInstance, sharedRoot).Count == 0);
    Check("修复目录：带 versions 的共享根保持所属游戏目录",
        string.Equals(LauncherService.ResolveVerificationGameDir(sharedInstance, sharedRoot, loaderRoot), sharedRoot, StringComparison.OrdinalIgnoreCase));
}
finally
{
    try { Directory.Delete(loaderRoot, recursive: true); } catch { /* 忽略 */ }
}

/* ---------------- 结果 ---------------- */

Console.WriteLine(failures == 0
    ? $"ALL PASS（{checks} 项断言）"
    : $"{failures}/{checks} 项断言失败");
return failures == 0 ? 0 : 1;
