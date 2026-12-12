// Run 3 R2a (QA, red first). Guarded until the round's types exist; the builder removes the guard.
// Expected contract type (namespace Wrenchwell.Modules.Work.Contracts; pure, RandomNumberGenerator only):
//   static class RequestReferenceCodes
//   {
//       const string Alphabet;                         // upper-case letters and digits without 0 O 1 I L U
//       string Generate();                             // 8 random characters of Alphabet, no separator (stored form)
//       string Display(string code);                   // "K7QF92XT" -> "K7QF-92XT"
//       bool TryParse(string? input, out string code); // accepts "k7qf-92xt", " K7QF92XT ": trims, upper-cases, drops one '-'; refuses others
//   }
// FINDING for Gate 3 (not decided by this test): spec 4.1 says "32-character alphabet without 0 O 1 I L U ... 40 bits", but
// A-Z plus 0-9 without those six is 30 characters (8 characters = 39.3 bits). The test asserts the exclusions and length 8
// (contract F27), not the alphabet size. WRQ-02 says 10 characters; the spec and contract say 8 (spec wins).
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R2a reference code (spec 4.1, contract F27): alphabet, length, format, randomness, parsing.</summary>
public sealed class ReferenceCodeTests
{
    [Fact] // F27: the alphabet is upper-case letters and digits only, distinct, and never holds 0 O 1 I L U
    public void F27_GivenAlphabet_WhenRead_ThenUnambiguousCharactersOnly()
    {
        var a = RequestReferenceCodes.Alphabet;
        Assert.Matches("^[A-Z2-9]+$", a);
        Assert.Equal(a.Length, a.Distinct().Count());
        foreach (var c in "0O1ILU") Assert.DoesNotContain(c, a);
        Assert.True(a.Length >= 30, $"alphabet of {a.Length}");
    }

    [Fact] // F27: 5000 generated codes are 8 characters of the alphabet, all distinct (random, never sequential)
    public void F27_GivenManyCodes_WhenGenerated_ThenLengthAlphabetAndDistinct()
    {
        var codes = Enumerable.Range(0, 5000).Select(_ => RequestReferenceCodes.Generate()).ToList();
        Assert.All(codes, c =>
        {
            Assert.Equal(8, c.Length);
            Assert.All(c, ch => Assert.Contains(ch, RequestReferenceCodes.Alphabet));
        });
        Assert.Equal(codes.Count, codes.Distinct().Count());
        // not sequential: consecutive codes do not share a 7-character prefix more than by chance
        var shared = codes.Zip(codes.Skip(1)).Count(p => p.First[..7] == p.Second[..7]);
        Assert.True(shared < 3, $"{shared} consecutive codes share a 7-character prefix");
        // every alphabet character turns up in the first position (uniform enough, not a counter)
        Assert.Equal(RequestReferenceCodes.Alphabet.Length, codes.Select(c => c[0]).Distinct().Count());
    }

    [Fact] // spec 4.1: shown as XXXX-XXXX
    public void F27_GivenCode_WhenDisplayed_ThenXXXXDashXXXX()
    {
        var code = RequestReferenceCodes.Generate();
        var shown = RequestReferenceCodes.Display(code);
        Assert.Matches(new Regex("^[A-Z2-9]{4}-[A-Z2-9]{4}$"), shown);
        Assert.Equal(code, shown.Replace("-", string.Empty, StringComparison.Ordinal));
    }

    [Theory] // F29 input: the status page accepts the code as typed or from the link (case, one dash, surrounding spaces)
    [InlineData("K7QF-92XT", "K7QF92XT")]
    [InlineData("k7qf-92xt", "K7QF92XT")]
    [InlineData(" K7QF92XT ", "K7QF92XT")]
    public void F27_GivenTypedCode_WhenParsed_ThenNormalised(string input, string expected)
    {
        Assert.True(RequestReferenceCodes.TryParse(input, out var code));
        Assert.Equal(expected, code);
    }

    [Theory] // boundary: wrong length, excluded characters, other symbols, empty or null are refused (never thrown)
    [InlineData("K7QF-92X")]
    [InlineData("K7QF-92XTA")]
    [InlineData("K7QF-92X0")]
    [InlineData("K7QF-92XO")]
    [InlineData("K7QF-92XI")]
    [InlineData("K7QF-92XL")]
    [InlineData("K7QF-92XU")]
    [InlineData("K7QF_92XT")]
    [InlineData("K7Q--F92XT")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void F27_GivenBadInput_WhenParsed_ThenRefused(string? input)
    {
        Assert.False(RequestReferenceCodes.TryParse(input, out _));
    }
}
