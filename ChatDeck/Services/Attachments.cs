using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace ChatDeck.Services;

/// <summary>
/// A file sent with a message: a text the model reads (text and code files, PDFs and Word documents, cut to what fits), or an
/// image for models that can see (kept, made smaller, in the data folder's files\).
/// </summary>
internal sealed class Attachment
{
    public string Name { get; set; } = "";
    /// <summary>"text" or "image".</summary>
    public string Kind { get; set; } = "text";
    /// <summary>Text files: what the model reads.</summary>
    public string Text { get; set; } = "";
    /// <summary>Text files: only the beginning fit in the chat.</summary>
    public bool Cut { get; set; }
    /// <summary>Images: the file's name in files\.</summary>
    public string File { get; set; } = "";

    public bool IsImage => Kind == "image";
}

/// <summary>Reads files into attachments, and puts them into what the model is sent.</summary>
internal static class Attachments
{
    /// <summary>Images are made at most this many pixels on the long side (models see far less anyway).</summary>
    private const int ImageSide = 1568;
    /// <summary>Bigger text files aren't read (the chat holds about 30,000 characters anyway).</summary>
    private const long MaxTextFile = 20_000_000;

    private static readonly HashSet<string> ImageTypes = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tif", ".tiff" };

    public static bool IsImageFile(string path) => ImageTypes.Contains(Path.GetExtension(path));

    /// <summary>
    /// Reads a file: an image, a PDF's or Word document's text, or a text file. Throws <see cref="InvalidDataException"/> with a reason
    /// the user can read when it can't.
    /// </summary>
    public static Attachment Read(string path)
    {
        var name = Path.GetFileName(path);
        if (IsImageFile(path)) return Image(File.ReadAllBytes(path), name);
        var info = new FileInfo(path);
        if (info.Length > MaxTextFile && !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{name} is too big to read ({info.Length / 1e6:0} MB).");
        var text = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf" => PdfText(path),
            ".docx" => WordText(path),
            _ => PlainText(path)
        };
        text = text.Replace("\r\n", "\n").Trim();
        if (text.Length == 0) throw new InvalidDataException($"{name} has no text in it" + (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? " (a scanned PDF is only pictures)." : "."));
        return new Attachment { Name = name, Kind = "text", Text = text };
    }

    private static string PlainText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // a zero byte near the start: not text (a program, an archive, …)
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0 && !HasUtf16Bom(bytes))
            throw new InvalidDataException($"ChatDeck can't read {Path.GetFileName(path)}: it isn't text, a PDF, a Word document or an image.");
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static bool HasUtf16Bom(byte[] b) => b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF));

    private static string PdfText(string path)
    {
        try
        {
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(path);
            var text = new StringBuilder();
            foreach (var page in pdf.GetPages())
            {
                text.AppendLine(UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page));
                text.AppendLine();
            }
            return text.ToString();
        }
        catch (Exception e) when (e is not InvalidDataException)
        {
            Log.Write(e, "PDF " + Path.GetFileName(path));
            throw new InvalidDataException($"ChatDeck couldn't read the PDF {Path.GetFileName(path)} (it may be locked with a password or damaged).");
        }
    }

    /// <summary>A .docx's text: its paragraphs (word/document.xml), one per line.</summary>
    internal static string WordText(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("no document.xml");
            using var stream = entry.Open();
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var doc = XDocument.Load(stream);
            var lines = doc.Descendants(w + "p").Select(p => string.Concat(p.Descendants().Select(e =>
                e.Name == w + "t" ? e.Value : e.Name == w + "tab" ? "\t" : e.Name == w + "br" ? "\n" : "")));
            return string.Join("\n", lines);
        }
        catch (Exception e)
        {
            Log.Write(e, "Word " + Path.GetFileName(path));
            throw new InvalidDataException($"ChatDeck couldn't read the Word document {Path.GetFileName(path)}.");
        }
    }

    /// <summary>An image (a file's bytes): made smaller when it's big, kept as a JPEG (PNG when it has see-through parts) in files\.</summary>
    public static Attachment Image(byte[] bytes, string name)
    {
        BitmapSource bitmap;
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            bitmap = decoder.Frames[0];
        }
        catch (Exception e)
        {
            Log.Write(e, "Image " + name);
            throw new InvalidDataException($"ChatDeck couldn't open the picture {name}.");
        }
        return Image(bitmap, name);
    }

    /// <summary>An image (from the clipboard or a file), kept in files\.</summary>
    public static Attachment Image(BitmapSource bitmap, string name)
    {
        var scale = Math.Min(1.0, ImageSide / (double)Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
        BitmapSource small = scale < 1 ? new TransformedBitmap(bitmap, new ScaleTransform(scale, scale)) : bitmap;
        var alpha = bitmap.Format.Masks.Count == 4 || bitmap.Format == PixelFormats.Bgra32 || bitmap.Format == PixelFormats.Pbgra32;
        BitmapEncoder encoder = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(small));
        using var data = new MemoryStream();
        encoder.Save(data);
        var bytes = data.ToArray();
        var file = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16].ToLowerInvariant() + (alpha ? ".png" : ".jpg");
        var path = Path.Combine(Paths.Files, file);
        if (!System.IO.File.Exists(path)) System.IO.File.WriteAllBytes(path, bytes);
        return new Attachment { Name = name, Kind = "image", File = file };
    }

    public static string PathOf(Attachment a) => Path.Combine(Paths.Files, a.File);

    /// <summary>Cuts a text attachment to <paramref name="chars"/> characters (at a line end when one is near).</summary>
    public static void CutTo(Attachment a, int chars)
    {
        if (a.Text.Length <= chars) return;
        var cut = a.Text[..Math.Max(0, chars)];
        var line = cut.LastIndexOf('\n');
        if (line > chars * 0.8) cut = cut[..line];
        a.Text = cut.TrimEnd();
        a.Cut = true;
    }

    /// <summary>About how many tokens a text takes (4 characters a token; images about 300).</summary>
    public static int Tokens(Attachment a) => a.IsImage ? 300 : a.Text.Length / 4;

    /// <summary>What the model reads for a message: its text files, each in a fenced block under its name, then the message.</summary>
    public static string Compose(Message m)
    {
        var files = m.Attachments.Where(a => !a.IsImage).ToList();
        if (files.Count == 0) return m.Content;
        var text = new StringBuilder();
        foreach (var a in files)
        {
            var fence = a.Text.Contains("```") ? "~~~~" : "```";
            text.Append("File \"").Append(a.Name).Append('"').Append(a.Cut ? " (only its beginning: the rest didn't fit)" : "").Append(":\n")
                .Append(fence).Append('\n').Append(a.Text).Append('\n').Append(fence).Append("\n\n");
        }
        text.Append(m.Content);
        return text.ToString().Trim();
    }

    /// <summary>A message's images as base64 (those whose files are gone are left out).</summary>
    public static List<string> Images(Message m)
    {
        var list = new List<string>();
        foreach (var a in m.Attachments.Where(a => a.IsImage))
        {
            try { list.Add(Convert.ToBase64String(System.IO.File.ReadAllBytes(PathOf(a)))); }
            catch (Exception e) { Log.Write(e, "Image " + a.File); }
        }
        return list;
    }
}
