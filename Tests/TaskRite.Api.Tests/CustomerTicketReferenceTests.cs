using TaskRite.Api.Application.CustomerTicketing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CustomerTicketReferenceTests
{
    [Fact]
    public void NewCode_IsEightCrockfordCharactersAndNotSequential()
    {
        var codes = Enumerable.Range(0, 500).Select(_ => CustomerTicketReference.NewCode()).ToList();
        Assert.All(codes, code =>
        {
            Assert.Equal(CustomerTicketReference.CodeLength, code.Length);
            Assert.All(code, character => Assert.Contains(character, CustomerTicketReference.Alphabet));
        });
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Theory]
    [InlineData("ct", "CT")]
    [InlineData(" acme ", "ACME")]
    [InlineData("SUPPORT26", "SUPPORT26")]
    [InlineData("A", null)]
    [InlineData("TOO-LONG", null)]
    [InlineData("ÇAĞRI", null)]
    [InlineData("ABCDEFGHIJK", null)]
    public void NormalizePrefix_AllowsOnlyTwoToTenAsciiAlphanumerics(string input, string? expected)
    {
        Assert.Equal(expected, CustomerTicketReference.NormalizePrefix(input));
    }

    [Fact]
    public void Format_GroupsTheCodeAndFallsBackToTheDefaultPrefix()
    {
        Assert.Equal("ACME-7KQ2-M9XD", CustomerTicketReference.Format("acme", "7KQ2M9XD"));
        Assert.Equal("CT-7KQ2-M9XD", CustomerTicketReference.Format("x!", "7KQ2M9XD"));
    }

    [Theory]
    [InlineData("CT-7KQ2-M9XD", "7KQ2M9XD")]
    [InlineData("acme 7kq2 m9xd", "7KQ2M9XD")]
    [InlineData("7KQ2-M9XO", "7KQ2M9X0")]
    [InlineData("1042", null)]
    [InlineData("", null)]
    public void TryExtractCode_AcceptsAnyPrefixAndCrockfordLookalikes(string input, string? expected)
    {
        Assert.Equal(expected, CustomerTicketReference.TryExtractCode(input));
    }
}
