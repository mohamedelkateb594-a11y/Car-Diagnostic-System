using System.Text;
using Contracts;

namespace Diagnostic.Protocols.Tests;

/// <summary>TEST DATA ONLY: invented values.</summary>
public class EcuIdentificationTests
{
    [Fact]
    public void Identification_requests_use_read_services()
    {
        ushort[] identifiers =
        [
            UdsIdentificationDid.SparePartNumber,
            UdsIdentificationDid.SoftwareVersionNumber,
            UdsIdentificationDid.SystemSupplierIdentifier,
            UdsIdentificationDid.HardwareNumber,
        ];

        Assert.Equal(
            "22F187,22F189,22F18A,22F191",
            string.Join(',', identifiers.Select(i => Convert.ToHexString(UdsRequest.ReadDataByIdentifier(i)))));
        Assert.Equal("090A", Convert.ToHexString(Obd2EcuInfo.Request(Obd2EcuInfo.EcuNamePid)));
    }

    [Fact]
    public void Support_bitmap_lists_information_types()
    {
        var result = Obd2EcuInfo.ParseSupportedTypes([0x49, 0x00, 0x50, 0x40, 0x00, 0x00]);

        Assert.NotNull(result.Value);
        Assert.Equal("02,04,0A", string.Join(',', result.Value.Order().Select(t => t.ToString("X2"))));
    }

    [Theory]
    [InlineData("4900504000")]
    [InlineData("490250400000")]
    [InlineData("410050400000")]
    public void Malformed_support_response_is_invalid(string hex)
    {
        var result = Obd2EcuInfo.ParseSupportedTypes(Convert.FromHexString(hex));

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Calibration_ids_are_split_into_items(bool withCount)
    {
        var items = Encoding.ASCII.GetBytes("TEST-CAL-A".PadRight(16, '\0') + "TEST-CAL-B".PadRight(16, '\0'));
        byte[] response = withCount ? [0x49, 0x04, 0x02, .. items] : [0x49, 0x04, .. items];

        var result = Obd2EcuInfo.ParseCalibrationIds(response);

        Assert.NotNull(result.Value);
        Assert.Equal("TEST-CAL-A|TEST-CAL-B", string.Join('|', result.Value.Select(i => EcuInfoText.Decode(i))));
    }

    [Fact]
    public void Ecu_name_is_a_twenty_byte_item()
    {
        var item = Encoding.ASCII.GetBytes("TEST-ECU".PadRight(20, '\0'));

        var result = Obd2EcuInfo.ParseEcuName([0x49, 0x0A, 0x01, .. item]);

        Assert.NotNull(result.Value);
        Assert.Equal("TEST-ECU", EcuInfoText.Decode(Assert.Single(result.Value)));
    }

    [Fact]
    public void Wrong_lengths_counts_and_types_are_invalid()
    {
        var item = new byte[16];
        byte[][] responses =
        [
            [0x49, 0x04],
            [0x49, 0x04, .. item[1..]],
            [0x49, 0x04, 0x02, .. item],
            [0x49, 0x0A, .. item],
        ];

        Assert.All(
            responses,
            r => Assert.Equal(OperationStatus.InvalidResponse, Obd2EcuInfo.ParseCalibrationIds(r).Status));
    }

    [Fact]
    public void A_rejected_information_type_is_unsupported()
    {
        var result = Obd2EcuInfo.ParseEcuName([0x7F, 0x09, 0x12]);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("7F 09 12", result.Message);
    }

    [Theory]
    [InlineData("4142430000", "ABC")]
    [InlineData("0000414243", "ABC")]
    [InlineData("2041422020", "AB")]
    [InlineData("0000", "")]
    [InlineData("410042", null)]
    [InlineData("41FF", null)]
    [InlineData("0102", null)]
    public void Only_printable_ascii_is_decoded(string hex, string? expected) =>
        Assert.Equal(expected, EcuInfoText.Decode(Convert.FromHexString(hex)));
}
