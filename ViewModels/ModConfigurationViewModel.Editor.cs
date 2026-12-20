using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GHPC_Mod_Manager.Helpers;
using GHPC_Mod_Manager.Resources;
using System.IO;

namespace GHPC_Mod_Manager.ViewModels;

public partial class ModConfigurationViewModel
{
    [ObservableProperty] private bool _ready;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _codeMode;
    [ObservableProperty] private bool _scoped = true;
    [ObservableProperty] private bool _readOnlyCode;
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private string _diagnostic = "";
    private string _projection = "";
    private bool _formValid;
    public bool HasChanges => _editor.Dirty || (CodeMode ? Code != _projection : _editor.FormChanged());
    public bool WarnFull => !Scoped || _editor.FullChanges;

    private void RefreshForm()
    {
        var items = _editor.Form();
        Configuration.Clear();
        foreach (var item in items) Configuration.Add(item);
        HasConfiguration = Configuration.Count != 0;
        UpdateFilteredConfigurationCount();
        _formValid = true;
    }

    private void ShowCode(bool scoped)
    {
        try
        {
            _projection = _editor.Project(scoped);
            Diagnostic = scoped && _projection.Length == 0 ? Strings.CfgMissing : "";
        }
        catch (InvalidDataException ex) when (scoped)
        {
            _loggingService.LogError(ex, Strings.ConfigurationLoadError, ModId);
            _projection = "";
            Diagnostic = Strings.CfgInvalidFile;
        }
        Scoped = scoped;
        ReadOnlyCode = scoped && _projection.Length == 0;
        Code = _projection;
        CodeMode = true;
        OnPropertyChanged(nameof(WarnFull));
        StatusMessage = _editor.Dirty ? Strings.CfgDirty : Strings.CfgHint;
    }

    [RelayCommand]
    private void SwitchEditor()
    {
        try
        {
            if (CodeMode)
            {
                if (!ReadOnlyCode) _editor.Accept(Code, Scoped);
                RefreshForm();
                CodeMode = false;
                StatusMessage = _editor.Dirty ? Strings.CfgDirty : string.Format(Strings.ConfigurationItemsLoaded, Configuration.Count);
            }
            else
            {
                if (_formValid) _editor.AcceptForm();
                ShowCode(Scoped);
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }

    [RelayCommand]
    private void ToggleScope()
    {
        try
        {
            if (!ReadOnlyCode) _editor.Accept(Code, Scoped);
            ShowCode(!Scoped);
        }
        catch (Exception ex) { ReportError(ex); }
        finally { OnPropertyChanged(nameof(Scoped)); }
    }

    public void CheckCode()
    {
        if (!CodeMode || ReadOnlyCode) return;
        try
        {
            _editor.Validate(Code, Scoped);
            Diagnostic = "";
        }
        catch (InvalidDataException ex) { Diagnostic = ex.Message; }
        catch (Exception ex) { ReportError(ex); }
    }

    private void ReportError(Exception ex)
    {
        _loggingService.LogError(ex, Strings.ConfigurationSaveError, ModId);
        StatusMessage = ex.Message;
    }

    private async Task<bool> SaveConfigurationAsync()
    {
        if (Busy || !Ready) return false;
        try
        {
            Busy = true;
            if (CodeMode)
            {
                if (!ReadOnlyCode) _editor.Accept(Code, Scoped);
            }
            else if (_formValid) _editor.AcceptForm();
            else return false;

            if (_editor.FullChanges && !await MessageDialogHelper.ConfirmAsync(Strings.CfgConfirm, Strings.Warning))
                return false;
            await _editor.SaveAsync();
            RefreshForm();
            if (CodeMode) ShowCode(Scoped);
            StatusMessage = Strings.ConfigurationSaved;
            return true;
        }
        catch (Exception ex) { ReportError(ex); return false; }
        finally { Busy = false; }
    }
}
