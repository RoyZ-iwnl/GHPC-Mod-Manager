using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace GHPC_Mod_Manager.ViewModels;

public partial class ModConfigurationViewModel
{
    internal record Suggestion(string Text, string Description);
    private static readonly Regex Header = new(@"(?m)^[ \t]*\[([^\]\r\n]+)\][ \t]*(?:#.*)?\r?$", RegexOptions.Compiled);

    internal IEnumerable<Suggestion> Suggest(string prefix, string suffix, out int replace)
    {
        replace = 0;
        var line = prefix[(prefix.LastIndexOf('\n') + 1)..].TrimStart();
        if (line.StartsWith('#') || line.StartsWith('[')) return [];
        var header = Header.Matches(prefix).LastOrDefault();
        if (header == null) return [];
        var section = header.Groups[1].Value.Trim();
        var items = Configuration.Where(i => i.IsConfigurationItem && i.SectionName == section);
        int equals = line.IndexOf('=');
        if (equals == -1)
        {
            replace = line.Length;
            var filter = line.Trim('"', '\'');
            string rest = suffix.Contains('=') ? "" : " = ";
            return items.Where(i => i.OriginalKey.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                .Select(i => new Suggestion(JsonConvert.ToString(i.OriginalKey) + rest, i.DisplayName + "\n" + i.Comment));
        }
        var key = line[..equals].Trim().Trim('"', '\'');
        var field = items.FirstOrDefault(i => i.OriginalKey == key);
        var value = line[(equals + 1)..].TrimStart();
        if (value.Contains('#')) return [];
        var part = value[(Math.Max(value.LastIndexOf(','), value.LastIndexOf('[')) + 1)..].TrimStart();
        replace = part.Length;
        if (field?.IsBooleanType == true || field == null)
            return new[] { "true", "false" }.Where(b => b.StartsWith(part, StringComparison.OrdinalIgnoreCase))
                .Select(b => new Suggestion(b, field?.DisplayName ?? key));
        string description = field.DisplayName + "\n" + field.Comment;
        var options = field.IsMultipleChoiceType ? field.MultipleChoiceOptions.Select(o => o.Name) : field.ChoiceOptions;
        return options.Where(o => o.StartsWith(part.Trim('"', '\''), StringComparison.OrdinalIgnoreCase))
            .Select(JsonConvert.ToString).Where(o => !value.Contains(o))
            .Select(o => new Suggestion(field.IsMultipleChoiceType && !value.StartsWith('[') ? $"[ {o} ]" : o, description));
    }
}
