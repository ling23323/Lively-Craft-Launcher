using System.IO;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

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
try
{
    File.WriteAllText(authlibJson, """{"apiRoot":"https://littleskin.cn/api/yggdrasil"}""");
    File.WriteAllText(authlibTxt, "  \n https://example.com/api/yggdrasil \n");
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
}
finally
{
    try { File.Delete(authlibJson); } catch { /* 忽略 */ }
    try { File.Delete(authlibTxt); } catch { /* 忽略 */ }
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
    try { Directory.Delete(demoInstance.Path, recursive: true); } catch { /* 忽略 */ }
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

/* ---------------- 结果 ---------------- */

Console.WriteLine(failures == 0
    ? $"ALL PASS（{checks} 项断言）"
    : $"{failures}/{checks} 项断言失败");
return failures == 0 ? 0 : 1;
