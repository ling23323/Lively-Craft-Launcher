using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;
using LivelyCraft.Views;

namespace LivelyCraft;

/// <summary>窗口级拖拽：导入模组 / 整合包、拖入 authlib 地址登录、拖入提示层。</summary>
public partial class MainWindow
{
    /* ---------------- 拖拽导入：.jar → 版本 mods/，.mrpack → 整合包安装 ---------------- */

    private static string[] GetDroppedFiles(DragEventArgs e)
        => e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files
            : Array.Empty<string>();

    private static bool HasExtension(string path, string extension)
        => string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>可导入的文件扩展名：模组、Modrinth 整合包、CurseForge 整合包 zip。</summary>
    private static readonly string[] ImportableExtensions = { ".jar", ".mrpack", ".zip" };

    /// <summary>拖拽中缓存的第三方认证服务器地址（DragOver 每次移动都会触发，避免反复读文件）。</summary>
    private string? _dragThirdPartyServer;
    private string? _dragThirdPartyKey;

    /// <summary>本次拖拽是否已经记过「可用格式」诊断日志（DragOver 连续触发，只记一次避免刷屏）。</summary>
    private bool _dragFormatsLogged;

    /// <summary>最近一次 DragOver 的时间：间隔超过阈值视为新的一次拖拽，重新记录「可用格式」。</summary>
    private DateTime? _dragLastOverAt;

    /// <summary>当前进程是否以管理员身份运行（结果缓存：只用于拖拽诊断，查询失败按非管理员处理）。</summary>
    private static bool? _runningAsAdministrator;

    /// <summary>当前进程是否以管理员身份运行；管理员窗口收不到普通权限浏览器拖来的数据（UIPI 拦截）。</summary>
    private static bool IsRunningAsAdministrator()
    {
        if (_runningAsAdministrator is { } cached) return cached;
        var elevated = false;
        try
        {
            // Environment.IsPrivilegedProcess（.NET 8+）直接判断当前进程是否有提升权限，无需额外程序集。
            elevated = Environment.IsPrivilegedProcess;
        }
        catch
        {
            // 查询失败不影响拖拽本身，按非管理员处理。
        }
        _runningAsAdministrator = elevated;
        return elevated;
    }

    /// <summary>
    /// 拖拽诊断：记录拖入数据对象里可用的剪贴板格式（以及管理员权限提示），
    /// 排查「浏览器拖了没反应」时能直接看出浏览器到底给了什么格式、还是根本没给数据。
    /// DragOver 在拖动过程中会反复触发，每次拖拽只记一次。
    /// </summary>
    private void LogDragEnterDiagnostics(IDataObject data)
    {
        if (_dragFormatsLogged) return;
        _dragFormatsLogged = true;
        try
        {
            var formats = data.GetFormats(false) ?? Array.Empty<string>();
            AppServices.Log("拖拽进入：可用格式 = " + (formats.Length > 0 ? string.Join("、", formats) : "（无）"));
        }
        catch (Exception ex)
        {
            AppServices.Log("拖拽进入：读取可用格式失败 - " + ex.Message);
        }
        // 管理员进程收不到普通权限进程（浏览器）的拖拽数据：日志里明确写出来，避免误判成启动器 bug。
        if (IsRunningAsAdministrator())
        {
            AppServices.Log("拖拽进入：当前以管理员身份运行，浏览器拖拽可能被 UIPI 阻止（可改用登录页的「选择 authlib 配置…」或「从剪贴板填入」）。");
        }
    }

    private static bool IsImportableFile(string path)
        => ImportableExtensions.Any(extension => HasExtension(path, extension));

    /// <summary>
    /// 判断这次拖拽是不是「第三方账户登录」（authlib-injector 的 JSON / txt / URL 文本）。
    /// 用数据对象指纹缓存结果：DragOver 连续触发时不重复读文件。
    /// </summary>
    private string? DragThirdPartyServer(IDataObject data)
    {
        var files = data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] list
            ? list
            : Array.Empty<string>();
        var text = GetDroppedText(data) ?? "";
        var key = string.Join('|', files) + "::" + text;
        if (string.Equals(key, _dragThirdPartyKey, StringComparison.Ordinal)) return _dragThirdPartyServer;
        _dragThirdPartyKey = key;
        _dragThirdPartyServer = ExtractThirdPartyServer(data);
        if (_dragThirdPartyServer is not null)
        {
            // DragOver 连续触发，只在拖拽内容变化（缓存未命中）时记一次日志，便于排查拖拽登录。
            AppServices.Log("拖拽登录：检测到 authlib 认证服务器 " + _dragThirdPartyServer);
        }
        else if (LooksLikeLoginPayload(text) || files.Any(file => HasExtension(file, ".json")))
        {
            // 拖入的确实是链接 / authlib 配置，但解析不出可用地址：也记一条日志，排查「拖了没反应」时能看到原因。
            var detail = text.Length > 0
                ? ShortenForLog(text)
                : string.Join("、", files.Select(Path.GetFileName));
            AppServices.Log("拖拽登录：未能从拖入内容解析出认证服务器（" + detail + "）");
        }
        return _dragThirdPartyServer;
    }

    /// <summary>拖入文本看起来像登录信息（链接 / authlib 配置字段）时返回 true；用于失败日志，避免普通文本刷屏。</summary>
    private static bool LooksLikeLoginPayload(string text)
        => text.Contains("http://", StringComparison.OrdinalIgnoreCase)
           || text.Contains("https://", StringComparison.OrdinalIgnoreCase)
           || text.Contains("apiRoot", StringComparison.OrdinalIgnoreCase)
           || text.Contains("api_root", StringComparison.OrdinalIgnoreCase)
           || text.Contains("authlib", StringComparison.OrdinalIgnoreCase);

    /// <summary>日志里只保留一行、最多 120 个字符的拖入内容摘要。</summary>
    private static string ShortenForLog(string text)
    {
        var oneLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= 120 ? oneLine : oneLine[..120] + "…";
    }

    /* ---------------- 拖拽登录：窗口级隧道事件 ---------------- */

    /// <summary>
    /// 拖拽进入 / 在窗口内移动（隧道阶段，先于子控件）：识别出 authlib 认证服务器数据时就接管。
    /// 以前只在窗口的冒泡 DragOver / Drop 里处理，指针移到首页模块卡片、工具页日志拖放区等带 AllowDrop 的子控件上时，
    /// 子控件会先处理拖拽事件并标记 Handled，窗口根本收不到事件 —— 这是「LittleSkin 外置拖拽登录没用」的根因。
    /// 登录弹窗打开时也走这里：登录框自己的拖放只认 Text，浏览器拖链接时只有 UnicodeText，会接不住。
    /// </summary>
    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        // 诊断日志：每次拖拽进入只在第一次 DragOver 记一行「可用格式」，排查浏览器到不了启动器的情况。
        // 两次 DragOver 间隔超过 1.5 秒视为新的一次拖拽（覆盖 Esc 取消拖拽、松开在窗口外等没有 DragLeave 的情况）。
        var now = DateTime.UtcNow;
        if (_dragLastOverAt is { } last && now - last > TimeSpan.FromSeconds(1.5))
        {
            _dragFormatsLogged = false;
        }
        _dragLastOverAt = now;
        LogDragEnterDiagnostics(e.Data);
        var files = GetDroppedFiles(e);
        // 可导入的文件（.jar / .mrpack / 整合包 zip）仍走原来的「松开导入」逻辑，不在这里抢。
        if (files.Any(IsImportableFile)) return;
        if (DragThirdPartyServer(e.Data) is not { } server) return;
        // 纯文本拖到输入框上时让输入框保持原生的「拖入文本」行为；登录框打开时例外（拖进去就是要填认证服务器）。
        if (files.Length == 0 && IsOverTextInput(e) && !IsLoginModalOpen()) return;

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        ShowDropOverlay(files, server);
    }

    /// <summary>同上（隧道阶段 Drop）：识别出 authlib 登录数据时在这里直接拉起第三方登录，其它拖放一律放行。</summary>
    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        // 放下时再补一次诊断：个别拖拽源在 Drop 时才把数据填进 data object，进入阶段可能读不到格式。
        LogDragEnterDiagnostics(e.Data);
        _dragFormatsLogged = false; // 本次拖拽结束：下一次拖拽重新记录可用格式
        var files = GetDroppedFiles(e).Where(File.Exists).ToArray();
        if (files.Any(IsImportableFile)) return;
        if (DragThirdPartyServer(e.Data) is not { } loginServer) return;
        if (files.Length == 0 && IsOverTextInput(e) && !IsLoginModalOpen()) return;

        e.Handled = true;
        // 立即收起提示层并清掉拖拽缓存，避免下一次拖拽误用上一次的解析结果。
        ApplyDropOverlayState(shown: false);
        _dropOverlayVisible = false;
        _dragThirdPartyKey = null;
        _dragThirdPartyServer = null;
        AppServices.Log("拖拽登录：第三方认证服务器 " + loginServer);
        await OpenThirdPartyLoginAsync(loginServer);
    }

    /// <summary>
    /// 拖拽登录入口：登录框已经打开时直接把地址填进当前登录框（避免重复 ShowModal 清空已输入的用户名 / 密码），
    /// 没有打开时再拉起新的第三方登录模态层。
    /// </summary>
    private async Task OpenThirdPartyLoginAsync(string server)
    {
        if (_modalOpen && ModalContentHost.Content is LoginView login)
        {
            AppServices.Log("拖拽登录：登录框已打开，直接填入认证服务器 " + server);
            login.ApplyServer(server);
            return;
        }
        await BeginThirdPartyLoginAsync(server);
    }

    /// <summary>当前打开的模态是否是登录卡片。</summary>
    private bool IsLoginModalOpen() => _modalOpen && ModalContentHost.Content is LoginView;

    /// <summary>拖拽指针是否落在文本输入控件上（TextBox / PasswordBox 及其内部元素）。</summary>
    private bool IsOverTextInput(DragEventArgs e)
    {
        var current = e.OriginalSource as DependencyObject;
        for (var depth = 0; current is not null && depth < 64; depth++)
        {
            if (current is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox) return true;
            if (ReferenceEquals(current, this)) return false;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var files = GetDroppedFiles(e);
        // 登录优先：authlib-injector 的 JSON / 文本即使和可导入文件一起拖入也按「松开登录」处理，
        // 与 Window_Drop 的分支顺序保持一致，避免提示层显示「松开导入」、放下却去登录。
        var loginServer = DragThirdPartyServer(e.Data);
        // 模态层打开时不接受导入（导入结果没人看得到），但登录数据仍要能放下：登录框打开时拖入即填入。
        if (_modalOpen && loginServer is null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        // 有文件就允许放下：不支持的格式也要在 Drop 里用弹窗提示。
        var canDrop = files.Length > 0 || loginServer is not null;
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        if (!canDrop)
        {
            HideDropOverlay();
            return;
        }
        ShowDropOverlay(files, loginServer);
    }

    /// <summary>拖拽离开窗口：淡出提示层。</summary>
    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        _dragThirdPartyKey = null;
        _dragThirdPartyServer = null;
        // DragLeave 在子控件之间移动时也会冒泡到窗口：只有指针真的离开窗口范围才重置去重标记，
        // 否则「拖拽进入」诊断日志会随鼠标划过卡片而反复打印。
        var position = e.GetPosition(this);
        if (position.X < 0 || position.Y < 0 || position.X >= ActualWidth || position.Y >= ActualHeight)
        {
            _dragFormatsLogged = false;
        }
        HideDropOverlay();
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragFormatsLogged = false; // 本次拖拽结束：下一次拖拽重新记录可用格式
        var files = GetDroppedFiles(e).Where(File.Exists).ToArray();
        // 立即收起提示层：放下文件后 toast 才是主角，避免提示层再闪一下。
        ApplyDropOverlayState(shown: false);
        _dropOverlayVisible = false;
        _dragThirdPartyKey = null;
        _dragThirdPartyServer = null;
        // 纯文本拖到输入框上时保持输入框自身行为（PreviewDrop 已放行，这里也不接管）。
        if (files.Length == 0 && IsOverTextInput(e) && !IsLoginModalOpen()) return;

        // 登录优先：拖入 authlib-injector 的 .json / .txt / 链接时先按「第三方账户登录」处理，不能被当成整合包导入。
        // （.json 不是可导入扩展名，但这里显式先判断，保证以后扩展可导入类型时也不会误判。）
        var loginServer = ExtractThirdPartyServer(e.Data);
        if (loginServer is not null)
        {
            AppServices.Log("拖拽登录：第三方认证服务器 " + loginServer);
            await OpenThirdPartyLoginAsync(loginServer);
            return;
        }
        if (_modalOpen) return;
        if (files.Length == 0) return;

        var instance = ResolveDropInstance();
        if (instance is null)
        {
            ShowToast("还没有可用的版本。请先在「版本」页新建或选择一个版本，再拖入 .jar / .mrpack / 整合包 zip。", warning: true);
            return;
        }

        var jars = files.Where(file => HasExtension(file, ".jar")).ToList();
        var packs = files.Where(file => HasExtension(file, ".mrpack")).ToList();
        // .zip 先按内容识别：CurseForge 整合包 / 改名成 zip 的 Modrinth 整合包 / 未知压缩包。
        var zips = files.Where(file => HasExtension(file, ".zip")).ToList();
        var unsupported = files
            .Where(file => !HasExtension(file, ".jar") && !HasExtension(file, ".mrpack") && !HasExtension(file, ".zip"))
            .ToList();

        var store = AppServices.Store;
        var instanceDir = PageUi.InstanceDir(store, instance);
        var summary = new StringBuilder();
        var problems = new List<string>();

        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (jars.Count > 0) ImportJars(store, instance, instanceDir, jars, summary, problems);

            foreach (var pack in packs)
            {
                await ImportModpackFileAsync(store, instance, pack, summary, problems);
            }

            foreach (var zip in zips)
            {
                switch (ModPackInstaller.DetectKind(zip))
                {
                    case PackKind.CurseForgeZip:
                        await ImportCurseForgeZipAsync(store, instance, zip, summary, problems);
                        break;
                    case PackKind.ModrinthMrpack:
                        // 扩展名被改成了 .zip 的 Modrinth 整合包，按内容正确处理。
                        await ImportModpackFileAsync(store, instance, zip, summary, problems);
                        break;
                    default:
                        unsupported.Add(zip);
                        break;
                }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (unsupported.Count > 0)
        {
            var names = string.Join("、", unsupported.Take(4).Select(Path.GetFileName));
            summary.AppendLine(unsupported.Count > 4
                ? $"支持 .jar、.mrpack 与整合包 .zip，其余 {unsupported.Count} 个文件未处理（如 {names} 等）。"
                : $"支持 .jar、.mrpack 与整合包 .zip，未处理：{names}（无法识别的压缩包请解压后手动放置）。");
        }

        if (problems.Count > 0)
        {
            summary.AppendLine();
            summary.AppendLine("问题：");
            foreach (var problem in problems.Take(8)) summary.AppendLine("· " + problem);
            if (problems.Count > 8) summary.AppendLine($"· 另有 {problems.Count - 8} 条问题");
        }

        if (summary.Length == 0) return;

        RefreshAfterDrop();
        // 完整结果写进启动器日志；界面只弹一条非阻塞 toast 摘要（文本过长时换行 / 省略）。
        var full = summary.ToString().TrimEnd();
        var hasProblems = problems.Count > 0 || unsupported.Count > 0;
        AppServices.Log("拖拽导入：" + (hasProblems ? "有问题" : "完成") + Environment.NewLine + full);
        ShowToast(BuildDropToast(full, hasProblems), hasProblems);
    }

    /// <summary>安装一个 Modrinth 整合包（.mrpack / 内容其实是 mrpack 的 .zip），结果写进 summary / problems。</summary>
    private static async Task ImportModpackFileAsync(
        Store store,
        Instance instance,
        string pack,
        StringBuilder summary,
        List<string> problems)
    {
        var name = Path.GetFileName(pack);
        // 整合包安装耗时较长：右下角全局进度显示不确定进度，完成后短暂显示结果。
        var packProgress = GlobalProgress.Begin("安装整合包 " + name);
        try
        {
            var result = await ModPackInstaller.InstallAsync(store, instance, pack);
            summary.AppendLine($"整合包「{name}」：成功 {result.Success} 个文件，失败 {result.Failed} 个文件。");
            if (!string.IsNullOrWhiteSpace(result.Error)) problems.Add($"「{name}」{result.Error}");
            GlobalProgress.End(packProgress, result.Failed > 0 ? "整合包安装完成（部分失败）" : "整合包安装完成");
        }
        catch (Exception ex)
        {
            problems.Add($"整合包「{name}」导入失败：{ex.Message}");
            AppServices.Log($"整合包拖拽导入失败：{name} - {ex}");
            GlobalProgress.End(packProgress, "整合包安装失败");
        }
    }

    /// <summary>安装 CurseForge 整合包 zip（下载其 manifest 里的文件，需要用户自己的 API Key）。</summary>
    private static async Task ImportCurseForgeZipAsync(
        Store store,
        Instance instance,
        string zip,
        StringBuilder summary,
        List<string> problems)
    {
        var name = Path.GetFileName(zip);
        var packProgress = GlobalProgress.Begin("安装 CurseForge 整合包 " + name);
        try
        {
            var result = await AppServices.CurseForge.InstallFromZipAsync(store, instance, zip);
            if (result.Success > 0 || result.Failed > 0)
            {
                summary.AppendLine($"CurseForge 整合包「{name}」：成功 {result.Success} 个文件，失败 {result.Failed} 个文件。");
            }
            if (!string.IsNullOrWhiteSpace(result.Error)) problems.Add($"「{name}」{result.Error}");
            GlobalProgress.End(packProgress, result.Ok ? "整合包安装完成" : "整合包安装未完成");
        }
        catch (Exception ex)
        {
            problems.Add($"CurseForge 整合包「{name}」导入失败：{ex.Message}");
            AppServices.Log($"CurseForge 整合包拖拽导入失败：{name} - {ex}");
            GlobalProgress.End(packProgress, "整合包安装失败");
        }
    }

    /// <summary>把多行导入结果压成适合 toast 的短文案（最多 3-4 行，其余提示查看日志）。</summary>
    private static string BuildDropToast(string summary, bool hasProblems)
    {
        var lines = summary
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !string.Equals(line, "问题：", StringComparison.Ordinal))
            .ToList();
        if (lines.Count == 0)
        {
            return hasProblems ? "拖拽导入完成，但存在问题，详见启动器日志。" : "拖拽导入完成。";
        }

        var keep = hasProblems ? 3 : 4;
        var text = string.Join(Environment.NewLine, lines.Take(keep));
        if (lines.Count > keep) text += Environment.NewLine + "…（完整结果见启动器日志）";
        return text;
    }

    /// <summary>当前版本：优先用版本页选中的版本，没在版本页时回退到「活动版本」。</summary>
    private Instance? ResolveDropInstance()
    {
        if (_vm.CurrentView is InstancesView view && view.SelectedInstance is { } selected) return selected;
        return AppServices.Store.ActiveInstance;
    }

    /// <summary>把拖入的 .jar 复制到版本的 mods/ 目录，并同步模组数量。</summary>
    private static void ImportJars(
        Store store,
        Instance instance,
        string instanceDir,
        IReadOnlyList<string> jars,
        StringBuilder summary,
        List<string> problems)
    {
        var modsDir = Path.Combine(instanceDir, "mods");
        try
        {
            Directory.CreateDirectory(modsDir);
        }
        catch (Exception ex)
        {
            problems.Add("创建 mods 目录失败：" + ex.Message);
            return;
        }

        var imported = 0;
        foreach (var jar in jars)
        {
            var target = Path.Combine(modsDir, Path.GetFileName(jar));
            try
            {
                if (string.Equals(Path.GetFullPath(jar), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    imported++; // 拖进来的文件已经在目标目录里
                    continue;
                }
                File.Copy(jar, target, overwrite: true);
                imported++;
            }
            catch (Exception ex)
            {
                problems.Add($"{Path.GetFileName(jar)} 复制失败：{ex.Message}");
            }
        }

        if (imported == 0) return;

        instance.ModCount = CountJars(modsDir);
        store.Save();
        summary.AppendLine($"已复制 {imported} 个模组到「{instance.Name}」的 mods 目录。");
    }

    private static int CountJars(string modsDir)
    {
        try
        {
            return Directory.EnumerateFiles(modsDir).Count(file => file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>导入后刷新版本页（模组列表 / 数量）与活动版本信息。</summary>
    private void RefreshAfterDrop()
    {
        if (_vm.CurrentView is InstancesView view) view.RefreshData();
        _vm.RefreshActive();
    }

    /* ---------------- 拖拽提示层：拖入文件时淡入的“松开导入”卡片 ---------------- */

    /// <summary>提示层蒙层的目标不透明度（与 XAML 里的 Opacity 保持一致）。</summary>
    private const double DropOverlayDimOpacity = 0.72;

    private bool _dropOverlayVisible;
    private string _dropOverlayHint = "";
    private string _dropOverlayTitle = "";

    /// <summary>
    /// 拖入内容时显示提示层：只在「显示 / 隐藏」切换时播动画，
    /// 连续的 DragOver（拖拽过程中每移动一下都会触发）只更新文字，不重放动画。
    /// <paramref name="loginServer"/> 非空表示这次拖拽是第三方账户登录（而不是导入文件）。
    /// </summary>
    private void ShowDropOverlay(string[] files, string? loginServer)
    {
        // 拖入的 .json / .txt 里解析出认证服务器时也是登录（调用方只在没有可导入文件时才传 loginServer），
        // 之前还要求 files.Length == 0，导致拖 LittleSkin 的 JSON 文件时提示层错误显示成「松开导入」。
        var isLogin = loginServer is not null;
        var hint = isLogin ? BuildLoginHint(loginServer!) : BuildDropHint(ResolveDropInstance(), files);
        var title = isLogin ? "松开登录" : "松开导入";
        if (!string.Equals(hint, _dropOverlayHint, StringComparison.Ordinal))
        {
            _dropOverlayHint = hint;
            DropOverlayText.Text = hint;
        }
        if (!string.Equals(title, _dropOverlayTitle, StringComparison.Ordinal))
        {
            _dropOverlayTitle = title;
            DropOverlayTitle.Text = title;
        }
        DropOverlayTypes.Text = isLogin
            ? "支持 authlib-injector 的 JSON / 文本 / 链接"
            : "支持 .jar 模组、.mrpack / .zip 整合包";
        if (_dropOverlayVisible) return;

        _dropOverlayVisible = true;
        DropOverlay.Visibility = Visibility.Visible;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyDropOverlayState(shown: true);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        DropOverlay.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, DropOverlayDimOpacity, duration) { EasingFunction = ease });
        DropOverlayCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
        // 箭头持续轻微上下浮动：明确提示「把文件拖到这里松手」，拖拽停留时不会显得像卡住。
        var bounce = new DoubleAnimation(0, -7, TimeSpan.FromMilliseconds(620))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        DropOverlayIconShift.BeginAnimation(TranslateTransform.YProperty, bounce);
    }

    /// <summary>拖拽离开窗口时淡出提示层；重复调用安全。</summary>
    private void HideDropOverlay()
    {
        if (!_dropOverlayVisible) return;
        _dropOverlayVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyDropOverlayState(shown: false);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(DropOverlay.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // 淡出途中又拖入文件时不要真的收起（那时动画已被重新接管）。
            if (_dropOverlayVisible) return;
            ApplyDropOverlayState(shown: false);
        };
        DropOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
        DropOverlayCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(DropOverlayCard.Opacity, 0, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(DropOverlayScale.ScaleX, 0.96, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(DropOverlayScale.ScaleY, 0.96, duration) { EasingFunction = ease });
    }

    /// <summary>把提示层直接切到显示 / 隐藏的最终状态（关闭动画、放下文件时用）。</summary>
    private void ApplyDropOverlayState(bool shown)
    {
        // 先清掉动画，否则直接赋值会被动画的保持值盖住。
        DropOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        DropOverlayCard.BeginAnimation(UIElement.OpacityProperty, null);
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        DropOverlayIconShift.BeginAnimation(TranslateTransform.YProperty, null);
        DropOverlayIconShift.Y = 0;
        DropOverlay.Opacity = shown ? DropOverlayDimOpacity : 0;
        DropOverlayCard.Opacity = shown ? 1 : 0;
        DropOverlayScale.ScaleX = shown ? 1 : 0.96;
        DropOverlayScale.ScaleY = shown ? 1 : 0.96;
        DropOverlay.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>提示层副标题：拖入的是第三方登录信息时说明「松开后会打开第三方登录」。</summary>
    private static string BuildLoginHint(string server)
    {
        var host = Uri.TryCreate(server, UriKind.Absolute, out var uri) ? uri.Host : server;
        return $"用 {host} 登录第三方账户，松开后自动填入认证服务器";
    }

    /// <summary>提示层副标题：按拖入的文件类型和目标版本说明「松开后会发生什么」。</summary>
    private static string BuildDropHint(Instance? instance, IReadOnlyList<string> files)
    {
        if (instance is null) return "还没有可用版本，松开后会提示";

        var jars = files.Count(file => HasExtension(file, ".jar"));
        var packs = files.Count(file => HasExtension(file, ".mrpack") || HasExtension(file, ".zip"));
        var target = $"「{instance.Name}」";
        if (jars > 0 && packs > 0) return $"导入 {jars} 个模组、安装 {packs} 个整合包到{target}";
        if (packs > 0) return $"安装整合包到{target}";
        if (jars > 0) return $"导入 {jars} 个模组到{target}的 mods 目录";
        return "仅支持 .jar 模组与 .mrpack 整合包";
    }

    /// <summary>提示层淡入淡出时长：跟随 设置 → 外观 的动画速度（快 120 / 正常 200 / 慢 320 毫秒）。</summary>
    private static TimeSpan AnimationDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 120,
            "慢" => 320,
            _ => 200,
        });

    /// <summary>页面切换动画时长：160–220 毫秒，跟随 设置 → 外观 的动画速度。</summary>
    private static TimeSpan PageAnimationDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 160,
            "慢" => 220,
            _ => 180,
        });

    /// <summary>模态层打开 / 关闭动画时长：120–200 毫秒，跟随 设置 → 外观 的动画速度。</summary>
    private static TimeSpan ModalAnimationDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 120,
            "慢" => 200,
            _ => 160,
        });

    /// <summary>窗口打开动画时长：180–320 毫秒（正常 260），跟随 设置 → 外观 的动画速度。</summary>
    private static TimeSpan WindowOpenDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 180,
            "慢" => 320,
            _ => 260,
        });

}
