using System.IO;
using System.Text;
using GHPC_Mod_Manager.Resources;
using GHPC_Mod_Manager.ViewModels;
using Newtonsoft.Json;
using Tomlyn.Syntax;

namespace GHPC_Mod_Manager.Services.Mod;

/// <summary>每个配置窗口独享一份原始文件快照和编辑草稿。</summary>
public interface IConfigEditorService
{
    Task OpenAsync(string id);
    bool Dirty { get; }
    bool FullChanges { get; }
    string Project(bool scoped);
    void Accept(string text, bool scoped);
    void Validate(string text, bool scoped);
    List<ConfigurationItemViewModel> Form();
    bool FormChanged();
    void AcceptForm();
    Task SaveAsync(bool reset = false);
}

internal sealed class ConfigEditorService(IModManagerService mods, IModI18nService i18n,
    ISettingsService settings, IProcessService process) : IConfigEditorService
{
    private static readonly SemaphoreSlim WriteLock = new(1, 1);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private string PathNow => Path.Combine(settings.Settings.GameRootPath, "UserData", "MelonPreferences.cfg");
    private string _formText = "";
    private string _path = "", _id = "", _original = "", _draft = "";
    private string[] _names = [];
    private byte[] _bytes = [];
    private readonly List<(ConfigurationItemViewModel Item, ValueSyntax Node, string Before)> _fields = [];
    public bool Dirty => _draft != _original;
    public bool FullChanges { get; private set; }

    public async Task OpenAsync(string id)
    {
        _id = id;
        _names = mods.GetConfigSections(id);
        _path = PathNow;
        _bytes = await File.ReadAllBytesAsync(_path);
        _draft = _original = Utf8.GetString(_bytes).TrimStart('\uFEFF');
    }

    public string Project(bool scoped) => scoped ? new ConfigText(_draft, _names).Extract(_names) : _draft;

    public void Validate(string text, bool scoped)
    {
        if (scoped) _ = new ConfigText(_draft, _names).Merge(_names, text);
        else _ = new ConfigText(text);
    }

    public void Accept(string text, bool scoped)
    {
        string next = scoped ? new ConfigText(_draft, _names).Merge(_names, text) : text;
        _ = new ConfigText(next, scoped ? _names : null);
        FullChanges = next != _original && (FullChanges || (!scoped && next != _draft));
        _draft = next;
    }

    public List<ConfigurationItemViewModel> Form()
    {
        _fields.Clear();
        _formText = _draft;
        var doc = new ConfigText(_draft, _names);
        var result = new List<ConfigurationItemViewModel>();
        foreach (var section in doc.Target(_names))
        {
            int cursor = section.Table.CloseBracket!.Span.End.Offset + 1;
            void Comments(int end)
            {
                foreach (var line in _draft[cursor..end].Split('\n'))
                    if (line.TrimStart().StartsWith('#'))
                        result.Add(new(mods.GetLocalizedConfigComment(_id, line.Trim()[1..].Trim())));
            }
            foreach (var entry in section.Table.Items)
            {
                Comments(entry.Key!.Span.Start.Offset);
                var key = doc.Slice(entry.Key).Trim('"', '\'');
                var node = entry.Value!;
                string raw = doc.Slice(node);
                cursor = node.Span.End.Offset + 1;
                int newline = _draft.IndexOf('\n', cursor);
                string suffix = _draft[cursor..(newline < 0 ? _draft.Length : newline)].Trim();
                cursor = newline < 0 ? _draft.Length : newline + 1;
                object value = node switch
                {
                    StringValueSyntax str => str.Value ?? "",
                    BooleanValueSyntax => raw == "true",
                    _ => raw
                };
                var item = new ConfigurationItemViewModel(key, mods.GetLocalizedConfigLabel(_id, key), value,
                    comment: suffix.StartsWith('#') ? mods.GetLocalizedConfigComment(_id, suffix[1..].Trim()) : "")
                    { SectionName = section.Name };
                if (node is ArraySyntax array && i18n.GetMultipleChoiceOptions(_id, key) is { Count: > 0 } options)
                {
                    var selected = array.Items.Select(x => (x.Value as StringValueSyntax)?.Value).OfType<string>().ToList();
                    item.IsMultipleChoiceType = true;
                    item.IsStringType = false;
                    foreach (var option in options.Union(selected))
                        item.MultipleChoiceOptions.Add(new(option, selected.Contains(option)));
                }
                else if (!item.IsBooleanType && i18n.GetSingleChoiceOptions(_id, key) is { Count: > 0 } choices)
                {
                    item.IsChoiceType = true;
                    item.IsStringType = false;
                    item.ChoiceOptions = choices.Union([item.StringValue]).ToList();
                }
                result.Add(item);
                _fields.Add((item, node, Render(item, node)));
            }
            Comments(section.End);
        }
        return result;
    }

    private static string Render(ConfigurationItemViewModel item, ValueSyntax node) =>
        item.IsBooleanType || item.IsMultipleChoiceType ? JsonConvert.SerializeObject(item.GetCurrentValue()) :
        node is StringValueSyntax ? JsonConvert.ToString(item.StringValue ?? "") : item.StringValue ?? "";

    public bool FormChanged() => _fields.Any(f => Render(f.Item, f.Node) != f.Before);

    public void AcceptForm()
    {
        // 倒序只替换修改过的值，保留注释、空行、引号和其他段的原始格式。
        var text = new StringBuilder(_formText);
        foreach (var (item, node, before) in Enumerable.Reverse(_fields))
        {
            string value = Render(item, node);
            if (before == value) continue;
            int start = node.Span.Start.Offset;
            text.Remove(start, node.Span.End.Offset - start + 1).Insert(start, value);
        }
        var next = new ConfigText(text.ToString(), _names);
        if (!new ConfigText(_formText, _names).Sections.Select(s => s.Name).SequenceEqual(next.Sections.Select(s => s.Name)))
            throw new InvalidDataException(Strings.CfgScopeError);
        _draft = next.Text;
    }

    public async Task SaveAsync(bool reset = false)
    {
        if (process.IsGameRunning) throw new InvalidOperationException(Strings.GameRunningCannotOperate);
        string next = _draft;
        if (reset)
        {
            next = _original;
            foreach (var s in new ConfigText(_original, _names).Target(_names).Reverse())
                next = next.Remove(s.Start, s.End - s.Start);
        }
        _ = new ConfigText(next, FullChanges && !reset ? null : _names);
        if (next == _original) return;
        byte[] bytes = Utf8.GetBytes(next);
        if (_bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) bytes = [.. Encoding.UTF8.Preamble, .. bytes];
        await WriteLock.WaitAsync();
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes);
            if (_path != PathNow || !(await File.ReadAllBytesAsync(_path)).SequenceEqual(_bytes))
                throw new IOException(Strings.CfgConflict);
            if (process.IsGameRunning) throw new InvalidOperationException(Strings.GameRunningCannotOperate);
            File.Replace(temp, _path, _path + ".bak");
            _bytes = bytes;
            _draft = _original = next;
            FullChanges = false;
        }
        finally
        {
            WriteLock.Release();
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
