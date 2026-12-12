using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 独立「皮肤」页面：我的皮肤（经典 / 纤细预览切换）、添加皮肤（选择 / 拖入 PNG）、
/// 选中皮肤 2D 预览、设为启动器头像、打开皮肤目录、空态与无账户提示。
/// 数据与逻辑完全复用账户页的 <see cref="AccountsViewModel"/>（同一个皮肤库 / 同一套 ApplySkin），
/// 这里只额外负责「导入 PNG 到皮肤目录」与预览模型切换。
/// </summary>
public partial class SkinView : UserControl
{
    private readonly AccountsViewModel _vm;
    private readonly Store _store;
    private string? _capePath;

    /// <summary>2D 预览控件（代码创建：经典 / 纤细模型切换只改变它的渲染）。</summary>
    private readonly SkinModelPreview _preview;

    /// <summary>预览模型：false = 经典（Steve / 4 像素手臂），true = 纤细（Alex / 3 像素手臂）。</summary>
    private bool _slim;

    public SkinView(Store store)
    {
        InitializeComponent();
        _store = store;
        _vm = new AccountsViewModel(store, "skins");
        DataContext = _vm;
        // 预览控件用代码创建：皮肤模型（经典 / 纤细）是页面内状态，XAML 里只需一个宿主 Grid。
        _preview = new SkinModelPreview();
        RenderOptions.SetBitmapScalingMode(_preview, BitmapScalingMode.NearestNeighbor);
        _preview.SetBinding(SkinModelPreview.SourceProperty, new Binding("SelectedSkin.Image") { Source = _vm });
        PreviewHost.Children.Add(_preview);
        // Shell 会缓存页面版本：每次重新显示时同步账户（可能在账户页刚添加 / 删除过），
        // 但保留用户当前选中的皮肤（只刷新账户，不重扫皮肤目录）。
        Loaded += (_, _) => _vm.ReloadAccounts();
        ApplyModel();
    }

    /// <summary>Shell 复用页面版本时刷新账户与皮肤库（例如在别的页面把某张皮肤设为头像后）。</summary>
    public void RefreshData() => _vm.Refresh();

    /* ---------------- 预览模型切换（只影响 2D 预览渲染） ---------------- */

    private void ModelClassic_Click(object sender, RoutedEventArgs e)
    {
        _slim = false;
        ApplyModel();
    }

    private void ModelSlim_Click(object sender, RoutedEventArgs e)
    {
        _slim = true;
        ApplyModel();
    }

    /// <summary>把模型选择同步到 2D 预览控件与右上角文案。</summary>
    private void ApplyModel()
    {
        if (_preview is null || ModelHint is null) return;
        _preview.Model = _slim ? "slim" : "classic";
        ModelHint.Text = _slim ? "纤细模型 · Alex" : "经典模型 · Steve";
    }

    /* ---------------- 添加皮肤：文件选择 / 拖放 PNG ---------------- */

    /// <summary>右上角（以及空态里的）「＋ 添加皮肤」：选择一个或多个 PNG 复制进皮肤库。</summary>
    private void PickSkin_Click(object sender, RoutedEventArgs e) => AddSkin_Click(sender, e);

    private void SaveSkin_Click(object sender, RoutedEventArgs e)
    {
        var account = _vm.ActiveAccount?.Account;
        var skin = _vm.SelectedSkin;
        if (account is null) { SetImportStatus("先添加并选择一个账户，再保存皮肤。", warning: true); return; }
        if (skin is null) { SetImportStatus("先选择一张皮肤图片。", warning: true); return; }
        account.SkinPath = skin.FilePath;
        account.AvatarPath = skin.FilePath;
        _store.Save();
        SetImportStatus($"已保存皮肤到账户「{account.Name}」。", warning: false);
    }

    private void PickCape_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择披风 PNG",
            Filter = "披风图片 (*.png)|*.png",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        _capePath = dialog.FileName;
        CapeStatus.Text = "已选择披风：" + Path.GetFileName(_capePath);
    }

    private void SaveCape_Click(object sender, RoutedEventArgs e)
    {
        var account = _vm.ActiveAccount?.Account;
        if (account is null) { CapeStatus.Text = "先添加并选择一个账户，再保存披风。"; return; }
        if (string.IsNullOrWhiteSpace(_capePath) || !File.Exists(_capePath)) { CapeStatus.Text = "先选择披风 PNG。"; return; }
        account.CapePath = _capePath;
        _store.Save();
        CapeStatus.Text = $"已保存披风到账户「{account.Name}」。";
    }

        private void AddSkin_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "添加皮肤",
            Filter = "皮肤图片 (*.png)|*.png",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        ImportSkins(dialog.FileNames);
    }

    private void OpenSkinFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenSkinFolder();

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        _vm.ReloadSkins();
        SetImportStatus($"已重新扫描皮肤目录，共 {_vm.Skins.Count} 张皮肤。", warning: false);
    }

    private void Page_DragEnter(object sender, DragEventArgs e) => HandleDragOver(e);

    private void Page_DragOver(object sender, DragEventArgs e) => HandleDragOver(e);

    private void HandleDragOver(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
        if (files.Any(IsPng))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            ShowDropOverlay(true);
        }
    }

    private string[] GetPngFiles(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return Array.Empty<string>();
        var files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
        return files.Where(IsPng).ToArray();
    }

    private static bool IsPng(string path)
    {
        try
        {
            if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                return false;
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[8];
            return stream.Read(header) == 8
                && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;
        }
        catch
        {
            return false;
        }
    }
    private void Page_DragLeave(object sender, DragEventArgs e) => ShowDropOverlay(false);

    private void Page_Drop(object sender, DragEventArgs e)
    {
        var pngs = GetPngFiles(e);
        if (pngs.Length == 0) return; // 交给主窗口处理 .jar / .mrpack
        e.Handled = true;
        ShowDropOverlay(false);
        ImportSkins(pngs);
    }

    private void ShowDropOverlay(bool shown)
    {
        if (DropOverlay is null) return;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (DropOverlay.Visibility != visibility) DropOverlay.Visibility = visibility;
    }

    /* ---------------- 第三方皮肤站：上传皮肤 / 披风 ---------------- */

    private async void UploadSkin_Click(object sender, RoutedEventArgs e)
    {
        var skin = _vm.SelectedSkin;
        if (skin is null || !File.Exists(skin.FilePath))
        {
            SetImportStatus("先选择一张本地皮肤，再上传。", warning: true);
            return;
        }
        await UploadToSkinServerAsync(skin.FilePath, isCape: false);
    }

    private async void UploadCape_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择披风 PNG",
            Filter = "披风图片 (*.png)|*.png",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await UploadToSkinServerAsync(dialog.FileName, isCape: true);
    }

    private async Task UploadToSkinServerAsync(string path, bool isCape)
    {
        var account = _vm.ActiveAccount?.Account;
        if (account is null)
        {
            SetImportStatus("先添加并登录一个第三方账户，再上传皮肤 / 披风。", warning: true);
            return;
        }
        if (!string.Equals(account.Type, "thirdparty", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(account.Type, "authlib", StringComparison.OrdinalIgnoreCase))
        {
            SetImportStatus("微软账户不支持在此上传皮肤 / 披风；请使用第三方皮肤站账户，或在官方启动器更换。", warning: true);
            return;
        }
        var token = AccountTokens.Get(account.Id);
        if (string.IsNullOrWhiteSpace(token))
        {
            SetImportStatus("登录已过期，请到账户页重新登录后再上传。", warning: true);
            return;
        }
        var baseUrl = (account.AuthlibUrl ?? "").Trim().TrimEnd('/');
        if (baseUrl.Length == 0)
        {
            SetImportStatus("该账户未记录认证服务器地址，无法上传。", warning: true);
            return;
        }

        var endpoint = baseUrl + (isCape ? "/api/cape" : "/api/skin");
        SetImportStatus(isCape ? "正在上传披风…" : "正在上传皮肤…", warning: false);
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var form = new System.Net.Http.MultipartFormDataContent();
            var bytes = await File.ReadAllBytesAsync(path);
            var file = new System.Net.Http.ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            form.Add(file, "file", Path.GetFileName(path));
            if (!isCape)
            {
                form.Add(new System.Net.Http.StringContent(_slim ? "slim" : "classic"), "model");
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                SetImportStatus(isCape ? "披风已上传到皮肤站。" : "皮肤已上传到皮肤站。", warning: false);
                return;
            }
            var body = await response.Content.ReadAsStringAsync();
            SetImportStatus($"上传失败（{(int)response.StatusCode}）：{TrimServerMessage(body)}", warning: true);
        }
        catch (Exception ex)
        {
            SetImportStatus("上传失败：" + ex.Message, warning: true);
        }
    }

    private static string TrimServerMessage(string? body)
    {
        var text = (body ?? "").Trim();
        if (text.Length == 0) return "服务器未返回详细信息";
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    /* ---------------- 皮肤导入：校验 + 去重复制 + 刷新 ---------------- */

    /// <summary>
    /// 把选中的 / 拖入的 PNG 复制进皮肤目录并刷新列表：
    /// 只接受能解码的 PNG；同名文件自动加序号；已在皮肤目录里的文件不重复复制。
    /// 非标准尺寸（非 64 的整数倍）只提示，不阻止导入。
    /// </summary>
    private void ImportSkins(IReadOnlyList<string> sources)
    {
        if (sources is null || sources.Count == 0) return;

        var added = new List<string>();
        var problems = new List<string>();
        string? lastPath = null;

        foreach (var source in sources)
        {
            var name = Path.GetFileName(source);
            if (!File.Exists(source))
            {
                problems.Add($"{name}：文件不存在");
                continue;
            }
            if (!IsPng(source))
            {
                problems.Add($"{name}：只支持 PNG 皮肤图片");
                continue;
            }
            if (!TryReadSkinSize(source, out var width, out var height))
            {
                problems.Add($"{name}：无法读取（不是有效的 PNG 图片）");
                continue;
            }

            try
            {
                var target = CopyIntoLibrary(source);
                added.Add(Path.GetFileNameWithoutExtension(target));
                lastPath = target;
                if (!IsStandardSkinSize(width, height))
                {
                    problems.Add($"{name}：尺寸 {width}×{height} 不是标准的 64×64 / 64×32，预览可能不完整");
                }
            }
            catch (Exception ex)
            {
                AppServices.Log($"添加皮肤失败：{name} - {ex.Message}");
                problems.Add($"{name}：复制失败（{ex.Message}）");
            }
        }

        // 重新读取皮肤目录；选中最后导入的一张，让预览立刻切到刚添加的皮肤。
        _vm.ReloadSkins();
        if (lastPath is not null)
        {
            _vm.SelectedSkin = _vm.Skins.FirstOrDefault(row =>
                string.Equals(row.FilePath, lastPath, StringComparison.OrdinalIgnoreCase)) ?? _vm.SelectedSkin;
        }

        var message = added.Count > 0
            ? $"已添加 {added.Count} 张皮肤：{string.Join("、", added.Take(3))}{(added.Count > 3 ? " 等" : "")}。"
            : "";
        if (problems.Count > 0)
        {
            if (message.Length > 0) message += Environment.NewLine;
            message += string.Join(Environment.NewLine, problems.Take(3))
                       + (problems.Count > 3 ? Environment.NewLine + $"…另有 {problems.Count - 3} 条提示" : "");
        }
        SetImportStatus(message, problems.Count > 0);
    }

    /// <summary>把一张 PNG 复制进皮肤目录；已在该目录里的文件直接返回原路径，同名文件自动加序号。</summary>
    private string CopyIntoLibrary(string source)
    {
        var skinsDir = _vm.SkinsDirectory;
        Directory.CreateDirectory(skinsDir);

        var sourceFull = Path.GetFullPath(source);
        var skinsFull = Path.GetFullPath(skinsDir).TrimEnd(Path.DirectorySeparatorChar);
        var sourceDir = (Path.GetDirectoryName(sourceFull) ?? "").TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(sourceDir, skinsFull, StringComparison.OrdinalIgnoreCase)) return sourceFull;

        // 文件名来自用户：先过一遍安全文件名字符，避免非法字符 / 结尾点号导致写入失败。
        var baseName = Paths.SafeFolderName(Path.GetFileNameWithoutExtension(source), "skin");
        var target = Path.Combine(skinsDir, baseName + ".png");
        var index = 2;
        while (File.Exists(target))
        {
            target = Path.Combine(skinsDir, $"{baseName} ({index}).png");
            index++;
        }

        File.Copy(sourceFull, target, overwrite: false);
        return target;
    }

    /// <summary>读取 PNG 尺寸；文件损坏 / 不是图片时返回 false。</summary>
    private static bool TryReadSkinSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            var decoder = BitmapDecoder.Create(new Uri(path, UriKind.Absolute),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return false;
            var frame = decoder.Frames[0];
            width = frame.PixelWidth;
            height = frame.PixelHeight;
            return width > 0 && height > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>标准皮肤尺寸：64×64（含 128 / 256 等高清整数倍）或 64×32（高清则 2:1）。</summary>
    private static bool IsStandardSkinSize(int width, int height)
        => width % 64 == 0 && (height == width || height * 2 == width);

    /// <summary>页面内的导入结果提示（非阻塞）；warning 时用警示色。</summary>
    private void SetImportStatus(string message, bool warning)
    {
        if (ImportStatus is null) return;
        ImportStatus.Text = message;
        ImportStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        ImportStatus.SetResourceReference(TextBlock.ForegroundProperty, warning ? "RedBrush" : "GreenBrush");
    }
}

/// <summary>
/// 2D 皮肤预览：用皮肤贴图拼出头 / 身体 / 手臂 / 腿（像素风）。
/// 与账户页的 <see cref="LivelyCraft.Controls.SkinPreview"/> 一致，但支持经典（Steve，4 宽手臂）
/// 与纤细（Alex，3 宽手臂）两种模型——皮肤 PNG 本身不记录模型，所以由「我的皮肤」里的切换决定预览形态。
/// </summary>
public sealed class SkinModelPreview : Grid
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(SkinModelPreview),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnAppearanceChanged));

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(string), typeof(SkinModelPreview),
        new FrameworkPropertyMetadata("classic", FrameworkPropertyMetadataOptions.AffectsRender, OnAppearanceChanged));

    private readonly Viewport3D _viewport = new();
    private readonly ModelVisual3D _root = new();
    private readonly AxisAngleRotation3D _rotation = new(new Vector3D(0, 1, 0), 24);
    private Point _dragStart;
    private double _angleStart;
    private bool _dragging;

    public SkinModelPreview()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _viewport.Camera = new PerspectiveCamera(new Point3D(0, 1.0, 4.4), new Vector3D(0, 0, -4.4), new Vector3D(0, 1, 0), 42);
        _viewport.Children.Add(new ModelVisual3D
        {
            Content = new Model3DGroup
            {
                Children =
                {
                    new AmbientLight(Color.FromRgb(0x8A, 0x8A, 0x8A)),
                    new DirectionalLight(Colors.White, new Vector3D(-0.4, -0.6, -1)),
                    new DirectionalLight(Color.FromRgb(0x60, 0x60, 0x60), new Vector3D(0.5, 0.3, 1)),
                },
            },
        });
        _root.Transform = new RotateTransform3D(_rotation);
        _viewport.Children.Add(_root);
        Children.Add(_viewport);

        MouseLeftButtonDown += (_, e) =>
        {
            _dragging = true;
            _dragStart = e.GetPosition(this);
            _angleStart = _rotation.Angle;
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            var dx = e.GetPosition(this).X - _dragStart.X;
            _rotation.Angle = _angleStart + dx * 0.7;
        };
        MouseLeftButtonUp += (_, _) =>
        {
            _dragging = false;
            ReleaseMouseCapture();
        };
        Loaded += (_, _) => Rebuild();
    }

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string Model
    {
        get => GetValue(ModelProperty) as string ?? "classic";
        set => SetValue(ModelProperty, value);
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((SkinModelPreview)d).Rebuild();

    private void Rebuild()
    {
        _root.Children.Clear();
        if (Source is not BitmapSource bmp || bmp.PixelWidth <= 0) return;

        var scale = bmp.PixelWidth / 64.0;
        var legacy = bmp.PixelHeight * 2 == bmp.PixelWidth;
        var slim = string.Equals(Model, "slim", StringComparison.OrdinalIgnoreCase);
        var armWidthPx = slim ? 3 : 4;

        // 头部 8×8×8（像素坐标 → 1/16 单位）
        AddBox(bmp, new Point3D(0, 28, 0), 8, 8, 8, scale, legacy,
            8, 8, 24, 8, 0, 8, 16, 8, 8, 0, 16, 0);
        // 身体 8×12×4
        AddBox(bmp, new Point3D(0, 18, 0), 8, 12, 4, scale, legacy,
            20, 20, 32, 20, 16, 20, 28, 20, 20, 16, 28, 16);
        // 右臂（观察者左侧）
        AddBox(bmp, new Point3D(-6, 18, 0), armWidthPx, 12, 4, scale, legacy,
            44, 20, 52, 20, 40, 20, 48, 20, 44, 16, 48, 16);
        // 左臂
        if (legacy)
        {
            AddBox(bmp, new Point3D(6, 18, 0), armWidthPx, 12, 4, scale, true,
                44, 20, 52, 20, 40, 20, 48, 20, 44, 16, 48, 16);
        }
        else
        {
            AddBox(bmp, new Point3D(6, 18, 0), armWidthPx, 12, 4, scale, false,
                36, 52, 44, 52, 32, 52, 40, 52, 36, 48, 40, 48);
        }
        // 右腿
        AddBox(bmp, new Point3D(-2, 6, 0), 4, 12, 4, scale, legacy,
            4, 20, 12, 20, 0, 20, 8, 20, 4, 16, 8, 16);
        // 左腿
        if (legacy)
        {
            AddBox(bmp, new Point3D(2, 6, 0), 4, 12, 4, scale, true,
                4, 20, 12, 20, 0, 20, 8, 20, 4, 16, 8, 16);
        }
        else
        {
            AddBox(bmp, new Point3D(2, 6, 0), 4, 12, 4, scale, false,
                20, 52, 28, 52, 16, 52, 24, 52, 20, 48, 24, 48);
        }
    }

    /// <summary>添加一个带 6 面贴图的立方体；坐标为皮肤像素坐标，位置按 1/16 单位缩放。</summary>
    private void AddBox(BitmapSource bmp, Point3D centerPx, int widthPx, int heightPx, int depthPx, double scale,
        bool legacy, int frontX, int frontY, int backX, int backY, int rightX, int rightY, int leftX, int leftY,
        int topX, int topY, int bottomX, int bottomY)
    {
        var w = widthPx / 16.0;
        var h = heightPx / 16.0;
        var d = depthPx / 16.0;
        var cx = centerPx.X / 16.0;
        var cy = centerPx.Y / 16.0;
        var cz = centerPx.Z / 16.0;

        AddFace(centerPx, w, h, d, cx, cy, cz, Face.Front, frontX, frontY, widthPx, heightPx);
        AddFace(centerPx, w, h, d, cx, cy, cz, Face.Back, backX, backY, widthPx, heightPx);
        AddFace(centerPx, w, h, d, cx, cy, cz, Face.Right, rightX, rightY, depthPx, heightPx);
        AddFace(centerPx, w, h, d, cx, cy, cz, Face.Left, leftX, leftY, depthPx, heightPx);
        AddFace(centerPx, w, h, d, cx, cy, cz, Face.Top, topX, topY, widthPx, depthPx);
        AddFace(centerPx, w, h, d, cx, cy, cz, Face.Bottom, bottomX, bottomY, widthPx, depthPx);

        void AddFace(Point3D _, double bw, double bh, double bd, double ox, double oy, double oz,
            Face face, int tx, int ty, int tw, int th)
        {
            if (legacy && (ty + th > bmp.PixelHeight || tx + tw > bmp.PixelWidth)) return;
            var cropX = (int)Math.Round(tx * scale);
            var cropY = (int)Math.Round(ty * scale);
            var cropW = Math.Max(1, (int)Math.Round(tw * scale));
            var cropH = Math.Max(1, (int)Math.Round(th * scale));
            if (cropX < 0 || cropY < 0 || cropX + cropW > bmp.PixelWidth || cropY + cropH > bmp.PixelHeight) return;
            var crop = new CroppedBitmap(bmp, new Int32Rect(cropX, cropY, cropW, cropH));
            var mesh = BuildFace(face, bw, bh, bd, ox, oy, oz);
            var brush = new ImageBrush(crop) { Stretch = Stretch.Fill };
            var material = new DiffuseMaterial(brush);
            var geometry = new GeometryModel3D(mesh, material);
            _root.Children.Add(new ModelVisual3D { Content = geometry });
        }
    }

    private enum Face { Front, Back, Left, Right, Top, Bottom }

    private static MeshGeometry3D BuildFace(Face face, double w, double h, double d, double ox, double oy, double oz)
    {
        var x0 = ox - w / 2; var x1 = ox + w / 2;
        var y0 = oy - h / 2; var y1 = oy + h / 2;
        var z0 = oz - d / 2; var z1 = oz + d / 2;
        Point3D a, b, c, e;
        switch (face)
        {
            case Face.Front: a = new(x0, y1, z1); b = new(x0, y0, z1); c = new(x1, y0, z1); e = new(x1, y1, z1); break;
            case Face.Back: a = new(x1, y1, z0); b = new(x1, y0, z0); c = new(x0, y0, z0); e = new(x0, y1, z0); break;
            case Face.Right: a = new(x1, y1, z1); b = new(x1, y0, z1); c = new(x1, y0, z0); e = new(x1, y1, z0); break;
            case Face.Left: a = new(x0, y1, z0); b = new(x0, y0, z0); c = new(x0, y0, z1); e = new(x0, y1, z1); break;
            case Face.Top: a = new(x0, y1, z0); b = new(x0, y1, z1); c = new(x1, y1, z1); e = new(x1, y1, z0); break;
            default: a = new(x0, y0, z1); b = new(x0, y0, z0); c = new(x1, y0, z0); e = new(x1, y0, z1); break;
        }

        var mesh = new MeshGeometry3D();
        mesh.Positions = new Point3DCollection { a, b, c, e };
        mesh.TextureCoordinates = new PointCollection { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
        mesh.TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 };
        return mesh;
    }
}