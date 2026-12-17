using System.Text;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class ByteStringInternerTests
{
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void EmptyStringIsAlwaysIdZero()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        Assert.Equal(0, it.Intern(ReadOnlySpan<byte>.Empty));
        Assert.Equal(string.Empty, it.GetString(0));
    }

    [Fact]
    public void SameBytesReturnSameId()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        Assert.Equal(it.Intern(B("CcmExec")), it.Intern(B("CcmExec")));
    }

    [Fact]
    public void DifferentBytesReturnDifferentIds()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        Assert.NotEqual(it.Intern(B("CcmExec")), it.Intern(B("PolicyAgent")));
    }

    [Fact]
    public void GetStringRoundTrips()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var id = it.Intern(B("execreqmgr.cpp:1234"));
        Assert.Equal("execreqmgr.cpp:1234", it.GetString(id));
    }

    [Fact]
    public void PrefixesAreNotConfused()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var a = it.Intern(B("Ccm"));
        var b = it.Intern(B("CcmExec"));
        Assert.NotEqual(a, b);
        Assert.Equal("Ccm",     it.GetString(a));
        Assert.Equal("CcmExec", it.GetString(b));
    }

    [Fact]
    public void GrowsBeyondInitialCapacity()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var ids = new int[5000];
        for (int i = 0; i < 5000; i++) ids[i] = it.Intern(B($"component-{i}"));
        for (int i = 0; i < 5000; i++) Assert.Equal($"component-{i}", it.GetString(ids[i]));
        Assert.Equal(5001, it.Count);   // + Leerstring
    }

    [Fact]
    public void HandlesHashCollisionsCorrectly()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var ids = new Dictionary<string, int>();
        for (int i = 0; i < 2000; i++)
        {
            var s = $"t{i}";
            ids[s] = it.Intern(B(s));
        }
        foreach (var (s, id) in ids) Assert.Equal(s, it.GetString(id));
        Assert.Equal(ids.Count, ids.Values.Distinct().Count());
    }

    [Fact]
    public void ReInterningAfterGrowthStillDeduplicates()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var first = it.Intern(B("CcmExec"));
        for (int i = 0; i < 5000; i++) it.Intern(B($"filler-{i}"));
        Assert.Equal(first, it.Intern(B("CcmExec")));
    }

    [Fact]
    public void DecodesNonAsciiWithTheGivenEncoding()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var id = it.Intern(B("Größe"));
        Assert.Equal("Größe", it.GetString(id));
    }

    [Fact]
    public void GetStringRejectsUnknownId()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        Assert.Throws<ArgumentOutOfRangeException>(() => it.GetString(99));
    }

    [Fact]
    public void FindIdsContaining_MatchesCaseInsensitively()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        var ccm  = it.Intern(B("CcmExec"));
        var poli = it.Intern(B("PolicyAgent"));
        it.Intern(B("UpdatesDeployment"));

        var hits = it.FindIdsContaining("cCm", StringComparison.OrdinalIgnoreCase);
        Assert.Contains(ccm, hits);
        Assert.DoesNotContain(poli, hits);
    }

    [Fact]
    public void FindIdsContaining_ReturnsEmptyWhenNothingMatches()
    {
        var it = new ByteStringInterner(Encoding.UTF8);
        it.Intern(B("CcmExec"));
        Assert.Empty(it.FindIdsContaining("zzz", StringComparison.OrdinalIgnoreCase));
    }
}
