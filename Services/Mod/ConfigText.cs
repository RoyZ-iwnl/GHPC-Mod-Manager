using System.IO;
using GHPC_Mod_Manager.Resources;
using Tomlyn;
using Tomlyn.Syntax;

namespace GHPC_Mod_Manager.Services.Mod;

internal sealed class ConfigText
{
    internal record Section(string Name, int Start, int End, TableSyntaxBase Table);
    internal readonly List<Section> Sections = new();
    internal readonly string Text;
    private readonly DocumentSyntax _document;
    private string NewLine => Text.Contains("\r\n") ? "\r\n" : "\n";

    // MelonLoader 会写出 T72ÜV1 等非 ASCII 裸键。只在解析副本中替换报错的键，
    // 保持每个字符的偏移不变，读取键名和写回文件时仍使用原文。
    private static DocumentSyntax Parse(string text)
    {
        var document = Toml.Parse(text);
        if (!document.HasErrors) return document;

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        char[]? copy = null;
        foreach (var error in document.Diagnostics)
        {
            int offset = error.Span.Start.Offset;
            if ((uint)offset >= text.Length || text[offset] <= 127) continue;
            int start = text.LastIndexOf('\n', offset) + 1;
            while (text[start] is ' ' or '\t') start++;
            int end = start;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '-')) end++;
            if (offset >= end || !text.AsSpan(end).TrimStart().StartsWith("=")) continue;
            string key = text[start..end];
            if (!aliases.TryGetValue(key, out var alias))
            {
                // 不与原有裸键或其他别名冲突；同名键复用别名，保留重复键检查。
                alias = FindAlias(text, key, aliases.Values);
                if (alias == null) continue;
                aliases.Add(key, alias);
            }
            copy ??= text.ToCharArray();
            alias.CopyTo(0, copy, start, alias.Length);
        }
        return copy == null ? document : Toml.Parse(new string(copy));
    }

    private static string? FindAlias(string text, string key, ICollection<string> used)
    {
        const string alphabet = "_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-";
        var chars = key.ToCharArray();
        foreach (char c in alphabet)
        {
            for (int i = 0; i < key.Length; i++)
                if (key[i] > 127) chars[i] = c;
            var candidate = new string(chars);
            if (!used.Contains(candidate) && !System.Text.RegularExpressions.Regex.IsMatch(text,
                    $"(?m)^[ \\t]*[\"']?{candidate}[\"']?[ \\t]*=")) return candidate;
        }
        return null;
    }

    internal ConfigText(string text, string[]? validateOnly = null)
    {
        Text = text;
        _document = Parse(text);

        // 使用语法树定位段头，避免把多行字符串、数组里的方括号当成新段。
        var tables = _document.Tables.ToList();
        for (int i = 0; i < tables.Count; i++)
        {
            var table = tables[i];
            int start = table.OpenBracket!.Span.Start.Offset;
            int end = i + 1 < tables.Count ? tables[i + 1].OpenBracket!.Span.Start.Offset : text.Length;
            if (end < text.Length) end = text.LastIndexOf('\n', end - 1) + 1;
            Sections.Add(new(table.Name?.ToString().Trim() ?? "", text.LastIndexOf('\n', start) + 1, end, table));
        }

        // 可视化和局部编辑不应因其他 Mod 的非标准配置而失效。
        if (!_document.HasErrors) return;
        foreach (var error in _document.Diagnostics)
        {
            if (validateOnly != null && !Target(validateOnly).Any(s =>
                    error.Span.Start.Offset >= s.Start && (error.Span.Start.Offset < s.End || s.End == Text.Length)))
                continue;
            throw new InvalidDataException(string.Format(Strings.CfgInvalid,
                error.Span.Start.Line + 1, error.Span.Start.Column + 1, error.Message));
        }
    }

    internal string Slice(SyntaxNode node) => Text[node.Span.Start.Offset..(node.Span.End.Offset + 1)];

    internal IEnumerable<Section> Target(string[] names) => Sections.Where(s =>
        names.Contains(s.Name) && Text[s.Table.OpenBracket!.Span.Start.Offset + 1] != '[');

    internal string Extract(string[] names) => string.Concat(Target(names).Select(s => Text[s.Start..s.End]));

    internal string Merge(string[] names, string draft)
    {
        if (draft == Extract(names)) return Text;
        var edit = new ConfigText(draft);
        var original = Target(names).ToArray();
        if (original.Length == 0 || edit._document.KeyValues.Any() ||
            edit.Target(names).Count() != edit.Sections.Count ||
            !original.Select(s => s.Name).SequenceEqual(edit.Sections.Select(s => s.Name)))
            throw new InvalidDataException(Strings.CfgScopeError);

        string result = Text;
        for (int i = original.Length - 1; i >= 0; i--)
        {
            var old = original[i];
            var part = edit.Sections[i];
            string replacement = draft[(i == 0 ? 0 : part.Start)..part.End];
            if (old.End < Text.Length && !replacement.EndsWith('\n')) replacement += NewLine;
            result = result[..old.Start] + replacement + result[old.End..];
        }
        return result;
    }
}
