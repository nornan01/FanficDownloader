using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FanficDownloader.Core.Models;
using HtmlAgilityPack;

namespace FanficDownloader.Core.Parsers;

// Parses an archiveofourown.org work page opened in "Entire Work" mode,
// where the header and the text of every chapter are on one page.
public class Ao3Parser
{
    public Fanfic Parse(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var root = doc.DocumentNode;

        var title = PlainText(root.SelectSingleNode($"//h2[{HasClass("title")}]"));
        var chapterCount = PlainText(root.SelectSingleNode("//dd[@class='chapters']"));

        return new Fanfic
        {
            Title = title,
            Authors = ParseAuthors(root),
            Fandoms = ParseTags(root, "fandom"),
            Pairings = ParseTags(root, "relationship"),
            Rating = string.Join(", ", ParseTags(root, "rating")),
            Size = ParseSize(root, chapterCount),
            Tags = ParseTags(root, "freeform"),
            OtherTags = ParseTags(root, "warning")
                .Concat(ParseTags(root, "category"))
                .Concat(ParseTags(root, "character"))
                .ToList(),
            Description = ParseDescription(root),
            Notes = CleanBlocks(root.SelectNodes(
                $"//div[@id='workskin']/div[{HasClass("preface")}]/div[{HasClass("notes")}]/blockquote")),
            IsFinished = ParseIsFinished(chapterCount),
            Chapters = ParseChapters(root, title)
        };
    }

    // ================= META =================

    private static List<string> ParseAuthors(HtmlNode root)
    {
        var byline = root.SelectSingleNode($"//h3[{HasClass("byline")}]");
        var links = byline?.SelectNodes(".//a[@rel='author']");
        if (links != null)
            return links.Select(PlainText).ToList();

        // Anonymous works have a byline without links
        var text = PlainText(byline);
        return text.Length > 0 ? [text] : [];
    }

    private static List<string> ParseTags(HtmlNode root, string kind)
        => root.SelectNodes($"//dd[{HasClass(kind)} and {HasClass("tags")}]//a[{HasClass("tag")}]")
            ?.Select(PlainText).ToList() ?? [];

    private static string? ParseSize(HtmlNode root, string chapterCount)
    {
        var words = PlainText(root.SelectSingleNode("//dd[@class='words']"));
        return words.Length > 0 ? $"{words} words, {chapterCount} chapters" : null;
    }

    // "3/3" is finished, "3/10" and "3/?" are not. Unknown stays null.
    private static bool? ParseIsFinished(string chapterCount)
    {
        var parts = chapterCount.Split('/');
        return parts.Length == 2 ? parts[0] == parts[1] : null;
    }

    // The formatters print the description as plain text, so tags are removed here
    private static string ParseDescription(HtmlNode root)
    {
        var summary = root.SelectSingleNode(
            $"//div[@id='workskin']/div[{HasClass("preface")}]/div[{HasClass("summary")}]/blockquote");
        if (summary == null)
            return "";

        var withBreaks = Regex.Replace(summary.InnerHtml, @"<br\s*/?>|</p>", "\n", RegexOptions.IgnoreCase);
        var text = HtmlEntity.DeEntitize(Regex.Replace(withBreaks, "<[^>]+>", ""));
        return Regex.Replace(text, @"\s*\n\s*", "\n").Trim();
    }

    // ================= CHAPTERS =================

    private static List<Chapter> ParseChapters(HtmlNode root, string workTitle)
    {
        var nodes = root.SelectNodes($"//div[@id='chapters']/div[{HasClass("chapter")}]");
        var chapters = nodes != null
            ? nodes.Select((node, i) => ParseChapter(node, i + 1)).ToList()
            : ParseSingleChapter(root, workTitle);

        // Notes at the end of the whole work go after the last chapter.
        // AO3 can repeat a chapter's end notes there, so skip a duplicate.
        var workEndNotes = CleanBlocks(root.SelectNodes("//div[@id='work_endnotes']/blockquote"));
        if (workEndNotes != null && chapters.Count > 0 && chapters.All(c => c.EndNotes != workEndNotes))
            chapters[^1].EndNotes += workEndNotes;

        return chapters;
    }

    private static Chapter ParseChapter(HtmlNode node, int number)
    {
        var preface = $"./div[{HasClass("preface")}]";
        var title = PlainText(node.SelectSingleNode($"{preface}/h3[{HasClass("title")}]"));

        return new Chapter
        {
            Number = number,
            Title = title.Length > 0 ? title : $"Chapter {number}",
            Url = null,
            Text = CleanBlock(node.SelectSingleNode($"./div[{HasClass("userstuff")}]")),
            // Chapter summary and the author's notes before the text
            StartNotes = CleanBlocks(node.SelectNodes(
                $"{preface}/div[{HasClass("module")} and not({HasClass("end")})]/blockquote")),
            EndNotes = CleanBlocks(node.SelectNodes($"{preface}/div[{HasClass("end")}]/blockquote"))
        };
    }

    // One-chapter works have no chapter block, only the text itself
    private static List<Chapter> ParseSingleChapter(HtmlNode root, string workTitle)
    {
        var text = root.SelectSingleNode($"//div[@id='chapters']/div[{HasClass("userstuff")}]");
        return text == null
            ? []
            : [new Chapter { Number = 1, Title = workTitle, Url = null, Text = CleanBlock(text) }];
    }

    // ================= CLEANING =================

    // Rebuilds HTML from allowed tags only: the result is valid XHTML for EPUB,
    // without attributes, scripts or styles.
    private static string CleanNode(HtmlNode node)
    {
        if (node.NodeType == HtmlNodeType.Text)
            return WebUtility.HtmlEncode(HtmlEntity.DeEntitize(node.InnerText));
        if (node.NodeType != HtmlNodeType.Element)
            return "";

        // Hidden AO3 headings such as "Chapter Text"
        if (node.HasClass("landmark"))
            return "";

        switch (node.Name)
        {
            case "script":
            case "style":
                return "";
            case "br":
                return "<br/>";
            case "hr":
                return "<hr/>";
            case "img":
                return WebUtility.HtmlEncode($"[Image: {HtmlEntity.DeEntitize(node.GetAttributeValue("alt", ""))}]");
            case "i":
            case "em":
                return $"<em>{CleanBlock(node)}</em>";
            case "b":
            case "strong":
                return $"<strong>{CleanBlock(node)}</strong>";
            case "p":
            case "blockquote":
            case "ul":
            case "ol":
            case "li":
            case "h1":
            case "h2":
            case "h3":
            case "h4":
            case "h5":
            case "h6":
                return $"<{node.Name}>{CleanBlock(node)}</{node.Name}>\n";
            case "u":
            case "s":
            case "del":
            case "sub":
            case "sup":
                return $"<{node.Name}>{CleanBlock(node)}</{node.Name}>";
            default:
                // Unknown tag: drop the tag, keep its text
                return CleanBlock(node);
        }
    }

    private static string CleanBlock(HtmlNode? node)
        => node == null ? "" : string.Concat(node.ChildNodes.Select(CleanNode)).Trim();

    private static string? CleanBlocks(HtmlNodeCollection? nodes)
        => nodes == null ? null : string.Join("\n", nodes.Select(CleanBlock));

    // ================= HELPERS =================

    private static string PlainText(HtmlNode? node)
        => node == null ? "" : Regex.Replace(HtmlEntity.DeEntitize(node.InnerText), @"\s+", " ").Trim();

    // Matches one whole class name, so "title" does not match "subtitle"
    private static string HasClass(string name)
        => $"contains(concat(' ', normalize-space(@class), ' '), ' {name} ')";
}
