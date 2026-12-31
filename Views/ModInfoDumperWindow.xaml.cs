using GHPC_Mod_Manager.ViewModels;
using System.Windows;

namespace GHPC_Mod_Manager.Views;

public partial class ModInfoDumperWindow : Window
{
    public ModInfoDumperWindow()
    {
        InitializeComponent();
        DialogBounds.Attach(this);
        DataContext = App.GetService<ModInfoDumperViewModel>();
    }
}
