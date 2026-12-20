using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using System.ComponentModel;
using GHPC_Mod_Manager.ViewModels;
using GHPC_Mod_Manager.Resources;
using GHPC_Mod_Manager.Helpers;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Search;

namespace GHPC_Mod_Manager.Views;

public partial class ModConfigurationWindow : Window
{
    public ModConfigurationWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        Editor.TextArea.TextView.LineTransformers.Add(new ConfigColorizer(Editor));
        SearchPanel.Install(Editor);
        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is ModConfigurationViewModel old) old.PropertyChanged -= UpdateEditor;
            if (args.NewValue is ModConfigurationViewModel vm) vm.PropertyChanged += UpdateEditor;
        };
        Editor.TextChanged += (_, _) =>
        {
            if (DataContext is not ModConfigurationViewModel vm || vm.Code == Editor.Text) return;
            vm.Code = Editor.Text;
            vm.StatusMessage = vm.HasChanges ? Strings.CfgDirty : Strings.CfgHint;
            _delay.Stop();
            _delay.Start();
        };
        _delay.Tick += (_, _) => { _delay.Stop(); Model.CheckCode(); };
        Editor.TextArea.TextEntered += (_, args) =>
        {
            if (args.Text is " " or "=" or "[" or "," or "\"" || args.Text.Any(char.IsLetter)) ShowSuggestions();
        };
        Editor.PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (args.Key == Key.Space) ShowSuggestions();
            else if (args.Key == Key.S && !Model.Busy) Model.ApplyCommand.Execute(null);
            else return;
            args.Handled = true;
        };
        Closed += (_, _) => { _delay.Stop(); _popup?.Close(); Model.PropertyChanged -= UpdateEditor; };
    }

    private ModConfigurationViewModel Model => (ModConfigurationViewModel)DataContext;
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CompletionWindow? _popup;
    private bool _discard, _confirming;

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _discard || DataContext is not ModConfigurationViewModel vm) return;
        if (vm.Busy || _confirming) { e.Cancel = true; return; }
        if (!vm.HasChanges) return;
        e.Cancel = true;
        _confirming = true;
        _discard = await MessageDialogHelper.ConfirmAsync(Strings.CfgDiscard, Strings.Warning);
        _confirming = false;
        if (_discard) _ = Dispatcher.BeginInvoke(Close);
    }

    private void UpdateEditor(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(Model.Code) && Editor.Text != Model.Code)
        {
            _popup?.Close();
            Editor.Text = Model.Code;
        }
        if (args.PropertyName is nameof(Model.Scoped) or nameof(Model.CodeMode))
        {
            _popup?.Close();
            Editor.Document.UndoStack.ClearAll();
        }
    }

    private void ShowSuggestions()
    {
        if (_popup != null || Editor.IsReadOnly) return;
        var doc = Editor.Document;
        int offset = Editor.CaretOffset;
        int end = doc.GetLineByOffset(offset).EndOffset;
        var items = Model.Suggest(doc.GetText(0, offset), doc.GetText(offset, end - offset), out int replace).ToList();
        if (items.Count == 0) return;
        var popup = new CompletionWindow(Editor.TextArea) { StartOffset = offset - replace };
        foreach (var suggestion in items) popup.CompletionList.CompletionData.Add(new ConfigCompletion(suggestion));
        popup.Closed += (_, _) => _popup = null;
        _popup = popup;
        popup.Show();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = (new WindowInteropHelper(this)).Handle;
        var handleSource = HwndSource.FromHwnd(handle);
        handleSource?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;

        if (msg == WM_GETMINMAXINFO)
        {
            var workArea = SystemParameters.WorkArea;
            var mmi = (MINMAXINFO)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(MINMAXINFO))!;

            mmi.ptMaxPosition.x = (int)workArea.Left;
            mmi.ptMaxPosition.y = (int)workArea.Top;
            mmi.ptMaxSize.x = (int)workArea.Width;
            mmi.ptMaxSize.y = (int)workArea.Height;

            System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
        }

        return IntPtr.Zero;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }
}