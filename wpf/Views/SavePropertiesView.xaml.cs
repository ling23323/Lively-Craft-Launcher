using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>存档属性：编辑 level.dat 的世界选项、游戏规则与玩家状态。</summary>
public partial class SavePropertiesView : UserControl
{
    private readonly string _levelFile;
    private NbtTag _root = NbtTag.Compound();
    private NbtTag _data = NbtTag.Compound("Data");
    private readonly List<SaveRuleRow> _rules = new();

    public SavePropertiesView(string worldDir)
    {
        InitializeComponent();
        WorldNameText.Text = Path.GetFileName(worldDir.TrimEnd(Path.DirectorySeparatorChar));
        _levelFile = Path.Combine(worldDir, "level.dat");
        if (!File.Exists(_levelFile))
        {
            StatusText.Text = "找不到 level.dat，这不是一个有效存档。";
            return;
        }
        try
        {
            _root = NbtFile.ReadGzip(_levelFile);
            _data = _root.Child("Data") ?? throw new InvalidDataException("level.dat 缺少 Data 节点。");
            LoadValues();
        }
        catch (Exception ex)
        {
            _data = NbtTag.Compound("Data");
            _root = NbtTag.Compound();
            StatusText.Text = "读取存档失败：" + ex.Message;
        }
    }

    private void LoadValues()
    {
        AllowCommandsSwitch.IsChecked = Byte("allowCommands") != 0;
        StructuresSwitch.IsChecked = Byte("generateStructures") != 0;
        LockedSwitch.IsChecked = Byte("Locked") != 0;
        var difficulty = Byte("Difficulty");
        foreach (var item in DifficultyBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag as string == difficulty.ToString(CultureInfo.InvariantCulture)) DifficultyBox.SelectedItem = item;
        }
        if (DifficultyBox.SelectedItem is null) DifficultyBox.SelectedIndex = 2;
        SpawnText.Text = $"X {Int("SpawnX")} · Y {Int("SpawnY")} · Z {Int("SpawnZ")}";

        var player = _data.Child("Player");
        foreach (var item in GameTypeBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag as string == (player is null ? "0" : Int(player, "GameType").ToString(CultureInfo.InvariantCulture)))
            {
                GameTypeBox.SelectedItem = item;
            }
        }
        if (GameTypeBox.SelectedItem is null) GameTypeBox.SelectedIndex = 0;
        HealthBox.Text = (player is null ? 20 : Float(player, "Health")).ToString("0.##", CultureInfo.InvariantCulture);
        FoodBox.Text = (player is null ? 20 : Int(player, "foodLevel")).ToString(CultureInfo.InvariantCulture);
        XpBox.Text = (player is null ? 0 : Int(player, "XpLevel")).ToString(CultureInfo.InvariantCulture);

        var rules = _data.Child("GameRules")?.Value as List<NbtTag>;
        var wanted = new (string Key, string Label)[]
        {
            ("doDaylightCycle", "昼夜更替"),
            ("doWeatherCycle", "天气变化"),
            ("keepInventory", "死亡保留物品"),
            ("mobGriefing", "生物破坏方块"),
            ("doMobSpawning", "生成生物"),
            ("commandBlockOutput", "命令方块输出"),
            ("naturalRegeneration", "自然回血"),
            ("doFireTick", "火焰蔓延"),
        };
        foreach (var (key, label) in wanted)
        {
            var value = rules?.FirstOrDefault(t => t.Name == key)?.Value as string;
            _rules.Add(new SaveRuleRow { Key = key, Label = label, Value = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) });
        }
        RulesList.ItemsSource = _rules;
    }

    private byte Byte(string name) => _data.Child(name)?.Value is byte b ? b : (byte)0;
    private int Int(string name) => _data.Child(name)?.Value is int i ? i : 0;
    private int Int(NbtTag parent, string name) => parent.Child(name)?.Value is int i ? i : 0;
    private float Float(NbtTag parent, string name) => parent.Child(name)?.Value is float f ? f : 0;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetByte("allowCommands", AllowCommandsSwitch.IsChecked == true ? (byte)1 : (byte)0);
            SetByte("generateStructures", StructuresSwitch.IsChecked == true ? (byte)1 : (byte)0);
            SetByte("Locked", LockedSwitch.IsChecked == true ? (byte)1 : (byte)0);
            var difficulty = byte.TryParse((DifficultyBox.SelectedItem as ComboBoxItem)?.Tag as string, out var d) ? d : (byte)2;
            SetByte("Difficulty", difficulty);

            var rules = _data.Child("GameRules");
            if (rules?.Value is not List<NbtTag> ruleChildren)
            {
                rules = NbtTag.Compound("GameRules");
                if (_data.Value is List<NbtTag> dataChildren) dataChildren.Add(rules);
                ruleChildren = (List<NbtTag>)rules.Value!;
            }
            foreach (var row in _rules)
            {
                var text = row.Value ? "true" : "false";
                var tag = ruleChildren.FirstOrDefault(t => t.Name == row.Key);
                if (tag is null) ruleChildren.Add(new NbtTag { Type = NbtTag.TagString, Name = row.Key, Value = text });
                else tag.Value = text;
            }

            var player = _data.Child("Player");
            if (player?.Value is List<NbtTag> playerChildren)
            {
                var gameType = int.TryParse((GameTypeBox.SelectedItem as ComboBoxItem)?.Tag as string, out var gt) ? gt : 0;
                SetInt(playerChildren, "GameType", gameType);
                SetFloat(playerChildren, "Health", ParseFloat(HealthBox.Text, 20));
                SetInt(playerChildren, "foodLevel", ParseInt(FoodBox.Text, 20));
                SetInt(playerChildren, "XpLevel", ParseInt(XpBox.Text, 0));
            }

            File.Copy(_levelFile, _levelFile + ".bak", overwrite: true);
            NbtFile.WriteGzip(_levelFile, _root);
            MainWindow.Current?.CloseModal(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = "保存失败：" + ex.Message;
            AppServices.Log("保存存档属性失败：" + ex);
        }
    }

    private void SetByte(string name, byte value)
    {
        var tag = _data.Child(name);
        if (tag is null) ((List<NbtTag>)_data.Value!).Add(new NbtTag { Type = NbtTag.TagByte, Name = name, Value = value });
        else tag.Value = value;
    }

    private static void SetInt(List<NbtTag> parent, string name, int value)
    {
        var tag = parent.FirstOrDefault(t => t.Name == name);
        if (tag is null) parent.Add(new NbtTag { Type = NbtTag.TagInt, Name = name, Value = value });
        else tag.Value = value;
    }

    private static void SetFloat(List<NbtTag> parent, string name, float value)
    {
        var tag = parent.FirstOrDefault(t => t.Name == name);
        if (tag is null) parent.Add(new NbtTag { Type = NbtTag.TagFloat, Name = name, Value = value });
        else tag.Value = value;
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static float ParseFloat(string text, float fallback) =>
        float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private void WorldTab_Checked(object sender, RoutedEventArgs e) => Switch(0);
    private void RulesTab_Checked(object sender, RoutedEventArgs e) => Switch(1);
    private void PlayerTab_Checked(object sender, RoutedEventArgs e) => Switch(2);

    private void Switch(int index)
    {
        if (WorldPanel is null) return;
        WorldPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        RulesPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PlayerPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}

public sealed class SaveRuleRow
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public bool Value { get; set; }
}
