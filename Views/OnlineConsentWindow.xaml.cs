using GHPC_Mod_Manager.ViewModels;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace GHPC_Mod_Manager.Views;

/// <summary>升级用户的首次选择；关闭窗口等同于暂不加入。</summary>
public partial class OnlineConsentWindow : Window
{
    private readonly OnlineConsentViewModel _vm;
    private bool _chosen;
    private bool _closeAttempted;

    public OnlineConsentWindow(OnlineConsentViewModel vm)
    {
        InitializeComponent();
        DialogBounds.Attach(this);
        _vm = vm;
        DataContext = vm;
        vm.ChoiceSaved += (_, _) =>
        {
            _chosen = true;
            Dispatcher.InvokeAsync(Close);
        };
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _chosen) return;
        // 保存失败时允许再次关闭，不把用户困在模态窗口。
        if (_closeAttempted && !_vm.Saving) return;
        e.Cancel = true;
        if (_vm.Saving) return;
        _closeAttempted = true;
        _vm.DeclineCommand.Execute(null);
    }
}
