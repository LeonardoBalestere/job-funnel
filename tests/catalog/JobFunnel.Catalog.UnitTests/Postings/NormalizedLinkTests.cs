using JobFunnel.Catalog.Domain.Postings;

namespace JobFunnel.Catalog.UnitTests.Postings;

/// <summary>
/// A Job Posting's id is derived from its normalized link (Link normalization in
/// docs/domain-model.md). The expected ids were computed outside .NET, with <c>sha1sum</c>.
/// </summary>
public class NormalizedLinkTests
{
    // The table of examples in docs/domain-model.md.
    private static readonly (string Link, string Normalized, string PostingId)[] Documented =
    [
        ("https://jobs.example/fictitious/backend-engineer", "https://jobs.example/fictitious/backend-engineer", "5c3393ea0baea3b0"),
        ("http://Jobs.Example:80/fictitious/backend-engineer#apply", "https://jobs.example/fictitious/backend-engineer", "5c3393ea0baea3b0"),
        ("https://jobs.example/fictitious/backend-engineer?utm_source=newsletter&utm_medium=email&gclid=EAIaIQ", "https://jobs.example/fictitious/backend-engineer", "5c3393ea0baea3b0"),
        ("https://jobs.example/Fictitious/Backend-Engineer", "https://jobs.example/Fictitious/Backend-Engineer", "1f5526a22d5cd350"),
        ("https://jobs.example/jobs/view?trk=public_jobs&currentJobId=4012&refId=a1b2&trackingId=c3d4", "https://jobs.example/jobs/view?currentJobId=4012", "d8d25da61f3caa4e"),
        ("https://jobs.example/apply?team=platform&id=4012&fbclid=IwAR0&mc_cid=5f&mc_eid=9b", "https://jobs.example/apply?id=4012&team=platform", "183742d60dcf0eb2"),
        ("https://jobs.example/apply?id=4013&team=platform", "https://jobs.example/apply?id=4013&team=platform", "9e403fadfc606cf0"),
        ("https://jobs.example/apply?id=4012&team=platform&ref=newsletter", "https://jobs.example/apply?id=4012&ref=newsletter&team=platform", "2dd8f2abcd0e1a47"),
        ("https://jobs.example:8443/fictitious/backend-engineer", "https://jobs.example:8443/fictitious/backend-engineer", "781db275bfe7592f"),
        ("https://jobs.example", "https://jobs.example/", "50cb0eebe3911031"),
        ("https://jobs.example/vagas/desenvolvedor sênior", "https://jobs.example/vagas/desenvolvedor%20s%C3%AAnior", "9fbdab883bccaa06"),
        ("https://Empregos.Ação.example/vagas/backend", "https://empregos.xn--ao-siap.example/vagas/backend", "ce4f9cdd87d42950"),
    ];

    // Cases the documented table leaves out.
    private static readonly (string Link, string Normalized)[] Undocumented =
    [
        // Port 443 is the default of https, which an http link becomes; 80 is not.
        ("http://jobs.example:443/a", "https://jobs.example/a"),
        ("https://jobs.example:80/a", "https://jobs.example:80/a"),
        ("http://jobs.example:8080/a", "https://jobs.example:8080/a"),
        // Parameters with the same name keep their order; empty ones carry nothing.
        ("https://jobs.example/a?b=1&a=2&a=1", "https://jobs.example/a?a=2&a=1&b=1"),
        ("https://jobs.example/a?&a=1&&", "https://jobs.example/a?a=1"),
        ("https://jobs.example/a?", "https://jobs.example/a"),
        ("https://jobs.example/a?utm_source=newsletter", "https://jobs.example/a"),
        ("https://jobs.example/a?flag&x=", "https://jobs.example/a?flag&x="),
        ("https://jobs.example/a??b=1&a=2", "https://jobs.example/a??b=1&a=2"),
        // Only the exact names on the list are tracking parameters, case included.
        ("https://jobs.example/a?utm=w&trkid=z&UTM_SOURCE=x&Gclid=y", "https://jobs.example/a?Gclid=y&UTM_SOURCE=x&trkid=z&utm=w"),
        // A host already in Punycode stays as it is; addresses keep their own form.
        ("https://empregos.xn--ao-siap.example/vagas/backend", "https://empregos.xn--ao-siap.example/vagas/backend"),
        ("https://[2001:DB8::1]:8080/a", "https://[2001:db8::1]:8080/a"),
        ("https://192.0.2.1/a", "https://192.0.2.1/a"),
        // What parsing a link already does: dot segments, backslashes, percent-encoding.
        ("https://jobs.example/a/./b/../c", "https://jobs.example/a/c"),
        ("https://jobs.example/a\\b", "https://jobs.example/a/b"),
        ("https://jobs.example/%41%7e/caf%c3%a9", "https://jobs.example/A~/caf%C3%A9"),
        ("https://jobs.example/a?q=a b&x=%2f", "https://jobs.example/a?q=a%20b&x=%2f"),
    ];

    public static TheoryData<string, string, string> DocumentedExamples => new(Documented);

    public static TheoryData<string, string> UndocumentedExamples => new(Undocumented);

    public static TheoryData<string> NormalizedLinks =>
        new(Documented.Select(example => example.Normalized).Concat(Undocumented.Select(example => example.Normalized)).Distinct());

    [Theory]
    [MemberData(nameof(DocumentedExamples))]
    public void A_link_normalizes_and_derives_its_posting_id_as_the_domain_model_documents(string link, string normalized, string postingId)
    {
        var result = NormalizedLink.Of(new Uri(link));

        result.Value.ShouldBe(normalized);
        result.PostingId.ShouldBe(postingId);
    }

    [Theory]
    [MemberData(nameof(UndocumentedExamples))]
    public void A_link_normalizes_by_the_same_rules_in_cases_the_documented_table_leaves_out(string link, string normalized)
    {
        NormalizedLink.Of(new Uri(link)).Value.ShouldBe(normalized);
    }

    [Theory]
    [MemberData(nameof(NormalizedLinks))]
    public void Normalizing_a_normalized_link_changes_nothing(string normalized)
    {
        NormalizedLink.Of(new Uri(normalized)).Value.ShouldBe(normalized);
    }

    // A Posting Snapshot holds the normalized link as a Uri, which must write it back unchanged.
    [Theory]
    [MemberData(nameof(NormalizedLinks))]
    public void A_normalized_link_is_the_form_a_parsed_link_writes(string normalized)
    {
        new Uri(normalized).AbsoluteUri.ShouldBe(normalized);
    }

    [Theory]
    [InlineData("/fictitious/backend-engineer", UriKind.Relative)]
    [InlineData("ftp://jobs.example/fictitious/backend-engineer", UriKind.Absolute)]
    [InlineData("mailto:jobs@jobs.example", UriKind.Absolute)]
    public void Only_an_absolute_http_or_https_link_is_a_posting_link(string link, UriKind kind)
    {
        NormalizedLink.TryOf(new Uri(link, kind), out var normalized).ShouldBeFalse();
        normalized.ShouldBeNull();
        Should.Throw<ArgumentException>(() => NormalizedLink.Of(new Uri(link, kind)));
    }
}
