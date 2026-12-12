using System.IO;
using System.Net;
using System.Text;

namespace ChatDeck.Services;

/// <summary>
/// A chat saved as a file to keep or share: Markdown (.md), plain text (.txt) or a web page (.html, one file, pictures inside it).
/// Markdown and text put the chat's pictures in a folder next to the file. Thinking and failed answers are left out.
/// </summary>
internal static class Export
{
    /// <summary>A file name from a chat's title (no characters Windows refuses).</summary>
    public static string FileName(string title)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string(title.Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.', '…').Trim();
        return name.Length == 0 ? "Chat" : name.Length > 80 ? name[..80].Trim() : name;
    }

    public static void Save(Chat chat, string path)
    {
        if (Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(path, Html(chat), new UTF8Encoding(false));
            return;
        }
        // pictures go in "<name> files" next to it
        var pictures = chat.Messages.SelectMany(m => m.Attachments).Where(a => a.IsImage && File.Exists(Attachments.PathOf(a))).ToList();
        var folderName = Path.GetFileNameWithoutExtension(path) + " files";
        if (pictures.Count > 0)
        {
            var folder = Path.Combine(Path.GetDirectoryName(path)!, folderName);
            Directory.CreateDirectory(folder);
            foreach (var a in pictures) File.Copy(Attachments.PathOf(a), Path.Combine(folder, a.File), overwrite: true);
        }
        File.WriteAllText(path, Markdown(chat, folderName), new UTF8Encoding(false));
    }

    private static IEnumerable<Message> Shown(Chat chat) => chat.Messages.Where(m => !m.Failed && (m.Role == "user" || m.Content.Length > 0));

    private static string Who(Chat chat, Message m) => m.Role == "user" ? "You" : chat.Model.Length > 0 ? chat.Model : "Answer";

    internal static string Markdown(Chat chat, string picturesFolder)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(chat.Title).Append("\n\n");
        text.Append('*').Append(chat.Updated.ToString("d MMMM yyyy, HH:mm")).Append(chat.Model.Length > 0 ? " · " + chat.Model : "").Append(chat.Preset.Length > 0 ? " · preset " + chat.Preset : "").Append("*\n\n");
        foreach (var m in Shown(chat))
        {
            text.Append("## ").Append(Who(chat, m)).Append("\n\n");
            foreach (var a in m.Attachments)
            {
                if (a.IsImage) text.Append("![").Append(a.Name).Append("](").Append(Uri.EscapeDataString(picturesFolder).Replace("%2F", "/")).Append('/').Append(a.File).Append(")\n\n");
                else text.Append("📎 ").Append(a.Name).Append(a.Cut ? " (beginning only)" : "").Append("\n\n");
            }
            if (m.Content.Length > 0) text.Append(m.Content.Trim()).Append("\n\n");
        }
        return text.ToString().TrimEnd() + "\n";
    }

    internal static string Html(Chat chat)
    {
        var e = (string s) => WebUtility.HtmlEncode(s);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(e(chat.Title)).Append("</title><style>")
            .Append("body{background:#15161C;color:#F2F2F7;font:15px/1.6 'Segoe UI',sans-serif;max-width:820px;margin:40px auto;padding:0 24px}")
            .Append("h1{font-size:24px}.meta{color:#9A9DB0;font-size:13px;margin-bottom:28px}")
            .Append(".you{background:#262935;border-radius:14px;padding:10px 14px;margin:18px 0 18px 80px;white-space:pre-wrap}")
            .Append(".who{color:#9A9DB0;font-size:12px;margin-top:22px}pre{background:#1D1F28;border:1px solid #353948;border-radius:10px;padding:12px;overflow:auto}")
            .Append("code{font-family:'Cascadia Mono',Consolas,monospace;font-size:13px}p code,li code{background:#262935;padding:1px 5px;border-radius:5px}")
            .Append("img{max-width:320px;border-radius:10px;display:block;margin:6px 0 6px auto}.file{color:#9A9DB0;text-align:right;font-size:13px}")
            .Append("blockquote{border-left:3px solid #353948;margin:0;padding-left:14px;color:#C8CAD6}a{color:#8F74FF}</style></head><body>");
        html.Append("<h1>").Append(e(chat.Title)).Append("</h1><div class=\"meta\">").Append(e(chat.Updated.ToString("d MMMM yyyy, HH:mm")))
            .Append(chat.Model.Length > 0 ? " · " + e(chat.Model) : "").Append("</div>");
        foreach (var m in Shown(chat))
        {
            foreach (var a in m.Attachments)
            {
                if (a.IsImage && File.Exists(Attachments.PathOf(a)))
                    html.Append("<img alt=\"").Append(e(a.Name)).Append("\" src=\"data:image/").Append(a.File.EndsWith(".png") ? "png" : "jpeg").Append(";base64,")
                        .Append(Convert.ToBase64String(File.ReadAllBytes(Attachments.PathOf(a)))).Append("\">");
                else if (!a.IsImage) html.Append("<div class=\"file\">📎 ").Append(e(a.Name)).Append("</div>");
            }
            if (m.Role == "user")
            {
                if (m.Content.Length > 0) html.Append("<div class=\"you\">").Append(e(m.Content)).Append("</div>");
                continue;
            }
            html.Append("<div class=\"who\">").Append(e(Who(chat, m))).Append("</div>");
            AppendBlocks(html, Services.Markdown.Parse(m.Content));
        }
        return html.Append("</body></html>").ToString();
    }

    private static void AppendBlocks(StringBuilder html, List<Block> blocks)
    {
        string? list = null;
        foreach (var b in blocks)
        {
            var wantList = b.Kind == BlockKind.Bullet ? "ul" : b.Kind == BlockKind.Numbered ? "ol" : null;
            if (list != wantList)
            {
                if (list is not null) html.Append("</").Append(list).Append('>');
                if (wantList is not null) html.Append('<').Append(wantList).Append('>');
                list = wantList;
            }
            switch (b.Kind)
            {
                case BlockKind.Heading: html.Append("<h").Append(b.Level + 1).Append('>').Append(Spans(b.Text)).Append("</h").Append(b.Level + 1).Append('>'); break;
                case BlockKind.Code: html.Append("<pre><code>").Append(WebUtility.HtmlEncode(b.Text)).Append("</code></pre>"); break;
                case BlockKind.Bullet or BlockKind.Numbered: html.Append("<li>").Append(Spans(b.Text)).Append("</li>"); break;
                case BlockKind.Quote: html.Append("<blockquote>").Append(Spans(b.Text)).Append("</blockquote>"); break;
                case BlockKind.Rule: html.Append("<hr>"); break;
                default: html.Append("<p>").Append(Spans(b.Text).Replace("\n", "<br>")).Append("</p>"); break;
            }
        }
        if (list is not null) html.Append("</").Append(list).Append('>');
    }

    private static string Spans(string text) => string.Concat(Services.Markdown.Spans(text).Select(s =>
    {
        var t = WebUtility.HtmlEncode(s.Text);
        return s.Kind switch
        {
            SpanKind.Bold => "<b>" + t + "</b>",
            SpanKind.Italic => "<i>" + t + "</i>",
            SpanKind.Code => "<code>" + t + "</code>",
            SpanKind.Link => "<u>" + t + "</u>",
            _ => t
        };
    }));
}
