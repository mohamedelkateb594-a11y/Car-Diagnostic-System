using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Update installer tests. All data is invented and marked as such in the source name; the minimal files only
/// use meta + sources, which is enough for the loader to accept them.
/// </summary>
public sealed class DefinitionDataUpdaterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vd-updater-" + Guid.NewGuid().ToString("N"));

    public DefinitionDataUpdaterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Json(int? dataVersion, string sourceName = "invented test source", string verification = "standard")
    {
        var meta = dataVersion is null
            ? string.Empty
            : $$""""meta": {"format_version": 1, "data_version": {{dataVersion}}},""";
        return $$"""
            {
              {{meta}}
              "sources": [
                {"key": "s1", "name": "{{sourceName}}", "license": "test-only", "verification": "{{verification}}"}
              ]
            }
            """;
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Install_into_empty_location_creates_a_loadable_file()
    {
        var candidate = Write("new.json", Json(5));
        var target = Path.Combine(_dir, "app", "vehicle-definitions.json");

        var r = DefinitionDataUpdater.Install(candidate, target);

        Assert.Equal(DefinitionUpdateOutcome.Installed, r.Outcome);
        Assert.Equal("UPDATE_INSTALLED", r.Code);
        Assert.Null(r.PreviousDataVersion);
        Assert.Equal(5, r.NewDataVersion);
        Assert.Equal(5, VehicleDefinitionLoader.LoadFile(target).DataVersion);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)!, "*.tmp"));
    }

    [Fact]
    public void Newer_version_replaces_the_target_and_keeps_a_backup()
    {
        var target = Write("vehicle-definitions.json", Json(1));
        var candidate = Write("new.json", Json(2));

        var r = DefinitionDataUpdater.Install(candidate, target);

        Assert.Equal(DefinitionUpdateOutcome.Installed, r.Outcome);
        Assert.Equal(1, r.PreviousDataVersion);
        Assert.Equal(2, r.NewDataVersion);
        Assert.Equal(2, VehicleDefinitionLoader.LoadFile(target).DataVersion);
        Assert.NotNull(r.BackupPath);
        Assert.Equal(1, VehicleDefinitionLoader.LoadFile(r.BackupPath!).DataVersion);
    }

    [Fact]
    public void Identical_file_reports_already_current_and_changes_nothing()
    {
        var target = Write("vehicle-definitions.json", Json(3));
        var candidate = Write("same.json", Json(3));

        var r = DefinitionDataUpdater.Install(candidate, target);

        Assert.Equal(DefinitionUpdateOutcome.AlreadyCurrent, r.Outcome);
        Assert.Equal("UPDATE_ALREADY_CURRENT", r.Code);
        Assert.False(File.Exists(target + DefinitionDataUpdater.BackupSuffix));
    }

    [Fact]
    public void Older_or_equal_version_is_rejected_unless_downgrade_is_allowed()
    {
        var target = Write("vehicle-definitions.json", Json(4));
        var older = Write("older.json", Json(3));
        var equalDifferent = Write("equal.json", Json(4, sourceName: "another invented source"));

        var r1 = DefinitionDataUpdater.Install(older, target);
        var r2 = DefinitionDataUpdater.Install(equalDifferent, target);

        Assert.Equal("UPDATE_NOT_NEWER", r1.Code);
        Assert.Equal("UPDATE_NOT_NEWER", r2.Code);
        Assert.Equal(4, VehicleDefinitionLoader.LoadFile(target).DataVersion);

        var r3 = DefinitionDataUpdater.Install(older, target, allowDowngrade: true);
        Assert.Equal(DefinitionUpdateOutcome.Installed, r3.Outcome);
        Assert.Equal(3, VehicleDefinitionLoader.LoadFile(target).DataVersion);
    }

    [Fact]
    public void Invalid_candidate_is_rejected_and_the_target_is_untouched()
    {
        var target = Write("vehicle-definitions.json", Json(1));
        var before = File.ReadAllBytes(target);
        var notJson = Write("bad.json", "this is not json");
        var noLicence = Write("nolicence.json",
            "{\"meta\":{\"format_version\":1,\"data_version\":9},\"sources\":[{\"key\":\"s1\",\"name\":\"n\",\"verification\":\"standard\"}]}");

        var r1 = DefinitionDataUpdater.Install(notJson, target);
        var r2 = DefinitionDataUpdater.Install(noLicence, target);
        var r3 = DefinitionDataUpdater.Install(Path.Combine(_dir, "missing.json"), target);

        Assert.Equal("DEFS_NOT_JSON", r1.Code);
        Assert.Equal("DEFS_INVALID", r2.Code);
        Assert.Equal("DEFS_NOT_FOUND", r3.Code);
        Assert.All(new[] { r1, r2, r3 }, r => Assert.Equal(DefinitionUpdateOutcome.Rejected, r.Outcome));
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void Sample_data_cannot_replace_reviewed_data_by_default()
    {
        var target = Write("vehicle-definitions.json", Json(1));
        var sample = Write("sample.json", Json(2, verification: "sample_unverified"));

        var r = DefinitionDataUpdater.Install(sample, target);

        Assert.Equal("UPDATE_SAMPLE_DATA", r.Code);
        Assert.Equal(1, VehicleDefinitionLoader.LoadFile(target).DataVersion);

        var forced = DefinitionDataUpdater.Install(sample, target, allowSampleData: true);
        Assert.Equal(DefinitionUpdateOutcome.Installed, forced.Outcome);
        Assert.True(VehicleDefinitionLoader.LoadFile(target).ContainsSampleData);
    }

    [Fact]
    public void Corrupt_current_file_can_be_replaced_by_a_valid_update()
    {
        var target = Write("vehicle-definitions.json", "{ broken");
        var candidate = Write("new.json", Json(1));

        var r = DefinitionDataUpdater.Install(candidate, target);

        Assert.Equal(DefinitionUpdateOutcome.Installed, r.Outcome);
        Assert.Null(r.PreviousDataVersion);
        Assert.Equal(1, VehicleDefinitionLoader.LoadFile(target).DataVersion);
    }

    [Fact]
    public void Rollback_restores_the_previous_file()
    {
        var target = Write("vehicle-definitions.json", Json(1));
        DefinitionDataUpdater.Install(Write("new.json", Json(2)), target);
        Assert.Equal(2, VehicleDefinitionLoader.LoadFile(target).DataVersion);

        var r = DefinitionDataUpdater.Rollback(target);

        Assert.Equal("UPDATE_ROLLED_BACK", r.Code);
        Assert.Equal(1, VehicleDefinitionLoader.LoadFile(target).DataVersion);
    }

    [Fact]
    public void Rollback_without_backup_is_rejected()
    {
        var target = Write("vehicle-definitions.json", Json(1));

        var r = DefinitionDataUpdater.Rollback(target);

        Assert.Equal(DefinitionUpdateOutcome.Rejected, r.Outcome);
        Assert.Equal("UPDATE_NO_BACKUP", r.Code);
    }
}
