using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace FinanceApp.API.Services;

/// <summary>
/// Sanitizes the HTML stored in <see cref="FinanceApp.Core.Models.Stock.CommentHtml"/>.
/// Keeps a small allowlist of formatting tags and safe attributes, strips active content,
/// and normalizes blank markup to <c>null</c>.
/// </summary>
public static class StockCommentHtmlSanitizer
{
    public const int MaxHtmlLength = 1_000_000;
    public const string TableWrapperClass = "stock-comment-table-wrap";

    private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "br", "div", "span", "strong", "b", "em", "i", "u", "s", "strike", "del", "ins",
        "sub", "sup", "small", "mark", "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "dl", "dt", "dd", "blockquote", "pre", "code", "hr",
        "a", "table", "thead", "tbody", "tfoot", "tr", "th", "td", "caption", "colgroup", "col",
    };

    private static readonly HashSet<string> DropWithContentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "iframe", "object", "embed", "noscript", "template", "svg", "math",
        "form", "input", "button", "select", "option", "optgroup", "textarea", "link", "meta",
        "base", "title", "head", "audio", "video", "source", "track", "canvas", "dialog",
        "frame", "frameset", "applet", "param", "portal",
    };

    private const int MaxDepth = 100;
    private const int MaxTableSpan = 1000;

    public static bool TrySanitize(string? html, out string? sanitized, out string? error)
    {
        sanitized = null;
        error = null;

        if (string.IsNullOrWhiteSpace(html))
        {
            return true;
        }

        if (html.Length > MaxHtmlLength)
        {
            error = $"Комментарий слишком большой: максимум {MaxHtmlLength.ToString("N0", CultureInfo.InvariantCulture)} символов HTML.";
            return false;
        }

        var parser = new HtmlParser();
        var source = parser.ParseDocument(html);
        if (source.Body is null)
        {
            return true;
        }

        var output = parser.ParseDocument("<!doctype html><html><body></body></html>");
        var outputBody = output.Body;
        if (outputBody is null)
        {
            return true;
        }

        foreach (var child in source.Body.ChildNodes)
        {
            AppendSanitizedNode(output, outputBody, child, 0);
        }

        var hasMeaningfulContent = !string.IsNullOrWhiteSpace(outputBody.TextContent)
            || outputBody.QuerySelector("hr, table") is not null;
        if (!hasMeaningfulContent)
        {
            return true;
        }

        WrapTables(output, outputBody);

        var result = outputBody.InnerHtml;
        if (result.Length > MaxHtmlLength)
        {
            error = $"Комментарий слишком большой: максимум {MaxHtmlLength.ToString("N0", CultureInfo.InvariantCulture)} символов HTML.";
            return false;
        }

        sanitized = string.IsNullOrWhiteSpace(result) ? null : result;
        return true;
    }

    private static void AppendSanitizedNode(IDocument output, INode parent, INode node, int depth)
    {
        if (node.NodeType == NodeType.Text)
        {
            var text = node.TextContent;
            if (!string.IsNullOrEmpty(text))
            {
                parent.AppendChild(output.CreateTextNode(text));
            }
            return;
        }

        if (node is not IElement element)
        {
            return;
        }

        var tagName = element.LocalName?.ToLowerInvariant() ?? element.TagName.ToLowerInvariant();
        if (DropWithContentTags.Contains(tagName))
        {
            return;
        }

        if (!AllowedTags.Contains(tagName))
        {
            if (depth >= MaxDepth)
            {
                return;
            }

            foreach (var child in element.ChildNodes)
            {
                AppendSanitizedNode(output, parent, child, depth + 1);
            }
            return;
        }

        if (depth >= MaxDepth)
        {
            return;
        }

        var cleanElement = output.CreateElement(tagName);
        CopyAllowedAttributes(element, cleanElement, tagName);

        foreach (var child in element.ChildNodes)
        {
            AppendSanitizedNode(output, cleanElement, child, depth + 1);
        }

        parent.AppendChild(cleanElement);
    }

    private static void CopyAllowedAttributes(IElement source, IElement target, string tagName)
    {
        var title = source.GetAttribute("title");
        if (!string.IsNullOrWhiteSpace(title))
        {
            target.SetAttribute("title", Truncate(title.Trim(), 300));
        }

        switch (tagName)
        {
            case "a":
            {
                var href = source.GetAttribute("href");
                if (TryNormalizeHref(href, out var safeHref))
                {
                    target.SetAttribute("href", safeHref);
                    target.SetAttribute("target", "_blank");
                    target.SetAttribute("rel", "noopener noreferrer");
                }
                break;
            }
            case "td":
            case "th":
            {
                CopyPositiveIntAttribute(source, target, "colspan");
                CopyPositiveIntAttribute(source, target, "rowspan");
                var scope = source.GetAttribute("scope");
                if (scope is "row" or "col" or "rowgroup" or "colgroup")
                {
                    target.SetAttribute("scope", scope);
                }
                break;
            }
            case "col":
            case "colgroup":
                CopyPositiveIntAttribute(source, target, "span");
                break;
            case "ol":
            {
                if (int.TryParse(source.GetAttribute("start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
                    && start is > int.MinValue and < int.MaxValue)
                {
                    target.SetAttribute("start", start.ToString(CultureInfo.InvariantCulture));
                }
                break;
            }
            case "div":
            {
                if (string.Equals(source.GetAttribute("class"), TableWrapperClass, StringComparison.Ordinal))
                {
                    target.SetAttribute("class", TableWrapperClass);
                }
                break;
            }
        }
    }

    private static void CopyPositiveIntAttribute(IElement source, IElement target, string attributeName)
    {
        var raw = source.GetAttribute(attributeName);
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            && value is >= 1 and <= MaxTableSpan)
        {
            target.SetAttribute(attributeName, value.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static bool TryNormalizeHref(string? rawHref, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawHref))
        {
            return false;
        }

        var candidate = rawHref.Trim();
        var builder = new StringBuilder(candidate.Length);
        foreach (var ch in candidate)
        {
            if (char.IsControl(ch))
            {
                continue;
            }
            builder.Append(ch);
        }
        candidate = builder.ToString();
        if (candidate.Length == 0 || candidate.Length > 2048)
        {
            return false;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        normalized = candidate;
        return true;
    }

    private static void WrapTables(IDocument document, IElement body)
    {
        var tables = body.QuerySelectorAll("table").ToList();
        foreach (var table in tables)
        {
            if (table.ParentElement is { } parent
                && string.Equals(parent.LocalName, "div", StringComparison.OrdinalIgnoreCase)
                && string.Equals(parent.GetAttribute("class"), TableWrapperClass, StringComparison.Ordinal))
            {
                continue;
            }

            var wrapper = document.CreateElement("div");
            wrapper.SetAttribute("class", TableWrapperClass);
            table.Parent?.ReplaceChild(wrapper, table);
            wrapper.AppendChild(table);
        }
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
