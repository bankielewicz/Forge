using System.Net;
using System.Windows.Media;

namespace Forge.Desktop;

internal readonly record struct AnswerColors(Color Ink, Color Panel, Color Focus);

// The page that shows one answer. The words of the model are only text in it.
internal static class AnswerDocument {
    // The browser gives this back when the page is there. It is the same for every answer and holds no word of one.
    public const string Title = "Answer";

    public static string Write(string text, AnswerColors colors) => $$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8"/>
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'"/>
        <title>{{Title}}</title>
        <style>
        html { background: {{ColorMath.Write(colors.Panel)}}; color: {{ColorMath.Write(colors.Ink)}}; }
        body { margin: 0; padding: 8px 10px; font: 16px "Segoe UI", sans-serif; }
        main { white-space: pre-wrap; overflow-wrap: anywhere; }
        ::selection { background: {{ColorMath.Write(colors.Focus)}}; color: {{ColorMath.Write(colors.Panel)}}; }
        </style>
        </head>
        <body><main id="answer">{{Encode(text)}}</main></body>
        </html>
        """;

    // A browser reads every line end as one line feed. Written that way, no reader can see it otherwise.
    private static string Encode(string text) => WebUtility.HtmlEncode(text.Replace("\r\n", "\n").Replace('\r', '\n'));
}
