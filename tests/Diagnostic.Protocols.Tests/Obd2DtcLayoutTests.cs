using Contracts;

namespace Diagnostic.Protocols.Tests;

/// <summary>TEST DATA: services 03 and 07 accept only a count byte followed by exactly that many codes.</summary>
public class Obd2DtcLayoutTests
{
    [Theory]
    [InlineData(0x03, "4300", "")]
    [InlineData(0x03, "43010133", "P0133")]
    [InlineData(0x03, "430201330700", "P0133,P0700")]
    [InlineData(0x07, "4700", "")]
    [InlineData(0x07, "47010420", "P0420")]
    [InlineData(0x07, "47020420C100", "P0420,U0100")]
    public void A_complete_answer_is_parsed(int service, string response, string expected)
    {
        var result = Obd2Parser.ParseDtcs(Convert.FromHexString(response), (byte)service);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.NotNull(result.Value);
        Assert.Equal(expected, string.Join(',', result.Value));
    }

    [Theory]
    [InlineData(0x03, "43")]
    [InlineData(0x03, "4301")]
    [InlineData(0x03, "430101")] // was read as P0101
    [InlineData(0x03, "43020133")]
    [InlineData(0x03, "4302013307")]
    [InlineData(0x07, "47")]
    [InlineData(0x07, "4701")]
    [InlineData(0x07, "470104")]
    [InlineData(0x07, "47020420")]
    public void A_truncated_answer_is_invalid_and_gives_no_code(int service, string response)
    {
        var result = Obd2Parser.ParseDtcs(Convert.FromHexString(response), (byte)service);

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(0x03, "")]
    [InlineData(0x03, "4300 0133")] // codes although the count is zero
    [InlineData(0x03, "43010133 0700")] // more codes than counted
    [InlineData(0x03, "43010000")] // counted code is padding
    [InlineData(0x03, "43 0133 0000")] // pairs without a count byte
    [InlineData(0x03, "47010133")] // answer to the other service
    [InlineData(0x07, "43010133")]
    [InlineData(0x07, "47FF0133")]
    [InlineData(0x07, "7F07")]
    public void An_invalid_answer_gives_no_code(int service, string response)
    {
        var bytes = Convert.FromHexString(response.Replace(" ", string.Empty));

        var result = Obd2Parser.ParseDtcs(bytes, (byte)service);

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Value);
    }
}
