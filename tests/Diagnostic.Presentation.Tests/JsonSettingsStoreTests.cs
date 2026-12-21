using Diagnostic.Presentation.Services;

namespace Diagnostic.Presentation.Tests;

public class JsonSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cds-settings-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_directory, "nested", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void NoFile_GivesEmptySettings()
        => Assert.Equal(AppSettings.Empty, new JsonSettingsStore(FilePath).Load());

    [Fact]
    public void SavedSettings_AreLoadedBack_AndTheFolderIsCreated()
    {
        var store = new JsonSettingsStore(FilePath);

        Assert.True(store.Save(new AppSettings("Arabic", "Dark")));

        var loaded = new JsonSettingsStore(FilePath).Load();
        Assert.Equal("Arabic", loaded.Language);
        Assert.Equal("Dark", loaded.Theme);
    }

    [Fact]
    public void Saving_Twice_KeepsTheLastValues_AndLeavesNoTemporaryFile()
    {
        var store = new JsonSettingsStore(FilePath);
        store.Save(new AppSettings("English", "Light"));
        store.Save(new AppSettings("Arabic", "Dark"));

        Assert.Equal("Arabic", store.Load().Language);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    public void ACorruptFile_GivesEmptySettings_NotAnException(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, content);

        Assert.Equal(AppSettings.Empty, new JsonSettingsStore(FilePath).Load());
    }

    [Fact]
    public void PropertyNames_AreReadWithoutRegardToCase_AndUnknownOnesAreIgnored()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{\"language\":\"Arabic\",\"future\":42}");

        var loaded = new JsonSettingsStore(FilePath).Load();

        Assert.Equal("Arabic", loaded.Language);
        Assert.Null(loaded.Theme);
    }

    [Fact]
    public void AnUnwritableLocation_ReturnsFalse_NotAnException()
    {
        // A file where the folder should be: the directory cannot be created.
        Directory.CreateDirectory(_directory);
        var blocker = Path.Combine(_directory, "blocker");
        File.WriteAllText(blocker, "x");

        Assert.False(new JsonSettingsStore(Path.Combine(blocker, "settings.json")).Save(new AppSettings("Arabic", "Dark")));
    }

    [Fact]
    public void ABlankPath_IsRejected()
        => Assert.Throws<ArgumentException>(() => new JsonSettingsStore(" "));
}
