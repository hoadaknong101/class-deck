using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace QLPM.Core.Ai;

/// <summary>
/// Rút chữ từ tài liệu ngay trên máy GV, cho nhà cung cấp không đọc được tệp trực tiếp (Ollama) hoặc định dạng Bedrock
/// không nhận (pptx…). Chỉ lấy chữ: mất hình, bảng thành dòng chữ, PDF scan (ảnh) không có chữ.
/// </summary>
public static partial class DocumentText
{
    public const int MaxChars = 200_000;

    public static readonly IReadOnlyList<string> TextExtensions = ["txt", "md", "csv", "json", "xml", "html", "htm"];
    public static readonly IReadOnlyList<string> OfficeExtensions = ["docx", "pptx", "xlsx", "pdf"];
    public static readonly IReadOnlyList<string> ImageExtensions = ["png", "jpg", "jpeg", "gif", "webp"];

    public static bool IsImage(AiAttachment a) => ImageExtensions.Contains(a.Extension);
    public static bool CanExtract(AiAttachment a) => TextExtensions.Contains(a.Extension) || OfficeExtensions.Contains(a.Extension);

    /// <summary>Chữ trong tài liệu (tối đa <see cref="MaxChars"/>), hoặc ném <see cref="AiException"/> nếu không đọc được.</summary>
    public static string Extract(AiAttachment a)
    {
        try
        {
            string text = a.Extension switch
            {
                "html" or "htm" => HtmlToText(Decode(a.Bytes)),
                "docx" => Docx(a.Bytes),
                "pptx" => Pptx(a.Bytes),
                "xlsx" => Xlsx(a.Bytes),
                "pdf" => Pdf(a.Bytes),
                var e when TextExtensions.Contains(e) => Decode(a.Bytes),
                _ => throw new AiException($"Chưa đọc được file .{a.Extension}. Hãy lưu thành PDF, Word (.docx), PowerPoint (.pptx) hoặc văn bản."),
            };
            text = Normalize(text);
            if (text.Length == 0)
                throw new AiException($"{a.FileName}: không có chữ nào đọc được (file ảnh/scan cần nhà cung cấp đọc được ảnh hoặc PDF trực tiếp).");
            return text.Length > MaxChars ? text[..MaxChars] + "\n[... tài liệu dài, phần sau bị cắt bớt ...]" : text;
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or IOException or ArgumentException
                                       or InvalidOperationException or FormatException or NotSupportedException)
        {
            throw new AiException($"{a.FileName}: không đọc được file ({ex.Message}).", ex);
        }
    }

    private static string Decode(byte[] bytes)
    {
        // UTF-8 (có hoặc không BOM); tệp cũ kiểu Windows-1258 hiếm gặp, chấp nhận lỗi dấu.
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        return new UTF8Encoding(false).GetString(bytes).TrimStart('﻿');
    }

    private static string Docx(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var doc = Load(zip, "word/document.xml") ?? throw new InvalidDataException("thiếu word/document.xml");
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var sb = new StringBuilder();
        foreach (var p in doc.Descendants(w + "p"))
        {
            foreach (var node in p.Descendants())
            {
                if (node.Name == w + "t") sb.Append(node.Value);
                else if (node.Name == w + "tab") sb.Append('\t');
                else if (node.Name == w + "br") sb.Append('\n');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string Pptx(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var slides = zip.Entries.Where(e => SlideName().IsMatch(e.FullName))
            .OrderBy(e => int.Parse(SlideName().Match(e.FullName).Groups[1].Value)).ToList();
        var sb = new StringBuilder();
        int n = 0;
        foreach (var entry in slides)
        {
            sb.AppendLine($"--- Trang chiếu {++n} ---");
            using var s = entry.Open();
            var xml = XDocument.Load(s);
            foreach (var p in xml.Descendants(a + "p"))
            {
                string line = string.Concat(p.Descendants(a + "t").Select(t => t.Value));
                if (line.Length > 0) sb.AppendLine(line);
            }
        }
        return sb.ToString();
    }

    private static string Xlsx(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = Load(zip, "xl/sharedStrings.xml")?.Descendants(x + "si")
            .Select(si => string.Concat(si.Descendants(x + "t").Select(t => t.Value))).ToList() ?? [];
        var sb = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)).OrderBy(e => e.FullName))
        {
            sb.AppendLine($"--- {Path.GetFileNameWithoutExtension(entry.FullName)} ---");
            using var s = entry.Open();
            foreach (var row in XDocument.Load(s).Descendants(x + "row"))
            {
                var cells = row.Elements(x + "c").Select(c =>
                {
                    string v = c.Element(x + "v")?.Value ?? string.Concat(c.Descendants(x + "t").Select(t => t.Value));
                    return (string?)c.Attribute("t") == "s" && int.TryParse(v, out int i) && i < shared.Count ? shared[i] : v;
                });
                sb.AppendLine(string.Join('\t', cells));
            }
        }
        return sb.ToString();
    }

    private static string Pdf(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        var sb = new StringBuilder();
        foreach (var page in pdf.GetPages())
        {
            sb.AppendLine($"--- Trang {page.Number} ---");
            sb.AppendLine(UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page));
        }
        return sb.ToString();
    }

    private static XDocument? Load(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var s = entry.Open();
        return XDocument.Load(s);
    }

    public static string HtmlToText(string html)
    {
        html = ScriptOrStyle().Replace(html, " ");
        html = BlockTag().Replace(html, "\n");
        html = AnyTag().Replace(html, "");
        return WebUtility.HtmlDecode(html);
    }

    private static string Normalize(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = ManyBlankLines().Replace(text, "\n\n");
        return text.Trim();
    }

    [GeneratedRegex(@"^ppt/slides/slide(\d+)\.xml$")] private static partial Regex SlideName();
    [GeneratedRegex(@"<(script|style)\b[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase)] private static partial Regex ScriptOrStyle();
    [GeneratedRegex(@"<(br|/p|/div|/li|/h[1-6]|/tr)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex BlockTag();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex AnyTag();
    [GeneratedRegex(@"\n[ \t]*\n(\s*\n)+")] private static partial Regex ManyBlankLines();
}
