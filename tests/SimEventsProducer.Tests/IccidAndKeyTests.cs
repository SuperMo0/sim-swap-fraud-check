using SimEventsProducer.Api;
using SimEventsProducer.Network;

namespace SimEventsProducer.Tests;

public sealed class IccidAndKeyTests
{
    [Theory]
    [InlineData("89999000000000000007", true)] // 20 digits, Luhn-valid
    [InlineData("89999000102198304827", true)] // 20 digits
    [InlineData("8999900010219830481", true)] // 19 digits
    [InlineData("8999900010219830482", false)] // wrong check digit
    [InlineData("1999900010219830481", false)] // not a telecom ICCID
    [InlineData("899990001021983", false)] // too short
    [InlineData("89999000102198304a1", false)]
    public void Iccid_validation_checks_prefix_length_and_Luhn_digit(string value, bool valid) =>
        Assert.Equal(valid, Iccid.IsValid(value));

    [Fact]
    public void New_ICCIDs_are_valid_and_use_the_unassigned_999_country_code()
    {
        for (var i = 0; i < 100; i++)
        {
            var iccid = Iccid.New();
            Assert.True(Iccid.IsValid(iccid), iccid);
            Assert.StartsWith("89999", iccid, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("\"8e03978e-40d5-43e8-bc93-6894a57f9324\"", "8e03978e-40d5-43e8-bc93-6894a57f9324")] // the draft's String form
    [InlineData("8e03978e-40d5-43e8-bc93-6894a57f9324", "8e03978e-40d5-43e8-bc93-6894a57f9324")] // a bare token, as many clients send
    [InlineData("", null)]
    [InlineData("\"\"", null)]
    [InlineData("has space", null)]
    [InlineData("\"quote\"inside\"", null)]
    public void Idempotency_key_header_is_parsed_as_a_structured_field_string(string header, string? expected) =>
        Assert.Equal(expected, IdempotencyKey.Parse(header));

    [Fact]
    public void Idempotency_keys_longer_than_255_characters_are_refused() =>
        Assert.Null(IdempotencyKey.Parse(new string('a', 256)));
}
