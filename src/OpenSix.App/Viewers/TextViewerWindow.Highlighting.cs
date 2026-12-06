using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using OpenSix.App.Services;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    static readonly Lazy<IHighlightingDefinition> IniDefinition = new(() => LoadDefinition("""
        <SyntaxDefinition name="INI" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="Gray" />
          <Color name="Section" foreground="Blue" />
          <Color name="Attribute" foreground="Purple" />
          <Color name="String" foreground="Green" />
          <RuleSet>
            <Span color="Comment" begin="^\s*[;#]" />
            <Rule color="Section">^\s*\[[^\]]*\]</Rule>
            <Rule color="Attribute">^\s*[^;#=\[]+?(?=\s*=)</Rule>
            <Rule color="String">"[^"]*"|'[^']*'</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """));

    static readonly Lazy<IHighlightingDefinition> ScriptDefinition = new(() => LoadDefinition("""
        <SyntaxDefinition name="SCO disassembly" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="Gray" />
          <Color name="Label" foreground="Purple" />
          <Color name="Address" foreground="Gray" />
          <Color name="Instruction" foreground="Blue" />
          <Color name="Number" foreground="DarkOrange" />
          <Color name="String" foreground="Green" />
          <RuleSet>
            <Span color="Comment" begin=";" />
            <Rule color="Label">\bL_[0-9A-Fa-f]{8}\b</Rule>
            <Rule color="Address">^[0-9A-Fa-f]{8}(?=\s)</Rule>
            <Rule color="Instruction">(?&lt;=^.{10})[a-z][a-z_0-9]*</Rule>
            <Rule color="Number">\b(?:0x[0-9A-Fa-f]+|[0-9]+)\b</Rule>
            <Rule color="String">"(?:[^"\\]|\\.)*"</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """));

    /// <summary>The C-like code GTA V Script Decompiler writes.</summary>
    static readonly Lazy<IHighlightingDefinition> DecompiledScriptDefinition = new(() => LoadDefinition("""
        <SyntaxDefinition name="Decompiled script" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="Gray" />
          <Color name="String" foreground="Green" />
          <Color name="Number" foreground="DarkOrange" />
          <Color name="Keyword" foreground="Blue" />
          <RuleSet>
            <Span color="Comment" begin="//" />
            <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
            <Span color="String">
              <Begin>"</Begin>
              <End>"</End>
              <RuleSet>
                <Span begin="\\" end="." />
              </RuleSet>
            </Span>
            <Rule color="Keyword">^\s*\#(?:region|endregion)\b</Rule>
            <Keywords color="Keyword">
              <Word>if</Word><Word>else</Word><Word>while</Word><Word>for</Word><Word>do</Word><Word>switch</Word>
              <Word>case</Word><Word>default</Word><Word>break</Word><Word>continue</Word><Word>return</Word><Word>goto</Word>
              <Word>void</Word><Word>int</Word><Word>float</Word><Word>bool</Word><Word>char</Word><Word>var</Word>
              <Word>struct</Word><Word>enum</Word><Word>const</Word><Word>true</Word><Word>false</Word>
            </Keywords>
            <Rule color="Number">\b(?:0x[0-9A-Fa-f]+|[0-9]+(?:\.[0-9]+)?f?)\b</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """));

    HighlightingColorizer? editorColorizer;
    IHighlightingDefinition? highlightingDefinition;

    static IHighlightingDefinition LoadDefinition(string definition)
    {
        using var textReader = new StringReader(definition);
        using var xml = XmlReader.Create(textReader);
        return HighlightingLoader.Load(xml, HighlightingManager.Instance);
    }

    void ApplyHighlighting(bool dark)
    {
        var transformers = Body.TextArea.TextView.LineTransformers;
        if (editorColorizer != null)
        {
            transformers.Remove(editorColorizer);
            editorColorizer = null;
        }
        highlightingDefinition = null;
        if (!showingText)
            return;

        var definition = isXml ? HighlightingManager.Instance.GetDefinitionByExtension(".xml")
            : contentKind is "SCO disassembly" or MainViewModel.Gta6ScriptKind ? ScriptDefinition.Value
            : contentKind == MainViewModel.DecompiledScriptKind ? DecompiledScriptDefinition.Value
            : Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".json" => HighlightingManager.Instance.GetDefinitionByExtension(".json"),
                ".ini" => IniDefinition.Value,
                _ => null,
            };
        if (definition == null)
            return;

        highlightingDefinition = definition;
        editorColorizer = new EditorColorizer(definition, dark, Body.Foreground);
        transformers.Add(editorColorizer);
    }

    sealed class EditorColorizer(IHighlightingDefinition definition, bool dark, Brush foreground)
        : HighlightingColorizer(definition)
    {
        // Light schemes use OpenIV's editor colors: navy tags, blue values, plain attribute names, green italic comments.
        readonly Brush keyword = CreateBrush(dark ? 0x8CC8FFu : 0x000080u);
        readonly Brush attribute = dark ? CreateBrush(0xDFB1F7u) : foreground;
        readonly Brush literal = CreateBrush(dark ? 0xA7DB9Bu : 0x0000FFu);
        readonly Brush number = CreateBrush(dark ? 0xF1C080u : 0x0000FFu);
        readonly Brush comment = CreateBrush(dark ? 0xA4B5C9u : 0x008000u);

        protected override IHighlighter CreateHighlighter(TextView textView, TextDocument document)
        {
            var highlighter = base.CreateHighlighter(textView, document);
            LargeDocuments.WarmUpHighlighting(highlighter, textView.Dispatcher);
            return highlighter;
        }

        protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
        {
            base.ApplyColorToElement(element, color);
            string name = color.Name ?? "";
            Brush brush = name switch
            {
                "Comment" or "Address" => comment,
                "String" or "AttributeValue" or "CData" => literal,
                "FieldName" or "Attribute" or "AttributeName" or "Label" => attribute,
                "Number" or "Entity" or "BrokenEntity" => number,
                "Bool" or "Null" or "Instruction" or "Keyword" or "Section" or "XmlTag" or "XmlDeclaration" or "DocType" => keyword,
                _ => foreground,
            };
            element.TextRunProperties.SetForegroundBrush(brush);
            if (!dark && ReferenceEquals(brush, comment))
                element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyles.Italic,
                    FontWeights.Normal, FontStretches.Normal));
        }
    }
}
