using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static ChojemaTickerBar.UiText;

namespace ChojemaTickerBar;

// Read-only announcements from a shared text file: one line per message, '#' lines are comments.
internal static class TickerFeed
{
    public const int MaxBytes = 64 * 1024;
    // Dropbox suspends share links with excessive traffic, so keep polling at 10 s or slower.
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = MaxBytes
    };

    public static string Sample => T("""
        # Chojema TickerBar 공유 문구 파일
        # 한 줄에 문구 하나씩 쓰면 위에서부터 차례로 티커에 흐릅니다.
        # #으로 시작하는 줄과 빈 줄은 표시하지 않습니다. 잠시 내릴 문구는 앞에 #을 붙이세요.
        # 이 파일을 Dropbox나 Google Drive에 올리거나 Google 문서에 붙여 넣고, 공유 링크를 앱에 붙여 넣으면 됩니다.
        # 고칠 때는 이름을 바꾸지 말고 같은 파일을 고쳐 저장하세요. UTF-8로 저장해야 한글이 깨지지 않습니다.

        첫 번째 문구입니다
        두 번째 문구입니다
        # 앞에 #을 붙인 이 문구는 표시되지 않습니다
        """, """
        # Chojema TickerBar shared message file
        # Write one message per line. They scroll on the ticker from top to bottom.
        # Blank lines and lines starting with # are skipped. Put # in front of a message to hide it for now.
        # Upload this file to Dropbox or Google Drive, or paste it into Google Docs, then paste the share link into the app.
        # To change messages, edit and save the same file without renaming it. Save it as UTF-8.

        This is the first message
        This is the second message
        # This message starts with # and is not shown
        """);

    public static string[] Parse(string text) => text
        .TrimStart('﻿')
        .Split('\n')
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && !line.StartsWith('#'))
        .ToArray();

    // Share links open preview pages; each service has its own address for the raw text.
    public static Uri? Address(string source)
    {
        if (!Uri.TryCreate(source.Trim(), UriKind.Absolute, out var uri))
            return null;
        // Plain http would let anyone on the network rewrite what the ticker shows.
        if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsFile)
            return null;

        string host = uri.Host.ToLowerInvariant();
        if (host == "dropbox.com" || host.EndsWith(".dropbox.com"))
        {
            var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(part => !part.StartsWith("dl=", StringComparison.OrdinalIgnoreCase) &&
                    !part.StartsWith("raw=", StringComparison.OrdinalIgnoreCase))
                .Append("dl=1");
            return new UriBuilder(uri) { Query = string.Join('&', query) }.Uri;
        }

        var id = Regex.Match(uri.AbsolutePath, @"/d/([\w-]+)").Groups[1].Value;
        if (id.Length == 0)
            id = Regex.Match(uri.Query, @"[?&]id=([\w-]+)").Groups[1].Value;
        if (host == "docs.google.com" && uri.AbsolutePath.StartsWith("/document/d/") && id.Length > 0)
            return new Uri($"https://docs.google.com/document/d/{id}/export?format=txt");
        if (host == "drive.google.com" && id.Length > 0)
            return new Uri($"https://drive.google.com/uc?export=download&id={id}");
        return uri;
    }

    public static async Task<string[]> Fetch(Uri address)
    {
        if (address.IsFile)
        {
            using var file = new FileStream(address.LocalPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            // Bound the read itself: the file may grow after any length check.
            var buffer = new byte[MaxBytes + 1];
            int total = 0, read;
            while (total < buffer.Length && (read = await file.ReadAsync(buffer.AsMemory(total))) > 0)
                total += read;
            if (total > MaxBytes)
                throw new IOException(T("문구 파일이 64KB보다 큽니다.", "The message file is larger than 64 KB."));
            return Parse(Encoding.UTF8.GetString(buffer, 0, total));
        }

        using var response = await Http.GetAsync(address);
        response.EnsureSuccessStatusCode();
        // A private link answers with a sign-in or preview page, which must not scroll as text.
        if (response.Content.Headers.ContentType?.MediaType == "text/html")
            throw new HttpRequestException(T("텍스트 파일이 아니라 웹 페이지가 왔습니다. 링크를 ‘링크가 있는 모든 사용자’에게 공개했는지 확인하세요.", "The link returned a web page, not a text file. Check that anyone with the link can view it."));
        return Parse(await response.Content.ReadAsStringAsync());
    }
}
