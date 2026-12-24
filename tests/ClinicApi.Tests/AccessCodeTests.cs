using ClinicApi.Scheduling;

namespace ClinicApi.Tests;

public class AccessCodeTests
{
    [Fact]
    public void Generates_8_character_codes_without_ambiguous_symbols()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => AccessCode.Generate()).ToList();
        Assert.All(codes, c => Assert.Equal(8, c.Length));
        Assert.All(codes, c => Assert.DoesNotContain(c, ch => "0O1IL".Contains(ch)));
        Assert.True(codes.Distinct().Count() > 195);
    }

    [Fact]
    public void Matches_ignoring_case_and_whitespace()
    {
        var hash = AccessCode.Hash("ABCD2345");
        Assert.True(AccessCode.Matches(" abcd2345 ", hash));
        Assert.False(AccessCode.Matches("ABCD2346", hash));
        Assert.False(AccessCode.Matches(null, hash));
    }
}
