// (c) 2026 Francesco Del Re <francesco.delre.87@gmail.com>
// This code is licensed under MIT license (see LICENSE for details)
using System.Runtime.ExceptionServices;
using AwesomeAssertions;
using Pdnd.Metadata.Extraction;
using Pdnd.Metadata.Models;
using Pdnd.Metadata.Options;
using Pdnd.Metadata.RequestContext;
using Pdnd.Metadata.Tests.TestHelpers;

namespace Pdnd.Metadata.Tests.Robustness;

/// <summary>
/// An escape such as <c>\ud800</c> is valid JSON (RFC 8259 §8.2) but has no .NET string value.
/// It costs the claim that carries it, never the claims read after it.
/// </summary>
public sealed class UnpairedSurrogateTests
{
    private static PdndCallerMetadata Extract(string headerName, string prefix, string payload)
        => new DefaultPdndMetadataExtractor().Extract(new PdndRequestContext
        {
            Method = "GET",
            Headers = new[]
            {
                new PdndRequestHeader(headerName, new[]
                {
                    prefix + Base64UrlTestHelper.Jwt("""{"alg":"RS256"}""", payload, "sig")
                })
            }
        }, new PdndMetadataOptions());

    [Theory]
    [InlineData(""" "sub":"\ud800" """, PdndMetadataKeys.PdndVoucherSub)]
    [InlineData(""" "aud":"\udc00" """, PdndMetadataKeys.PdndVoucherAud)]
    [InlineData(""" "aud":["\ud800"] """, PdndMetadataKeys.PdndVoucherAud)]
    [InlineData(""" "\ud800":"x" """, PdndMetadataKeys.PdndVoucherSub)]
    public void AnUnreadableClaim_IsTheOnlyOneLost(string claim, string lostKey)
    {
        var md = Extract("Authorization", "Bearer ",
            $$"""{"iss":"interop",{{claim}},"purposeId":"p-1","consumerId":"c-1"}""");

        md.GetFirstValue(lostKey).Should().BeNull();
        md.GetFirstValue(PdndMetadataKeys.PdndVoucherIss).Should().Be("interop");
        md.GetFirstValue(PdndMetadataKeys.PdndVoucherPurposeId).Should().Be("p-1");
        md.GetFirstValue(PdndMetadataKeys.PdndVoucherConsumerId).Should().Be("c-1");
    }

    [Fact]
    public void AnUnreadableAudienceEntry_LeavesTheOtherEntries()
    {
        var md = Extract("Authorization", "Bearer ", """{"aud":["a","\ud800","b"]}""");

        md.GetFirstValue(PdndMetadataKeys.PdndVoucherAud).Should().Be("a, b");
    }

    [Fact]
    public void AnUnreadableSignedHeader_LeavesTheOtherSignedHeaders()
    {
        var md = Extract("Agid-JWT-Signature", string.Empty,
            """{"signed_headers":[{"\ud800":"x"},{"content-type":"\ud800"},"\ud800",{"digest":"SHA-256=abc="}]}""");

        md.GetFirstValue("pdnd.signature.signed_headers").Should().Be("content-type, digest");
        md.GetFirstValue("pdnd.signature.signed_header.content-type").Should().BeNull();
        md.GetFirstValue("pdnd.signature.signed_header.digest").Should().Be("SHA-256=abc=");
    }

    [Fact]
    public void APairedSurrogate_IsKept()
    {
        var md = Extract("Authorization", "Bearer ", """{"sub":"\ud83d\ude00 \\ud800","iss":"\ud800\ud83d\ude00"}""");

        md.GetFirstValue(PdndMetadataKeys.PdndVoucherSub).Should().Be("\ud83d\ude00 \\ud800");
        md.GetFirstValue(PdndMetadataKeys.PdndVoucherIss).Should().BeNull();
    }

    [Theory]
    [InlineData("""{"iss":"interop","sub":"\ud800\q"}""")]
    [InlineData("""{"iss":"interop","sub":"\ud800\u12"}""")]
    [InlineData("{\"iss\":\"interop\",\"sub\":\"\\ud800\\u12\0\0\"}")]
    [InlineData("{\"iss\":\"interop\",\"sub\":\"\\ud800\n\"}")]
    [InlineData("""{"iss":"interop","sub":"\ud800""")]
    public void AMalformedToken_IsStillRejected(string payload)
    {
        var md = Extract("Authorization", "Bearer ", payload);

        md.GetFirstValue(PdndMetadataKeys.PdndVoucherIss).Should().BeNull();
    }

    [Theory]
    [InlineData("Authorization", "Bearer ", "{", "\"\\ud800\":0,", "\"purposeId\":\"p-1\"}")]
    [InlineData("Authorization", "Bearer ", "{\"aud\":[", "\"\\ud800\",", "\"a\"],\"purposeId\":\"p-1\"}")]
    [InlineData("Agid-JWT-Signature", "", "{\"signed_headers\":[", "\"\\ud800\",", "\"digest\"]}")]
    public void ATokenFullOfUnreadableStrings_ThrowsNoExceptions(
        string headerName, string prefix, string open, string repeated, string close)
    {
        // About 12 KB of JSON, which is a 16 KB token.
        var payload = open + string.Concat(Enumerable.Repeat(repeated, 12_000 / repeated.Length)) + close;
        var thread = Environment.CurrentManagedThreadId;
        var exceptions = 0;

        // Raised on the throwing thread, so tests running in parallel are not counted.
        void Count(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread)
                exceptions++;
        }

        PdndCallerMetadata md;
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            md = Extract(headerName, prefix, payload);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        exceptions.Should().Be(0);
        (md.GetFirstValue(PdndMetadataKeys.PdndVoucherPurposeId)
            ?? md.GetFirstValue("pdnd.signature.signed_headers")).Should().BeOneOf("p-1", "digest");
    }
}
