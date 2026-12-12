using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

public partial class GamesWindow : Window
{
    public GamesWindow(Store store, string sub)
    {
        InitializeComponent();
        Host.Content = new GamesView(store, sub);
        Title = sub switch
        {
            "saves" => "单人存档",
            "join" => "联机",
            "server" => "开服",
            "servers" => "服务器",
            "multi" => "多开",
            _ => "游戏",
        };
    }
}
