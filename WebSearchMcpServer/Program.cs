using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();

[McpServerToolType]
public static class WebSearchTools
{
    private static readonly HttpClient HttpClient = CreateHttpClient();
    private static readonly Regex HeadingRegex = new(@"^## \[(?<title>.+?)\]\((?<url>.+?)\)$", RegexOptions.Compiled);
    private static readonly Regex DuckDuckGoRedirectRegex = new(@"[?&]uddg=(?<target>[^&]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    [McpServerTool, Description("Searches the public web and returns the top results with titles, URLs, and snippets.")]
    public static async Task<string> SearchWeb(
        [Description("The search query.")] string query,
        [Description("Maximum number of results to return.")] int maxResults = 5)
    {
        var normalizedQuery = query.Trim();
        if (string.IsNullOrWhiteSpace(normalizedQuery))
        {
            return "請提供搜尋關鍵字。";
        }

        maxResults = Math.Clamp(maxResults, 1, 10);

        var proxyUrl = $"https://r.jina.ai/http://html.duckduckgo.com/html/?q={Uri.EscapeDataString(normalizedQuery)}";
        var responseText = await HttpClient.GetStringAsync(proxyUrl);
        var results = ParseSearchResults(responseText, maxResults);

        if (results.Count == 0)
        {
            return $"查無搜尋結果：{normalizedQuery}";
        }

        var builder = new StringBuilder();
        builder.AppendLine($"搜尋：{normalizedQuery}");
        builder.AppendLine();

        for (var index = 0; index < results.Count; index++)
        {
            var result = results[index];
            builder.AppendLine($"[{index + 1}] {result.Title}");
            builder.AppendLine(result.Url);
            if (!string.IsNullOrWhiteSpace(result.Snippet))
            {
                builder.AppendLine(result.Snippet);
            }

            if (index < results.Count - 1)
            {
                builder.AppendLine();
            }
        }

        return builder.ToString().Trim();
    }

    [McpServerTool, Description("Fetches a public web page and returns a readable text version.")]
    public static async Task<string> FetchUrl(
        [Description("The URL to fetch. Use an absolute http or https URL.")] string url,
        [Description("Maximum number of characters to return.")] int maxCharacters = 8000)
    {
        var normalizedUrl = NormalizeAbsoluteUrl(url);
        if (normalizedUrl is null)
        {
            return "請提供有效的 http 或 https URL。";
        }

        maxCharacters = Math.Clamp(maxCharacters, 1000, 20000);

        using var request = new HttpRequestMessage(HttpMethod.Get, normalizedUrl);
        request.Headers.UserAgent.ParseAdd("WebSearchMcpServer/1.0");

        using var response = await HttpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var contentType = response.Content.Headers.ContentType?.MediaType;
        var rawContent = await response.Content.ReadAsStringAsync();
        var text = contentType is not null && contentType.Contains("html", StringComparison.OrdinalIgnoreCase)
            ? ConvertHtmlToPlainText(rawContent)
            : rawContent.Trim();

        if (text.Length > maxCharacters)
        {
            text = text[..maxCharacters] + Environment.NewLine + "[內容已截斷]";
        }

        return text;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("WebSearchMcpServer/1.0");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-TW,zh;q=0.9,en;q=0.8");
        return client;
    }

    private static List<SearchResult> ParseSearchResults(string content, int maxResults)
    {
        var results = new List<SearchResult>();
        SearchResult? current = null;

        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();

            var headingMatch = HeadingRegex.Match(line);
            if (headingMatch.Success)
            {
                if (current is not null && !string.IsNullOrWhiteSpace(current.Title) && !string.IsNullOrWhiteSpace(current.Url))
                {
                    results.Add(current);
                    if (results.Count >= maxResults)
                    {
                        break;
                    }
                }

                current = new SearchResult
                {
                    Title = WebUtility.HtmlDecode(headingMatch.Groups["title"].Value),
                    Url = NormalizeDuckDuckGoUrl(headingMatch.Groups["url"].Value),
                    Snippet = string.Empty
                };

                continue;
            }

            if (current is null)
            {
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("...", StringComparison.Ordinal))
            {
                continue;
            }

            var text = NormalizeWhitespace(StripMarkdown(line));
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            current.Snippet = string.IsNullOrWhiteSpace(current.Snippet)
                ? text
                : $"{current.Snippet} {text}";
        }

        if (current is not null && !string.IsNullOrWhiteSpace(current.Title) && !string.IsNullOrWhiteSpace(current.Url))
        {
            results.Add(current);
        }

        return results
            .Where(result => !string.IsNullOrWhiteSpace(result.Title) && !string.IsNullOrWhiteSpace(result.Url))
            .GroupBy(result => result.Url, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(maxResults)
            .ToList();
    }

    private static string NormalizeDuckDuckGoUrl(string url)
    {
        var decoded = WebUtility.HtmlDecode(url).Trim();
        var match = DuckDuckGoRedirectRegex.Match(decoded);
        if (match.Success)
        {
            var target = Uri.UnescapeDataString(match.Groups["target"].Value);
            if (Uri.TryCreate(target, UriKind.Absolute, out var targetUri))
            {
                return targetUri.ToString();
            }

            return target;
        }

        return decoded;
    }

    private static string? NormalizeAbsoluteUrl(string url)
    {
        var trimmed = url.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.ToString()
            : null;
    }

    private static string StripMarkdown(string input)
    {
        var value = input.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal);

        return HtmlTagRegex.Replace(value, string.Empty);
    }

    private static string NormalizeWhitespace(string input)
        => WhitespaceRegex.Replace(input, " ").Trim();

    private static string ConvertHtmlToPlainText(string html)
    {
        var text = HtmlTagRegex.Replace(html, " ");
        text = WebUtility.HtmlDecode(text);
        text = text.Replace("\u00A0", " ", StringComparison.Ordinal);
        return NormalizeWhitespace(text);
    }

    private sealed record SearchResult
    {
        public string Title { get; init; } = string.Empty;

        public string Url { get; init; } = string.Empty;

        public string Snippet { get; set; } = string.Empty;
    }
}
