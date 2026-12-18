using System.Security.Claims;
using SimSwapApi.Security;

namespace SimSwapApi.Tests;

public sealed class SubjectTests
{
    private static ClaimsPrincipal TwoLegged() => new(new ClaimsIdentity([new Claim("azp", "bank-a")], "test"));

    private static ClaimsPrincipal ThreeLegged(string phoneNumber) =>
        new(new ClaimsIdentity([new Claim("azp", "bank-a"), new Claim("phone_number", phoneNumber)], "test"));

    [Fact]
    public void A_two_legged_token_takes_the_number_from_the_body() =>
        Assert.Equal(("+99999990001", null), Subject.Resolve(TwoLegged(), "+99999990001"));

    [Fact]
    public void A_two_legged_token_without_a_number_is_MISSING_IDENTIFIER() =>
        Assert.Equal((422, "MISSING_IDENTIFIER"), Subject.Resolve(TwoLegged(), null).Error is { } e ? (e.Status, e.Code) : default);

    [Fact]
    public void A_three_legged_token_names_the_number() =>
        Assert.Equal(("+99999990001", null), Subject.Resolve(ThreeLegged("+99999990001"), null));

    [Fact]
    public void A_three_legged_token_with_a_number_in_the_body_is_UNNECESSARY_IDENTIFIER() =>
        Assert.Equal("UNNECESSARY_IDENTIFIER", Subject.Resolve(ThreeLegged("+99999990001"), "+99999990001").Error?.Code);
}
