using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ScriptWarden.Core;
using WinUIEditor;

namespace ScriptWardenViewer;

internal static class NativeScriptPreview
{
    internal const int HighlightLimit = 1024 * 1024;

    internal static void SetLanguage(Editor editor, ScriptLanguage language, int capturedByteLength)
    {
        string lexerName = capturedByteLength > HighlightLimit ? "null" : language switch
        {
            ScriptLanguage.PowerShell => "powershell",
            ScriptLanguage.Batch => "batch",
            ScriptLanguage.VBScript => "vbscript",
            ScriptLanguage.JScript => "cpp",
            ScriptLanguage.WindowsScriptFile => "xml",
            _ => "null",
        };
        nint lexer = CreateLexer(lexerName);
        if (lexer == 0) throw new InvalidOperationException($"The native {lexerName} lexer is unavailable.");
        // Scintilla takes ownership and releases the previous lexer.
        editor.SetILexer((ulong)(nuint)lexer);
        for (int set = 0; set < 4; set++) editor.SetKeyWords(set, "");
        editor.SetKeyWords(0, language switch
        {
            ScriptLanguage.PowerShell => "begin break catch class clean continue data define do dynamicparam else elseif end enum exit filter finally for foreach from function if in param process return switch throw trap try until using var while workflow",
            ScriptLanguage.Batch => "assoc call cd chdir choice cls cmd color copy date del dir do echo else endlocal erase exist exit for ftype goto if in md mkdir move not path pause popd prompt pushd rd rem ren rename rmdir set setlocal shift start time title type ver verify vol",
            ScriptLanguage.VBScript => "and as byref byval call case class const dim do each else elseif empty end eqv erase error event exit explicit false for function get goto if imp in is let loop mod new next not nothing null on option or preserve private property public randomize redim rem resume select set step stop sub then to true until wend while with xor",
            ScriptLanguage.JScript => "break case catch const continue debugger default delete do else false finally for function if in instanceof let new null return switch this throw true try typeof var void while with",
            _ => "",
        });
        if (language == ScriptLanguage.PowerShell)
        {
            editor.SetKeyWords(1, "add-content clear-content clear-host copy-item export-csv foreach-object format-list format-table get-childitem get-command get-content get-date get-help get-item get-member get-process get-service import-csv import-module invoke-command invoke-expression join-path new-item out-file read-host remove-item select-object set-content set-item set-location set-variable sort-object split-path start-process stop-process test-path where-object write-debug write-error write-host write-output write-verbose write-warning");
            editor.SetKeyWords(2, "cat cd cls copy cp del dir echo foreach ft gc gci gcm get-help gi gm gps group gv help ls measure move mv popd ps pushd pwd rd ren rm rmdir select set sleep sort tee type where write");
        }
        editor.Colourise(0, -1);
    }

    internal static void ApplyStyles(Editor editor, ScriptLanguage language, ElementTheme theme, bool highContrast, double textScale)
    {
        var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[highContrast ? "HighContrast" : theme.ToString()];
        int Color(string key)
        {
            var color = ((SolidColorBrush)palette[key]).Color;
            return color.R | (color.G << 8) | (color.B << 16);
        }
        editor.StyleSetFore((int)StylesCommon.Default, Color("CodeForegroundBrush"));
        editor.StyleSetBack((int)StylesCommon.Default, Color("CodeBackgroundBrush"));
        editor.StyleSetFont((int)StylesCommon.Default, "Consolas");
        editor.StyleSetSizeFractional((int)StylesCommon.Default, (int)Math.Round(1050 * textScale));
        editor.StyleClearAll();
        editor.CaretFore = Color("CodeForegroundBrush");
        int selectionText = unchecked((int)0xFF000000) | Color("CodeSelectionForegroundBrush");
        int selectionBack = unchecked((int)0xFF000000) | Color("CodeSelectionBackgroundBrush");
        foreach (Element element in new[] { Element.SelectionText, Element.SelectionAdditionalText, Element.SelectionSecondaryText,
                     Element.SelectionInactiveText, Element.SelectionInactiveAdditionalText })
            editor.SetElementColour(element, selectionText);
        foreach (Element element in new[] { Element.SelectionBack, Element.SelectionAdditionalBack, Element.SelectionSecondaryBack,
                     Element.SelectionInactiveBack, Element.SelectionInactiveAdditionalBack })
            editor.SetElementColour(element, selectionBack);
        for (int margin = 0; margin < 3; margin++) editor.SetMarginWidthN(margin, 0);
        if (highContrast) return;

        void Style(string brush, params int[] styles)
        {
            foreach (int style in styles) editor.StyleSetFore(style, Color(brush));
        }
        switch (language)
        {
            case ScriptLanguage.PowerShell:
                Style("CodeKeywordBrush", (int)PowerShell.PowershellKeyword, (int)PowerShell.PowershellCmdlet, (int)PowerShell.PowershellAlias);
                Style("CodeStringBrush", (int)PowerShell.PowershellString, (int)PowerShell.PowershellCharacter, (int)PowerShell.PowershellHereString, (int)PowerShell.PowershellHereCharacter);
                Style("CodeCommentBrush", (int)PowerShell.PowershellComment, (int)PowerShell.PowershellCommentstream, (int)PowerShell.PowershellCommentdockeyword);
                Style("CodeNumberBrush", (int)PowerShell.PowershellNumber, (int)PowerShell.PowershellVariable);
                break;
            case ScriptLanguage.Batch:
                Style("CodeKeywordBrush", (int)Batch.BatWord, (int)Batch.BatCommand);
                Style("CodeCommentBrush", (int)Batch.BatComment);
                Style("CodeNumberBrush", (int)Batch.BatIdentifier, (int)Batch.BatLabel);
                break;
            case ScriptLanguage.VBScript:
                Style("CodeKeywordBrush", (int)VB.BKeyword);
                Style("CodeStringBrush", (int)VB.BString, (int)VB.BStringeol);
                Style("CodeCommentBrush", (int)VB.BComment);
                Style("CodeNumberBrush", (int)VB.BNumber, (int)VB.BDate);
                break;
            case ScriptLanguage.JScript:
                Style("CodeKeywordBrush", (int)Cpp.CWord);
                Style("CodeStringBrush", (int)Cpp.CString, (int)Cpp.CCharacter, (int)Cpp.CStringeol);
                Style("CodeCommentBrush", (int)Cpp.CComment, (int)Cpp.CCommentline, (int)Cpp.CCommentdoc);
                Style("CodeNumberBrush", (int)Cpp.CNumber);
                break;
            case ScriptLanguage.WindowsScriptFile:
                Style("CodeKeywordBrush", (int)HTML.HTag, (int)HTML.HTagend, (int)HTML.HXmlstart);
                Style("CodeStringBrush", (int)HTML.HDoublestring, (int)HTML.HSinglestring);
                Style("CodeCommentBrush", (int)HTML.HComment);
                Style("CodeNumberBrush", (int)HTML.HNumber, (int)HTML.HAttribute);
                break;
        }
    }

    [DllImport("WinUIEditor.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern nint CreateLexer([MarshalAs(UnmanagedType.LPStr)] string name);
}
