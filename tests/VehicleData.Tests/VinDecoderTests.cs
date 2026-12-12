using VehicleData;

namespace VehicleData.Tests;

public sealed class VinDecoderTests
{
    [Fact]
    public void Valid_vin_is_normalized_and_decoded()
    {
        // Widely published check-digit example VIN.
        var info = VinDecoder.Decode(" 1m8gdm9axkp042788 ", 2027);

        Assert.NotNull(info);
        Assert.Equal("1M8GDM9AXKP042788", info.Vin);
        Assert.Equal("1M8", info.Wmi);
        Assert.Equal(new[] { 2019, 1989 }, info.ModelYearCandidates);
        Assert.True(info.CheckDigitMatches);
    }

    [Fact]
    public void Wrong_check_digit_is_reported_but_not_rejected()
    {
        var info = VinDecoder.Decode("1M8GDM9A1KP042788", 2027);

        Assert.NotNull(info);
        Assert.False(info.CheckDigitMatches);
    }

    [Fact]
    public void Unused_year_code_gives_no_year()
    {
        var info = VinDecoder.Decode("11111111101111111", 2027);

        Assert.NotNull(info);
        Assert.Empty(info.ModelYearCandidates);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1M8GDM9AXKP04278")]
    [InlineData("1M8GDM9AXKP0427888")]
    [InlineData("1M8GDM9AXKP04278I")]
    [InlineData("1M8GDM9AXKP04278-")]
    public void Malformed_input_returns_null(string? vin) => Assert.Null(VinDecoder.Decode(vin));
}
