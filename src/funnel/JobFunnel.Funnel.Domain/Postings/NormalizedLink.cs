using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace JobFunnel.Funnel.Domain.Postings;

/// <summary>
/// A Job Posting's link without what does not tell postings apart, and the posting's id, which is
/// derived from it (Link normalization in docs/domain-model.md).
/// </summary>
/// <remarks>
/// The rule is Catalog's. Funnel keeps it until phase 2, when Catalog takes over manual entry; then
/// it moves there with its tests. It depends on nothing in Funnel so it moves unchanged, and the
/// postings registered in either phase get the same ids.
/// </remarks>
public sealed class NormalizedLink
{
    private const int PostingIdLength = 16;
    private const int HttpsPort = 443;
    private const string UtmPrefix = "utm_";

    // Only known tracking parameters: removing one that tells postings apart would merge two of
    // them under one id and lose one silently, while keeping a tracking parameter only leaves one
    // posting under two ids, which Catalog finds as a Duplicate Candidate.
    private static readonly HashSet<string> TrackingParameters =
        new(["gclid", "fbclid", "mc_cid", "mc_eid", "trk", "refId", "trackingId"], StringComparer.Ordinal);

    private NormalizedLink(string value)
    {
        Value = value;
        PostingId = IdOf(value);
    }

    /// <summary>
    /// The normalized link: https, in the percent-encoded form a parsed <see cref="Uri"/> writes
    /// (<see cref="Uri.AbsoluteUri"/>), with the host in its ASCII form. It is ASCII throughout.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// The Job Posting's id: the first 16 hexadecimal characters, in lowercase, of the SHA-1 of
    /// <see cref="Value"/> encoded as UTF-8.
    /// </summary>
    public string PostingId { get; }

    /// <summary>
    /// Normalizes <paramref name="link"/>: it becomes https, its scheme and host lowercase, and it
    /// loses its default port, its fragment and its tracking parameters; the other query
    /// parameters are sorted by name. The path keeps its case.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="link"/> is not an absolute http or https link.</exception>
    public static NormalizedLink Of(Uri link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return TryOf(link, out var normalized)
            ? normalized
            : throw new ArgumentException("A posting's link is an absolute http or https link.", nameof(link));
    }

    /// <summary>
    /// Normalizes <paramref name="link"/> as <see cref="Of"/> does, or returns false when it is not
    /// an absolute http or https link, the only links a Job Posting has.
    /// </summary>
    public static bool TryOf(Uri? link, [NotNullWhen(true)] out NormalizedLink? normalized)
    {
        normalized = null;
        if (link is not { IsAbsoluteUri: true } || (link.Scheme != Uri.UriSchemeHttp && link.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        // Uri has already lowercased the scheme and host, resolved dot segments and percent-encoded
        // the path and query.
        var value = new StringBuilder(Uri.UriSchemeHttps).Append(Uri.SchemeDelimiter);
        if (link.UserInfo.Length > 0)
        {
            value.Append(link.UserInfo).Append('@');
        }

        // A host name in Punycode, so one written in Unicode gives the same link; an IPv6 address
        // keeps its brackets.
        value.Append(link.HostNameType == UriHostNameType.Dns ? link.IdnHost : link.Host);

        // An http link's default port is 80, and 443 is the default of the https it becomes.
        if (!link.IsDefaultPort && link.Port != HttpsPort)
        {
            value.Append(':').Append(link.Port);
        }

        value.Append(link.AbsolutePath);

        // Without the one '?' that starts the query, which is empty or starts with it. Sorted by name
        // with a stable sort, so parameters with the same name keep their order.
        var parameters = (link.Query.Length > 0 ? link.Query[1..] : "")
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(parameter => !IsTracking(NameOf(parameter)))
            .OrderBy(NameOf, StringComparer.Ordinal)
            .ToList();
        if (parameters.Count > 0)
        {
            value.Append('?').AppendJoin('&', parameters);
        }

        normalized = new NormalizedLink(value.ToString());
        return true;
    }

    private static string NameOf(string parameter) => parameter.Split('=', 2)[0];

    private static bool IsTracking(string name) =>
        name.StartsWith(UtmPrefix, StringComparison.Ordinal) || TrackingParameters.Contains(name);

    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "An identifier, not a security control: the domain model fixes SHA-1 and keeps 64 bits of it, so a stronger hash would add no collision resistance.")]
    [SuppressMessage(
        "Security",
        "S4790:Using weak hashing algorithms is security-sensitive",
        Justification = "An identifier, not a security control: the domain model fixes SHA-1 and keeps 64 bits of it, so a stronger hash would add no collision resistance.")]
    private static string IdOf(string value) =>
        Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(value)))[..PostingIdLength];
}
