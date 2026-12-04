using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GMessages.Protocol.Http;
using GMessages.Protocol.Proto;
using Microsoft.Extensions.Logging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace GMessages.Presentation.Messaging;

/// <summary>
/// Fetches the preview card of a link, with its title, site and image, as the phone app does. The phone sends no card.
/// </summary>
/// <remarks>
/// <para>
/// The other side chooses the link, so a fetch is a privacy and safety risk, and the rules are strict. The previewer
/// fetches only HTTPS links on port 443 to a named public host, as <see cref="IsAllowed"/> checks. It refuses IP
/// literals, <c>localhost</c> and <c>*.local</c>. The handler from <see cref="CreateHandler"/> resolves the host
/// itself. It connects only to the address that <see cref="IsPublic"/> vetted, on each redirect hop too. Thus DNS
/// rebinding cannot reach the local network. <see cref="IsAllowed"/> also checks each redirect hop. The previewer sends
/// no cookies or credentials. A link that the system sends through a proxy goes through that proxy. The proxy looks up
/// the host, so the handler vets the address of the host from its own lookup only. At most 4 previews fetch at the same
/// time.
/// </para>
/// <para>
/// A page must be <c>text/html</c> within <see cref="MaxPageBytes"/>. An image must be <c>image/*</c>,
/// <c>application/octet-stream</c> or untyped, within <see cref="MaxImageBytes"/>, and Windows must decode it. A page
/// must answer within <see cref="RequestTimeout"/>, and an image within <see cref="PictureTimeout"/>.
/// <see cref="ShrinkAsync"/> scales down an image wider than <see cref="MaxImageWidth"/>. The results, failures
/// included, stay in memory for the last 50 links. The list holds fewer links when their images pass 4 MB. The
/// previewer never writes them to disk. The log holds only the error type of a failure, never the link, title or
/// description.
/// </para>
/// </remarks>
public sealed partial class LinkPreviewer : IDisposable
{
    /// <summary>The largest page that the previewer reads, in bytes. A bigger page gives no preview.</summary>
    public const int MaxPageBytes = 262_144;

    /// <summary>
    /// The largest image that the previewer reads, in bytes. A bigger one gives a card without it. A share image is
    /// often a PNG of more than 1 MB. The previewer shrinks it before it keeps it.
    /// </summary>
    public const int MaxImageBytes = 5 * 1_048_576;

    // The largest site icon that the previewer reads, in bytes. A bigger one gives a card without it.
    private const int MaxIconBytes = 256 * 1024;

    // Each place of a site icon gets this long. A slow icon must not hold the card.
    private static readonly TimeSpan IconTimeout = TimeSpan.FromSeconds(2);

    // The second labels of country suffixes such as co.uk, com.au and ac.jp. A parent domain made of one of these and a
    // 2-letter country is a public suffix, not a site.
    private static readonly HashSet<string> CountrySecondLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "ac", "co", "com", "edu", "gov", "ne", "net", "or", "org",
    };

    // Hosts whose subdomains are the sites of different people. A site there never takes the icon of the host.
    private static readonly HashSet<string> SharedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "azurewebsites.net", "blogspot.com", "firebaseapp.com", "github.io", "gitlab.io", "herokuapp.com",
        "netlify.app", "pages.dev", "tumblr.com", "vercel.app", "web.app", "wordpress.com",
    };

    // The tags that a page without og:image can name its share image in.
    private static readonly HashSet<string> ImageKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "og:image:url",
        "og:image:secure_url",
        "twitter:image",
        "twitter:image:src",
    };

    // The tags that a page without og:description can give its summary in.
    private static readonly HashSet<string> DescriptionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "twitter:description",
        "description",
    };

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan PictureTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The widest card image that the previewer keeps, in pixels. The fetch shrinks a wider one.</summary>
    public const int MaxImageWidth = 480;

    // The largest card image that the previewer decodes: on each side, and in pixels in all. The shrink only scales
    // down, so the kept height also stays within the side limit.
    private const int MaxImageSide = 8192;
    private const long MaxImagePixels = 16_000_000;

    // The number of links whose results stay in memory, and the byte budget of their images.
    private const int CacheSize = 50;
    private const int CacheImageBytes = 4 * 1024 * 1024;

    private const int MaxRedirects = 3;

    // The largest oEmbed answer that the previewer reads, in bytes. YouTube answers with about 1 KB.
    private const int MaxOEmbedBytes = 65_536;

    // The hosts of YouTube. A link to them asks the oEmbed of YouTube for its card, not the page.
    private static readonly HashSet<string> YouTubeHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtu.be",
    };

    private const int MaxFetches = 4;

    // The longest title or site that the previewer keeps, in characters. The card shows 2 lines at most.
    private const int MaxTextLength = 300;

    // The longest time that a regular expression can spend on a page, so a hostile page cannot stall the parse.
    private const int HtmlTimeoutMs = 500;

    // A link ends before this punctuation, as in the link detection of a browser or of Windows.
    private const string TrailingPunctuation = ".,;:!?)]}'\"";

    private readonly HttpClient _http;
    private readonly bool _allowLoopback;
    private readonly ILogger _log;

    // Limits the number of previews that fetch at the same time, for any number of links in a chat.
    private readonly SemaphoreSlim _fetchSlots = new(MaxFetches);

    // Dispose cancels this source, so running fetches stop.
    private readonly CancellationTokenSource _closing = new();

    // The fetch of each link, running or done, null results included. The order is least recently used first.
    private readonly Lock _cacheLock = new();
    private readonly OrderedDictionary<Uri, Task<LinkPreview?>> _cache = [];

    // The links in the cache whose card came from the phone. Guarded by _cacheLock.
    private readonly HashSet<Uri> _fromPhone = [];

    // The icon fetch of each site, running or done, so links to the same site share one icon. Guarded by _cacheLock.
    private readonly Dictionary<string, Task<byte[]?>> _icons = [];

    /// <summary>
    /// Creates the previewer.
    /// </summary>
    /// <param name="handler">
    /// Sends the requests: <see cref="CreateHandler"/> in the app, a fake in tests. The previewer disposes it.
    /// </param>
    /// <param name="allowLoopback">
    /// True only in UI test runs, so the fake server at <c>http://127.0.0.1</c> gets previews.
    /// </param>
    /// <param name="log">Takes the failures, by error type only.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public LinkPreviewer(HttpMessageHandler handler, bool allowLoopback, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(log);

        _http          = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _allowLoopback = allowLoopback;
        _log           = log;
    }

    /// <summary>
    /// Creates the previewer with the vetted handler of the app from <see cref="CreateHandler"/>. The caller gives the
    /// loopback flag only once.
    /// </summary>
    /// <param name="allowLoopback">
    /// True only in UI test runs, so the fake server at <c>http://127.0.0.1</c> gets previews.
    /// </param>
    /// <param name="log">Takes the failures, by error type only.</param>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> is null.</exception>
    public LinkPreviewer(bool allowLoopback, ILogger log)
        : this(CreateHandler(allowLoopback), allowLoopback, log)
    {
    }

    // The handler uses the proxy of the system, as a browser does.
    private static SocketsHttpHandler CreateHandler(bool allowLoopback) => new()
    {
        UseCookies             = false,
        PreAuthenticate        = false,
        AllowAutoRedirect      = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout         = RequestTimeout,
        ConnectCallback        = (context, ct) => ConnectAsync(context, allowLoopback, ct),
    };

    /// <summary>
    /// Finds the first web link in a message, without the punctuation of a sentence around it, with its place in the
    /// text.
    /// </summary>
    /// <remarks>
    /// The link is the first run of non-spaces that starts with <c>http://</c> or <c>https://</c>. The method removes
    /// <c>.,;:!?)]}'"</c> from its end. A closing bracket stays when the link opened it. Thus
    /// <c>https://en.wikipedia.org/wiki/Foo_(bar)</c> keeps its <c>)</c>. The text of the link, at
    /// <see cref="TextLink.Start"/> for <see cref="TextLink.Length"/>, is the address exactly as sent.
    /// </remarks>
    /// <param name="text">The message text.</param>
    /// <returns>The link and its place, or null when there is none.</returns>
    public static TextLink? FirstTextLink(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        foreach (Match match in LinkPattern().Matches(text))
        {
            string link = TrimLink(match.Value);
            if (Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && IsWebScheme(uri))
            {
                return new TextLink(match.Index, link.Length, uri);
            }
        }

        return null;
    }

    /// <summary>
    /// Finds every web link in the text of a message, so the bubble can show them as links.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A link starts with <c>http://</c>, <c>https://</c> or <c>www.</c> at the start of a word. It runs to the next
    /// space or emoji, VS16 and zero-width joiners included. The method removes the same punctuation from its end as
    /// <see cref="FirstTextLink"/>. A bare <c>www.</c> host opens over <c>https</c>.
    /// </para>
    /// <para>
    /// The method gives only <c>http</c> and <c>https</c> addresses with no user name. Thus a <c>file:</c>,
    /// <c>javascript:</c> or <c>ms-</c> link stays plain text. So does a link that hides its real host behind a user
    /// name, such as <c>www.bank.com@evil.example</c>. The method works on the shown text from
    /// <see cref="ChatFormat.WithColorEmoji"/> and on the original text.
    /// </para>
    /// </remarks>
    /// <param name="text">The message text.</param>
    /// <returns>The links in order, or empty when there are none.</returns>
    public static IReadOnlyList<TextLink> FindLinks(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<TextLink> links = [];
        foreach (Match match in TextLinkPattern().Matches(text))
        {
            string shown   = TrimLink(match.Value);
            string address = shown.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + shown : shown;
            if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && IsWebScheme(uri)
                && uri.Host.Length > 0 && uri.UserInfo.Length == 0)
            {
                links.Add(new TextLink(match.Index, shown.Length, uri));
            }
        }

        return links;
    }

    /// <summary>
    /// Tells whether the previewer can fetch a link for a preview.
    /// </summary>
    /// <remarks>
    /// The link must be HTTPS on port 443, to a named host with a dot in it. The method refuses an IP literal,
    /// <c>localhost</c>, <c>*.local</c> and a single-label intranet name. It also refuses a user name and password in
    /// the link. With <paramref name="allowLoopback"/> in UI test runs, it also allows an <c>http</c> or <c>https</c>
    /// link to <c>127.0.0.1</c>. The handler checks where the host really points when it connects.
    /// </remarks>
    /// <param name="url">The link.</param>
    /// <param name="allowLoopback">True only in UI test runs.</param>
    /// <returns>True when the previewer can fetch the link.</returns>
    public static bool IsAllowed(Uri url, bool allowLoopback)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!url.IsAbsoluteUri || url.UserInfo.Length > 0)
        {
            return false;
        }

        // UI test runs use the fake server on 127.0.0.1.
        if (allowLoopback && url.HostNameType == UriHostNameType.IPv4 && url.IsLoopback && IsWebScheme(url))
        {
            return true;
        }

        if (url.Scheme != Uri.UriSchemeHttps || url.Port != 443 || url.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        string host = url.IdnHost.TrimEnd('.');
        return host.Contains('.', StringComparison.Ordinal)
            && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            && !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Tells whether an address is on the public internet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The method refuses these IPv4 ranges: loopback, private 10/8, 172.16/12 and 192.168/16, link-local 169.254/16,
    /// and CGNAT 100.64/10. It also refuses the IETF protocol and documentation ranges 192.0.0/24, 192.0.2/24,
    /// 198.51.100/24 and 203.0.113/24, and the benchmark range 198.18/15. It refuses the unspecified range 0/8, and
    /// multicast and reserved 224/4 and 240/4.
    /// </para>
    /// <para>
    /// The method refuses these IPv6 ranges: loopback, unspecified ::, private fc00::/7, link-local fe80::/10,
    /// multicast ff00::/8, and the old site-local range. It judges an IPv6 address that carries an IPv4 address by that
    /// IPv4 address. Such addresses are IPv4-mapped, as <c>::ffff:10.0.0.1</c>, NAT64 64:ff9b::/96, and 6to4 2002::/16.
    /// The method always refuses local-use NAT64 64:ff9b:1::/48, because the network picks its layout. It always
    /// refuses Teredo 2001::/32, SIIT ::ffff:0:0/96 and IPv4-compatible ::/96 too.
    /// </para>
    /// </remarks>
    /// <param name="address">The address.</param>
    /// <returns>True when the address is public.</returns>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] octets = address.GetAddressBytes();
            return !(octets[0] == 0
                || octets[0] == 10
                || (octets[0] == 100 && (octets[1] & 0xC0) == 64)
                || (octets[0] == 169 && octets[1] == 254)
                || (octets[0] == 172 && (octets[1] & 0xF0) == 16)
                || (octets[0] == 192 && octets[1] == 168)
                || (octets[0] == 192 && octets[1] == 0 && (octets[2] == 0 || octets[2] == 2))
                || (octets[0] == 198 && (octets[1] & 0xFE) == 18)
                || (octets[0] == 198 && octets[1] == 51 && octets[2] == 100)
                || (octets[0] == 203 && octets[1] == 0 && octets[2] == 113)
                || octets[0] >= 224);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] bytes = address.GetAddressBytes();

            // 6to4 and well-known NAT64 carry an IPv4 address. The method judges them by that address.
            if (bytes is [0x20, 0x02, ..])
            {
                return IsPublic(new IPAddress(bytes.AsSpan(2, 4)));
            }

            if (bytes is [0x00, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0, ..])
            {
                return IsPublic(new IPAddress(bytes.AsSpan(12, 4)));
            }

            // The network chooses the layout of local-use NAT64 /48 (RFC 8215), so the method always refuses it.
            // It also refuses Teredo, SIIT and IPv4-compatible ::/96. The last range also holds ::.
            if (bytes is [0x00, 0x64, 0xFF, 0x9B, 0x00, 0x01, ..]
                || bytes is [0x20, 0x01, 0x00, 0x00, ..]
                || bytes is [0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0, 0, ..]
                || bytes.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0)
            {
                return false;
            }

            return !(address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast
                || (bytes[0] & 0xFE) == 0xFC);
        }

        return false;
    }

    /// <summary>
    /// Reads the parts of the preview from the head of a page, with regular expressions only.
    /// </summary>
    /// <remarks>
    /// The title is <c>og:title</c>, else <c>&lt;title&gt;</c>. The site is always the real host of the page without
    /// <c>www.</c>, never the claim of the page. Thus a card cannot pose as another site. The attributes can come in
    /// any order and with any quotes. The method removes tags, decodes entities, removes direction-control characters
    /// and collapses spaces in the title. It then cuts the title to 300 characters. The description is
    /// <c>og:description</c>, else <c>twitter:description</c> or <c>description</c>, cleaned as the title. The image is <c>og:image</c>, else
    /// <c>og:image:url</c>, <c>og:image:secure_url</c>, <c>twitter:image</c> or <c>twitter:image:src</c>, resolved
    /// against <paramref name="page"/>, and the method keeps it only when <see cref="IsAllowed"/> allows it.
    /// </remarks>
    /// <param name="html">The page.</param>
    /// <param name="page">The address of the page after redirects, for relative image links and the host.</param>
    /// <param name="allowLoopback">True only in UI test runs.</param>
    /// <returns>The parts, or null when the page has no title.</returns>
    internal static (string Title, string Site, Uri? Image, string Description)? ParseHead(string html, Uri page, bool allowLoopback = false)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(page);

        string head = HeadOf(html);

        // The first tag of each kind wins. The image and the description are their og tags, else the first tag that a
        // page uses in their place.
        string? ogTitle        = null;
        string? ogImage        = null;
        string? ogDescription  = null;
        string? altImage       = null;
        string? altDescription = null;
        foreach (Match tag in MetaTag().Matches(head))
        {
            string? key     = null;
            string? content = null;
            foreach (Match attribute in Attribute().Matches(tag.Value))
            {
                string name  = attribute.Groups["name"].Value;
                string value = attribute.Groups["value"].Value;
                if (name.Equals("property", StringComparison.OrdinalIgnoreCase) || name.Equals("name", StringComparison.OrdinalIgnoreCase))
                {
                    key = value.Trim();
                }
                else if (name.Equals("content", StringComparison.OrdinalIgnoreCase))
                {
                    content = value;
                }
            }

            if (key is null || content is null)
            {
                continue;
            }

            if (key.Equals("og:title", StringComparison.OrdinalIgnoreCase))
            {
                ogTitle ??= content;
            }
            else if (key.Equals("og:image", StringComparison.OrdinalIgnoreCase))
            {
                ogImage ??= content;
            }
            else if (key.Equals("og:description", StringComparison.OrdinalIgnoreCase))
            {
                ogDescription ??= content;
            }
            else if (ImageKeys.Contains(key))
            {
                altImage ??= content;
            }
            else if (DescriptionKeys.Contains(key))
            {
                altDescription ??= content;
            }
        }

        ogImage       = string.IsNullOrWhiteSpace(ogImage) ? altImage : ogImage;
        ogDescription = string.IsNullOrWhiteSpace(ogDescription) ? altDescription : ogDescription;

        string title = PlainText(ogTitle);
        if (title.Length == 0 && TitleTag().Match(head) is { Success: true } titleTag)
        {
            title = PlainText(titleTag.Groups["text"].Value);
        }

        if (title.Length == 0)
        {
            return null;
        }

        string site = SiteOf(page);

        // An empty image link resolves to the page itself, so it gives no image.
        Uri? image = !string.IsNullOrWhiteSpace(ogImage)
            && Uri.TryCreate(page, WebUtility.HtmlDecode(ogImage).Trim(), out Uri? resolved)
            && IsAllowed(resolved, allowLoopback)
                ? resolved
                : null;

        return (title, site, image, PlainText(ogDescription));
    }

    /// <summary>
    /// Reads the site icon that a page names in its head.
    /// </summary>
    /// <remarks>
    /// The icon is the first <c>&lt;link&gt;</c> whose <c>rel</c> holds <c>icon</c>, such as <c>icon</c> or
    /// <c>shortcut icon</c>, else the first <c>apple-touch-icon</c>. An SVG icon does not count, because the card shows
    /// only bitmaps. Each link resolves against <paramref name="page"/>, and counts only when <see cref="IsAllowed"/>
    /// allows it. A link that does not count gives way to the next one.
    /// </remarks>
    /// <param name="html">The page.</param>
    /// <param name="page">The address of the page after redirects, for a relative icon link.</param>
    /// <param name="allowLoopback">True only in UI test runs.</param>
    /// <returns>The address of the icon, or null when the page names none.</returns>
    internal static Uri? ParseIcon(string html, Uri page, bool allowLoopback = false)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(page);

        Uri? icon  = null;
        Uri? touch = null;
        foreach (Match tag in LinkTag().Matches(HeadOf(html)))
        {
            string? rel  = null;
            string? href = null;
            string? type = null;
            foreach (Match attribute in Attribute().Matches(tag.Value))
            {
                string name  = attribute.Groups["name"].Value;
                string value = attribute.Groups["value"].Value;
                if (name.Equals("rel", StringComparison.OrdinalIgnoreCase))
                {
                    rel = value;
                }
                else if (name.Equals("href", StringComparison.OrdinalIgnoreCase))
                {
                    href = value;
                }
                else if (name.Equals("type", StringComparison.OrdinalIgnoreCase))
                {
                    type = value;
                }
            }

            // An SVG icon cannot show on the card.
            if (rel is null || string.IsNullOrWhiteSpace(href)
                || (type?.Contains("svg", StringComparison.OrdinalIgnoreCase) ?? false)
                || href.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // A link that does not resolve or is not allowed, such as a data: icon, gives way to the next one.
            if (!Uri.TryCreate(page, WebUtility.HtmlDecode(href).Trim(), out Uri? resolved) || !IsAllowed(resolved, allowLoopback))
            {
                continue;
            }

            string[] rels = rel.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (rels.Contains("icon", StringComparer.OrdinalIgnoreCase))
            {
                icon ??= resolved;
            }
            else if (rels.Any(value => value.StartsWith("apple-touch-icon", StringComparison.OrdinalIgnoreCase)))
            {
                touch ??= resolved;
            }
        }

        return icon ?? touch;
    }

    /// <summary>
    /// Lists the places of the site icon, in the order to try them.
    /// </summary>
    /// <remarks>
    /// The icon that the page names comes first. Then comes <c>/favicon.ico</c> of the site, then of each parent
    /// domain, because a subdomain such as <c>support.google.com</c> often has no icon of its own and uses the icon of
    /// <c>google.com</c>. The list stops at 2 labels. It stops before a country suffix such as <c>co.uk</c>, which is not
    /// a site, and before a shared host such as <c>github.io</c>, whose icon is not the icon of the sites on it. An IP
    /// address has no parents.
    /// </remarks>
    /// <param name="declared">The icon that the page names, or null.</param>
    /// <param name="site">The address of the site after redirects.</param>
    /// <returns>The places, with no repeats.</returns>
    internal static IReadOnlyList<Uri> IconCandidates(Uri? declared, Uri site)
    {
        ArgumentNullException.ThrowIfNull(site);

        var candidates = new List<Uri>();
        if (declared is not null)
        {
            candidates.Add(declared);
        }

        string[] labels = site.HostNameType == UriHostNameType.Dns ? site.IdnHost.Split('.') : [site.IdnHost];
        for (int start = 0; start < Math.Max(1, labels.Length - 1); start++)
        {
            string[] hostLabels  = labels[start..];
            string host          = string.Join('.', hostLabels);
            bool isCountrySuffix = hostLabels.Length == 2 && hostLabels[1].Length == 2 && CountrySecondLabels.Contains(hostLabels[0]);
            if (start > 0 && (isCountrySuffix || SharedHosts.Contains(host)))
            {
                break;
            }

            var favicon = new UriBuilder(site) { Host = host, Path = "/favicon.ico", Query = string.Empty, Fragment = string.Empty }.Uri;
            if (!candidates.Contains(favicon))
            {
                candidates.Add(favicon);
            }
        }

        return candidates;
    }

    /// <summary>
    /// Reads the parts of a YouTube card from the oEmbed answer of YouTube.
    /// </summary>
    /// <remarks>
    /// The title is <c>title</c>. It is plain text, not HTML, so the method keeps its tags and entities as written. It
    /// only removes direction-control characters, collapses spaces and cuts it to 300 characters. The site is always
    /// <c>youtube.com</c>. The image is <c>thumbnail_url</c>, kept only when <see cref="IsAllowed"/> allows it. oEmbed
    /// gives no description, so the description is empty.
    /// </remarks>
    /// <param name="json">The answer of the oEmbed endpoint.</param>
    /// <param name="allowLoopback">True only in UI test runs.</param>
    /// <returns>The parts, or null when the answer is not JSON or has no title.</returns>
    internal static (string Title, string Site, Uri? Image, string Description)? ParseOEmbed(byte[] json, bool allowLoopback = false)
    {
        ArgumentNullException.ThrowIfNull(json);

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root            = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string title = root.TryGetProperty("title", out JsonElement titleElement) && titleElement.ValueKind == JsonValueKind.String
                ? CleanText(titleElement.GetString())
                : string.Empty;
            if (title.Length == 0)
            {
                return null;
            }

            Uri? image = root.TryGetProperty("thumbnail_url", out JsonElement thumbnailElement) && thumbnailElement.ValueKind == JsonValueKind.String
                && Uri.TryCreate(thumbnailElement.GetString(), UriKind.Absolute, out Uri? thumbnail) && IsAllowed(thumbnail, allowLoopback)
                    ? thumbnail
                    : null;

            return (title, "youtube.com", image, string.Empty);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives the preview of a link, and fetches it the first time.
    /// </summary>
    /// <remarks>
    /// The previewer never requests a link that <see cref="IsAllowed"/> refuses. The results of the last 50 links, null
    /// included, stay in memory. A second call for a link whose fetch still runs shares that fetch. The method never
    /// throws: any failure, or a canceled <paramref name="ct"/>, gives null. With the card of the phone, the previewer
    /// takes its text and fetches only its image, not the page, because a site such as Instagram hides its card from a
    /// plain fetch. That card also replaces a cached card from the page for the link.
    /// </remarks>
    /// <param name="url">The link.</param>
    /// <param name="ct">Stops the wait. The fetch itself continues for the cache.</param>
    /// <param name="phone">The card that the phone fetched for the link, or null.</param>
    /// <returns>The preview, or null when there is none.</returns>
    public async Task<LinkPreview?> GetAsync(Uri url, CancellationToken ct, LinkPreviewData? phone = null)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!IsAllowed(url, _allowLoopback))
        {
            return null;
        }

        // A card of the phone with no text is no card, so it never takes the place of a later card with text.
        if (PhoneHead(url, phone, _allowLoopback) is null)
        {
            phone = null;
        }

        Task<LinkPreview?> fetch;
        lock (_cacheLock)
        {
            // A card from the phone replaces a card from the page, done or still running, because the page of a site
            // such as Instagram gives only a login wall. The fetch starts on the pool, because the proxy lookup of
            // Windows can block for seconds.
            bool reuse = _cache.Remove(url, out Task<LinkPreview?>? cached) && (phone is null || _fromPhone.Contains(url));
            fetch      = reuse ? cached! : Task.Run(() => FetchAsync(url, phone));
            if (!reuse && phone is not null)
            {
                _fromPhone.Add(url);
            }

            // The most recently used link goes last. The oldest links drop off the front past 50 links or 4 MB of
            // images, but the newest link always stays.
            _cache.Add(url, fetch);
            while (_cache.Count > 1 && (_cache.Count > CacheSize || CachedImageBytes() > CacheImageBytes))
            {
                _fromPhone.Remove(_cache.GetAt(0).Key);
                _cache.RemoveAt(0);
            }
        }

        try
        {
            return await fetch.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fetches a picture that a message pastes, such as a GIF from the emoji panel. The fetch uses the same vetted
    /// handler as the cards.
    /// </summary>
    /// <remarks>
    /// The rules of a card page apply. <see cref="IsAllowed"/> checks each hop, with 3 redirects at most and no
    /// cookies. The previewer does not shrink or cache the picture, because the app sends it as an attachment at
    /// full size. The method never throws. Any failure, a different type, a body over <paramref name="maxBytes"/>, or a
    /// canceled <paramref name="ct"/> gives null.
    /// </remarks>
    /// <param name="uri">The address of the picture.</param>
    /// <param name="mime">The type that the response must declare, such as <c>image/gif</c>.</param>
    /// <param name="maxBytes">The most bytes that the method reads.</param>
    /// <param name="ct">Stops the fetch.</param>
    /// <returns>The bytes of the picture, or null when there are none.</returns>
    public async Task<byte[]?> FetchImageAsync(Uri uri, string mime, long maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentException.ThrowIfNullOrEmpty(mime);

        if (!IsAllowed(uri, _allowLoopback))
        {
            return null;
        }

        return (await GetBodyAsync(uri, mime, maxBytes, PictureTimeout, ct: ct).ConfigureAwait(false))?.Body;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _closing.Cancel();
        _closing.Dispose();
        _http.Dispose();
    }

    // Fetches the page, then its image and its site icon. A page without a title gives nothing. A missing image or icon
    // only drops it. With the card of the phone, only its image and its icon are fetched.
    private async Task<LinkPreview?> FetchAsync(Uri url, LinkPreviewData? phone)
    {
        bool hasSlot = false;
        try
        {
            await _fetchSlots.WaitAsync(_closing.Token).ConfigureAwait(false);
            hasSlot = true;

            // The card of the phone has no page, so its icon is /favicon.ico of the link.
            (string Title, string Site, Uri? Image, string Description)? head         = PhoneHead(url, phone, _allowLoopback);
            Uri?                                                         declaredIcon = null;
            Uri                                                          site         = url;
            if (head is null)
            {
                (head, declaredIcon, site) = await GetHeadAsync(url).ConfigureAwait(false);
            }

            if (head is not { } card)
            {
                return null;
            }

            // The icon loads while the image does. A share image is bigger than a page, so it gets the longer time of a
            // picture.
            Task<byte[]?> iconFetch = GetIconAsync(declaredIcon, site);
            byte[]? image           = card.Image is { } imageUrl ? (await GetBodyAsync(imageUrl, "image/*", MaxImageBytes, PictureTimeout).ConfigureAwait(false))?.Body : null;
            byte[]? icon            = await IconOrNullAsync(iconFetch).ConfigureAwait(false);
            return new LinkPreview(url, card.Title, card.Site, image is null ? null : await ShrinkAsync(image).ConfigureAwait(false), card.Description, icon);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError(ex);
            return null;
        }
        finally
        {
            if (hasSlot)
            {
                _fetchSlots.Release();
            }
        }
    }

    // Gives the parts of the card from the card of the phone, or null when it has no text. The title and the description
    // are plain text. The site is still the real host of the link, and the image must pass IsAllowed.
    private static (string Title, string Site, Uri? Image, string Description)? PhoneHead(Uri url, LinkPreviewData? phone, bool allowLoopback)
    {
        string title       = CleanText(phone?.Title);
        string description = CleanText(phone?.Description);
        if (title.Length == 0 && description.Length == 0)
        {
            return null;
        }

        // An empty image link resolves to the link itself, so it gives no image.
        Uri? image = !string.IsNullOrWhiteSpace(phone!.ImageURL)
            && Uri.TryCreate(url, phone.ImageURL, out Uri? resolved) && IsAllowed(resolved, allowLoopback)
                ? resolved
                : null;
        return (title, SiteOf(url), image, description);
    }

    // Gives the parts of the card, the icon that the page names, and the address of the site after redirects. A page of
    // YouTube runs past MaxPageBytes before its tags, so a YouTube link, Shorts included, asks the oEmbed of YouTube
    // first. Its small JSON answer holds the title and the thumbnail, and its site is youtube.com. A link that oEmbed
    // does not know, such as a channel, falls back to the page.
    private async Task<((string Title, string Site, Uri? Image, string Description)? Head, Uri? Icon, Uri Site)> GetHeadAsync(Uri url)
    {
        if (YouTubeHosts.Contains(url.IdnHost))
        {
            var oEmbedUrl = new Uri("https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString(url.AbsoluteUri));
            if (await GetBodyAsync(oEmbedUrl, "application/json", MaxOEmbedBytes, RequestTimeout).ConfigureAwait(false) is { } answer
                && ParseOEmbed(answer.Body, _allowLoopback) is { } card)
            {
                return (card, null, new Uri("https://www.youtube.com/"));
            }
        }

        if (await GetBodyAsync(url, "text/html", MaxPageBytes, RequestTimeout).ConfigureAwait(false) is not { } page)
        {
            return (null, null, url);
        }

        string html = Decode(page.Body, page.CharSet);
        (string Title, string Site, Uri? Image, string Description)? head = ParseHead(html, page.Final, _allowLoopback);
        if (head is null)
        {
            LogSkipped("no title");
        }

        return (head, ParseIcon(html, page.Final, _allowLoopback), page.Final);
    }

    // Links to the same site share one icon fetch, so the icon downloads and stays in memory once. A site with no icon
    // keeps its null result. A fetch that failed on a network error faults, so the next link fetches again. The cache
    // drops all icons at CacheSize sites.
    private Task<byte[]?> GetIconAsync(Uri? declared, Uri site)
    {
        string key = declared?.AbsoluteUri ?? site.GetLeftPart(UriPartial.Authority);
        lock (_cacheLock)
        {
            if (_icons.TryGetValue(key, out Task<byte[]?>? known) && !known.IsFaulted && !known.IsCanceled)
            {
                return known;
            }

            if (_icons.Count >= CacheSize)
            {
                _icons.Clear();
            }

            Task<byte[]?> fetch = FetchIconAsync(declared, site);
            _icons[key]         = fetch;
            return fetch;
        }
    }

    // Fetches the site icon from the first of IconCandidates that answers with a bitmap. A site with none gives no icon.
    // When no candidate gives an icon and a request failed, the task faults.
    private async Task<byte[]?> FetchIconAsync(Uri? declared, Uri site)
    {
        bool requestFailed = false;
        foreach (Uri icon in IconCandidates(declared, site))
        {
            if (!IsAllowed(icon, _allowLoopback))
            {
                continue;
            }

            try
            {
                if ((await GetBodyAsync(icon, "image/*", MaxIconBytes, IconTimeout, throwOnError: true).ConfigureAwait(false))?.Body is { Length: > 0 } bytes
                    && await IsBitmapAsync(bytes).ConfigureAwait(false))
                {
                    return bytes;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                requestFailed = true;
            }
        }

        return requestFailed ? throw new HttpRequestException("No icon candidate answered.") : null;
    }

    // The card cannot show bytes that Windows cannot read, such as an SVG or an HTML page sent as an image.
    private static async Task<bool> IsBitmapAsync(byte[] bytes)
    {
        try
        {
            using IRandomAccessStream input = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
            return !IsTooLarge(await BitmapDecoder.CreateAsync(input));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static async Task<byte[]?> IconOrNullAsync(Task<byte[]?> iconFetch)
    {
        try
        {
            return await iconFetch.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Makes a card image small. The method scales an image wider than <see cref="MaxImageWidth"/> down to that width,
    /// with its EXIF orientation applied. It saves the result as JPEG, or as PNG when any pixel is transparent.
    /// </summary>
    /// <remarks>
    /// An image that is narrow enough keeps its own bytes, so a small GIF still moves. Bytes that Windows cannot read
    /// give no image, because the card cannot show them. An image over 8192 pixels on a side or 16 million pixels in
    /// all also gives no image. A few bytes can claim a huge size, and a remote sender picks the link.
    /// </remarks>
    /// <param name="bytes">The image as fetched.</param>
    /// <returns>The image to keep, or null for none.</returns>
    private static async Task<byte[]?> ShrinkAsync(byte[] bytes)
    {
        try
        {
            using IRandomAccessStream input = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
            BitmapDecoder decoder           = await BitmapDecoder.CreateAsync(input);

            if (IsTooLarge(decoder))
            {
                return null;
            }

            if (decoder.OrientedPixelWidth <= MaxImageWidth)
            {
                return bytes;
            }

            // Windows scales first, and then flips and rotates. Thus the transform takes the stored size. The pixels
            // come out upright, and turn a quarter when the orientation swaps the sides.
            double scale  = (double)MaxImageWidth / decoder.OrientedPixelWidth;
            var transform = new BitmapTransform
            {
                ScaledWidth       = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight      = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            PixelDataProvider data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            byte[] pixels          = data.DetachPixelData();
            (uint width, uint height) = decoder.OrientedPixelWidth == decoder.PixelWidth
                ? (transform.ScaledWidth, transform.ScaledHeight)
                : (transform.ScaledHeight, transform.ScaledWidth);

            // Any pixel that is not fully opaque keeps PNG. Else the image becomes JPEG.
            bool transparent = false;
            for (int i = 3; i < pixels.Length && !transparent; i += 4)
            {
                transparent = pixels[i] != 255;
            }

            using var output      = new MemoryStream();
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(transparent ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId, output.AsRandomAccessStream());
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, transparent ? BitmapAlphaMode.Straight : BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
            await encoder.FlushAsync();
            return output.ToArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    // A few bytes can claim a huge size, and too many pixels are not safe to decode. The bubble does not get such an
    // image either.
    private static bool IsTooLarge(BitmapDecoder decoder) =>
        decoder.PixelWidth > MaxImageSide || decoder.PixelHeight > MaxImageSide
        || (long)decoder.PixelWidth * decoder.PixelHeight > MaxImagePixels;

    // The bytes of the images of the cached previews. A fetch that still runs counts as none. Icons are shared by site
    // and capped by _icons, so they do not count. The caller holds the cache lock.
    private long CachedImageBytes() =>
        _cache.Values.Sum(fetch => fetch.IsCompletedSuccessfully && fetch.Result?.Image is { } image ? (long)image.Length : 0L);

    // Sends 1 GET within the time and size limits, for the wanted type. Each hop, redirects included, must be allowed.
    // Else the method logs the reason or error type and gives null.
    // With throwOnError, an error throws after the log, so the caller can tell it from a refused answer.
    private async Task<(byte[] Body, string? CharSet, Uri Final)?> GetBodyAsync(Uri url, string accept, long maxBytes, TimeSpan timeLimit, bool throwOnError = false, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token, ct);
            timeout.CancelAfter(timeLimit);

            for (int hop = 0; ; hop++)
            {
                if (await GetHopAsync(url, accept, maxBytes, timeout.Token).ConfigureAwait(false) is not { } answer)
                {
                    return null;
                }

                if (answer.RedirectTo is null)
                {
                    return (answer.Body, answer.CharSet, url);
                }

                if (hop == MaxRedirects)
                {
                    LogSkipped("too many redirects");
                    return null;
                }

                url = answer.RedirectTo;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError(ex);
            if (throwOnError)
            {
                throw;
            }

            return null;
        }
    }

    // Sends 1 hop and gives the target of a redirect, or the body. A refused hop logs its reason and gives null.
    private async Task<(byte[] Body, string? CharSet, Uri? RedirectTo)?> GetHopAsync(Uri url, string accept, long maxBytes, CancellationToken ct)
    {
        if (!IsAllowed(url, _allowLoopback))
        {
            LogSkipped("link not allowed");
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", GmConstants.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", accept);

        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        // The next hop of a redirect gets the same checks as the first hop.
        if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
        {
            return ([], null, new Uri(url, location));
        }

        // Some servers send an image as octet-stream or with no type. The callers decode an image, so its bytes decide.
        string type = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        bool wanted = accept == "image/*"
            ? (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !type.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
                || type.Length == 0
                || type.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
            : type.Equals(accept, StringComparison.OrdinalIgnoreCase);

        string? refuseReason = !response.IsSuccessStatusCode         ? "status " + (int)response.StatusCode
            : !wanted                                                ? "wrong type"
            : response.Content.Headers.ContentLength > maxBytes      ? "too large"
            : null;
        if (refuseReason is not null)
        {
            LogSkipped(refuseReason);
            return null;
        }

        // The loop reads at most maxBytes, whatever the length header said.
        using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var body      = new MemoryStream();
        byte[] chunk        = new byte[16_384];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > maxBytes)
            {
                LogSkipped("too large");
                return null;
            }

            body.Write(chunk, 0, read);
        }

        return (body.ToArray(), response.Content.Headers.ContentType?.CharSet, null);
    }

    /// <summary>
    /// Gives the host of the link that a new connection is for.
    /// </summary>
    /// <remarks>
    /// An HTTPS link through a proxy opens with a CONNECT request to the proxy. Its Host header names the host of the
    /// link. Any other request names the host in its address.
    /// </remarks>
    /// <param name="opener">The request that opens the connection.</param>
    /// <returns>The host of the link.</returns>
    /// <exception cref="HttpRequestException">The request names no host.</exception>
    internal static string LinkHostOf(HttpRequestMessage opener) =>
        (opener.Method == HttpMethod.Connect ? opener.Headers.Host : opener.RequestUri?.Authority) is { Length: > 0 } authority
            ? new Uri("https://" + authority).IdnHost
            : throw new HttpRequestException(HttpRequestError.ConnectionError, "The request names no host.");

    // Connects only when each address of the host of the link is allowed. Without a proxy, it connects only to those
    // addresses. Through a proxy, the endpoint is the proxy, which looks up the host again.
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, bool allowLoopback, CancellationToken ct)
    {
        string host           = LinkHostOf(context.InitialRequestMessage);
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses.Length == 0 || !addresses.All(a => IsPublic(a) || (allowLoopback && IPAddress.IsLoopback(a))))
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, "The host is not a public address.");
        }

        DnsEndPoint endpoint = context.DnsEndPoint;
        if (!endpoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
        {
            addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    // Decodes the page with its charset, else with UTF-8.
    private static string Decode(byte[] body, string? charset)
    {
        Encoding encoding = Encoding.UTF8;
        try
        {
            if (!string.IsNullOrWhiteSpace(charset))
            {
                encoding = Encoding.GetEncoding(charset.Trim('"', ' '));
            }
        }
        catch (ArgumentException)
        {
            // The method reads an unknown charset as UTF-8.
        }

        return encoding.GetString(body);
    }

    // The log holds the error type only, because the message of an exception can hold the link.
    private void LogError(Exception ex) => LogFailed(ex.GetType().Name);

    // The site is the real host without www. A non-ASCII host shows as punycode, so a look-alike cannot pass as the real
    // host.
    private static string SiteOf(Uri page) => Cap(BareHost(page));

    /// <summary>
    /// Tells whether the card of the phone belongs to the link of the bubble: the same host without <c>www.</c> and the
    /// same path. The phone can drop the scheme or the query, so they count only when the card has them. A query must
    /// match, because it picks the page on a site such as YouTube.
    /// </summary>
    /// <param name="link">The link of the bubble.</param>
    /// <param name="phoneUrl">The link of the card of the phone.</param>
    /// <returns>True when both name the same page.</returns>
    internal static bool SameLink(Uri link, string? phoneUrl)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (string.IsNullOrWhiteSpace(phoneUrl))
        {
            return false;
        }

        string trimmed    = phoneUrl.Trim();
        bool hasScheme    = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        string withScheme = hasScheme ? trimmed : "https://" + trimmed.TrimStart('/');
        return Uri.TryCreate(withScheme, UriKind.Absolute, out Uri? other)
            && string.Equals(BareHost(link), BareHost(other), StringComparison.OrdinalIgnoreCase)
            && string.Equals(link.AbsolutePath.TrimEnd('/'), other.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal)
            && (other.Query.Length == 0 || string.Equals(link.Query, other.Query, StringComparison.Ordinal));
    }

    private static string BareHost(Uri uri) =>
        uri.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.IdnHost[4..] : uri.IdnHost;

    // Removes tags, decodes entities and removes direction controls, which can make text read backward. It then
    // collapses spaces and cuts the text to length.
    private static string PlainText(string? html) =>
        html is null ? string.Empty : CleanText(WebUtility.HtmlDecode(AnyTag().Replace(html, " ")));

    // Cleans plain text, such as an oEmbed title, as PlainText cleans HTML, without the decode and the tag removal.
    private static string CleanText(string? text) =>
        text is null ? string.Empty : Cap(Spaces().Replace(BidiControls().Replace(text, string.Empty), " ").Trim());

    // Only the head holds what a card needs.
    private static string HeadOf(string html)
    {
        int end = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return end >= 0 ? html[..end] : html;
    }

    private static bool IsWebScheme(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    // Cuts the text to MaxTextLength characters, and never splits the surrogate pair of an emoji.
    private static string Cap(string text)
    {
        if (text.Length <= MaxTextLength)
        {
            return text;
        }

        int cut = char.IsHighSurrogate(text[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength;
        return text[..cut].TrimEnd() + "\u2026";
    }

    // Removes the punctuation of a sentence from the end. A closing bracket stays when the link opened that bracket.
    private static string TrimLink(string link)
    {
        // The method counts the brackets once, then updates the counts as characters come off. Thus a long run of ")"
        // stays linear.
        int roundOpen   = link.AsSpan().Count('(');
        int roundClose  = link.AsSpan().Count(')');
        int squareOpen  = link.AsSpan().Count('[');
        int squareClose = link.AsSpan().Count(']');
        int curlyOpen   = link.AsSpan().Count('{');
        int curlyClose  = link.AsSpan().Count('}');

        int end = link.Length;
        while (end > 0 && TrailingPunctuation.Contains(link[end - 1], StringComparison.Ordinal))
        {
            switch (link[end - 1])
            {
                case ')' when roundOpen >= roundClose:
                case ']' when squareOpen >= squareClose:
                case '}' when curlyOpen >= curlyClose:
                    return link[..end];

                case ')':
                    roundClose--;
                    break;

                case ']':
                    squareClose--;
                    break;

                case '}':
                    curlyClose--;
                    break;
            }

            end--;
        }

        return link[..end];
    }

    [GeneratedRegex(@"\bhttps?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    // A link in text ends at a space or an emoji: symbols, surrogate pairs, VS16 and zero-width joiners.
    [GeneratedRegex(@"\b(?:https?://|www\.)[^\s\p{So}\p{Cs}\uFE0F\u200D]+", RegexOptions.IgnoreCase)]
    private static partial Regex TextLinkPattern();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase, HtmlTimeoutMs)]
    private static partial Regex MetaTag();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase, HtmlTimeoutMs)]
    private static partial Regex LinkTag();

    [GeneratedRegex("""(?<name>[\w:-]+)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s"'>]+))""", RegexOptions.None, HtmlTimeoutMs)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"<title\b[^>]*>(?<text>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, HtmlTimeoutMs)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.None, HtmlTimeoutMs)]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("[\u061C\u200E\u200F\u202A-\u202E\u2066-\u2069]")]
    private static partial Regex BidiControls();

    [LoggerMessage(Level = LogLevel.Information, Message = "No link preview ({Reason})")]
    private partial void LogSkipped(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Link preview failed ({ErrorType})")]
    private partial void LogFailed(string errorType);
}
