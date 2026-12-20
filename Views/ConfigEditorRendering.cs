using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using GHPC_Mod_Manager.ViewModels;

namespace GHPC_Mod_Manager.Views;

internal sealed class ConfigColorizer(FrameworkElement editor) : DocumentColorizingTransformer
{
    private static readonly Regex Tokens = new("""(?<comment>#.*)|(?<header>^\s*\[[^\]]+\])|(?<key>(?:"(?:\\.|[^"\\])*"|'[^']*'|[\w.-]+)(?=\s*=))|(?<str>"(?:\\.|[^"\\])*"|'[^']*')|(?<bool>\b(?:true|false)\b)|(?<number>[-+]?\b\d[\d_.]*(?:[eE][+-]?\d+)?)""", RegexOptions.Compiled);

    protected override void ColorizeLine(DocumentLine line)
    {
        foreach (Match match in Tokens.Matches(CurrentContext.Document.GetText(line)))
        {
            string resource = match.Groups["comment"].Success ? "OnSurfaceVariantBrush" :
                match.Groups["header"].Success ? "WarningBrush" :
                match.Groups["key"].Success ? "AccentBrush" :
                match.Groups["str"].Success ? "SuccessBrush" : "OnSurfaceBrush";
            if (editor.TryFindResource(resource) is not Brush brush) continue;
            int start = line.Offset + match.Index;
            ChangeLinePart(start, start + match.Length, part =>
            {
                part.TextRunProperties.SetForegroundBrush(brush);
                if (match.Groups["bool"].Success || match.Groups["number"].Success)
                {
                    var font = part.TextRunProperties.Typeface;
                    part.TextRunProperties.SetTypeface(new Typeface(font.FontFamily, font.Style, FontWeights.Bold, font.Stretch));
                }
            });
        }
    }
}

internal sealed class ConfigCompletion(ModConfigurationViewModel.Suggestion item) : ICompletionData
{
    public ImageSource? Image => null;
    public string Text => item.Text;
    public object Content => Text;
    public object Description => item.Description;
    public double Priority => 0;
    public void Complete(TextArea area, ISegment segment, EventArgs args)
    {
        var doc = area.Document;
        int length = segment.Length;
        if (segment.EndOffset < doc.TextLength && doc.GetCharAt(segment.EndOffset) == '"' && Text.EndsWith('"')) length++;
        doc.Replace(segment.Offset, length, Text);
    }
}
