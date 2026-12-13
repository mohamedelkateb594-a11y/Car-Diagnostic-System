using System.Text;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>Builds small definition files from invented rows (never real vehicles) for loader and search tests.</summary>
internal static class TestDefinitions
{
    public const string CoolantPid =
        "{\"service\":1,\"pid\":5,\"name\":\"Coolant\",\"num_bytes\":1,\"formula\":\"A-40\",\"unit\":\"C\",\"min_value\":-40,\"max_value\":215,\"source\":\"test-sample\"}";

    public const string BodyEcu =
        "{\"name\":\"Body ECU\",\"protocol\":\"UDS\",\"tx_id\":\"7A0\",\"rx_id\":\"7A8\",\"source\":\"test-sample\","
        + "\"dids\":[{\"did\":61840,\"name\":\"VIN\",\"data_type\":\"ascii\",\"length\":17,\"source\":\"test-sample\"}],"
        + "\"supported_services\":[{\"protocol_family\":\"UDS\",\"service_id\":34,\"name\":\"Read data by identifier\",\"risk_level\":\"read\",\"source\":\"test-sample\"}]}";

    /// <summary>Generic ECU e:1, then the variant ECUs (e:2...), variant v:1 = TestMake Alpha 2016-2020 T15.</summary>
    public static string Json(string pids, string variantEcus) =>
        "{\"meta\":{\"format_version\":1,\"data_version\":3},"
        + "\"sources\":[{\"key\":\"test-sample\",\"name\":\"Invented test data\",\"license\":\"none (test only)\",\"retrieved_at\":\"2026-12-12\",\"verification\":\"sample_unverified\",\"notes\":\"not real\"}],"
        + "\"manufacturers\":[{\"name\":\"TestMake\",\"country\":\"XX\",\"source\":\"test-sample\",\"models\":[{\"name\":\"Alpha\",\"generation\":\"G1\",\"source\":\"test-sample\",\"variants\":["
        + "{\"year_from\":2016,\"year_to\":2020,\"engine_code\":\"T15\",\"source\":\"test-sample\",\"ecus\":[" + variantEcus + "]}]}]}],"
        + "\"generic_ecus\":[{\"name\":\"Engine ECU (OBD-II)\",\"protocol\":\"ISO15765-4 CAN 11bit 500k\",\"tx_id\":\"7E0\",\"rx_id\":\"7E8\",\"source\":\"test-sample\"}],"
        + "\"dtcs\":[],\"pids\":[" + pids + "],\"dids\":[],\"services\":[]}";

    public static VehicleDefinitionSet Parse(string json) => VehicleDefinitionLoader.Parse(Encoding.UTF8.GetBytes(json));

    public static VehicleDefinitionSet Load(string pids = CoolantPid, string variantEcus = BodyEcu) => Parse(Json(pids, variantEcus));

    public static VehicleDefinitionSet Seed() => VehicleDefinitionLoader.LoadFile(
        RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json"));
}
