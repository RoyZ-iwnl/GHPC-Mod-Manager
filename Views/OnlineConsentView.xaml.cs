using GHPC_Mod_Manager.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace GHPC_Mod_Manager.Views;

public partial class OnlineConsentView : UserControl
{
    public OnlineConsentView() => InitializeComponent();

    private async void Recover_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not OnlineConsentViewModel vm) return;
        var recovery = vm.RecoverAsync(RecoveryCode.Password);
        RecoveryCode.Clear();
        await recovery;
    }

    private void RecoveryCode_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue) ((PasswordBox)sender).Clear();
    }
}
