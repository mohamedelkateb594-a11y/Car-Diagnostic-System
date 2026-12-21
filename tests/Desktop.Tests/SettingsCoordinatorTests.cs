using Diagnostic.Desktop.Services;
using Diagnostic.Presentation.Services;
using Xunit;

namespace Desktop.Tests;

public class SettingsCoordinatorTests
{
    [Theory]
    [InlineData("Arabic", AppLanguage.Arabic)]
    [InlineData("English", AppLanguage.English)]
    [InlineData("arabic", AppLanguage.Arabic)]
    public void ASavedLanguage_WinsOverTheSystemOne(string saved, AppLanguage expected)
    {
        var detected = expected == AppLanguage.Arabic ? AppLanguage.English : AppLanguage.Arabic;

        Assert.Equal(expected, SettingsCoordinator.ResolveLanguage(new AppSettings(saved, null), () => detected));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("French")]
    [InlineData("7")]
    public void WithoutAUsableSavedLanguage_TheSystemOneIsUsed(string? saved)
        => Assert.Equal(AppLanguage.Arabic, SettingsCoordinator.ResolveLanguage(new AppSettings(saved, null), () => AppLanguage.Arabic));

    [Theory]
    [InlineData("Dark", AppTheme.Dark)]
    [InlineData("Light", AppTheme.Light)]
    [InlineData("dark", AppTheme.Dark)]
    public void ASavedTheme_WinsOverTheSystemOne(string saved, AppTheme expected)
    {
        var detected = expected == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;

        Assert.Equal(expected, SettingsCoordinator.ResolveTheme(new AppSettings(null, saved), () => detected));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Sepia")]
    [InlineData("9")]
    public void WithoutAUsableSavedTheme_TheSystemOneIsUsed(string? saved)
        => Assert.Equal(AppTheme.Dark, SettingsCoordinator.ResolveTheme(new AppSettings(null, saved), () => AppTheme.Dark));

    [Fact]
    public void TheChoicesAreStoredAsNames()
    {
        var settings = SettingsCoordinator.ToSettings(AppLanguage.Arabic, AppTheme.Dark);

        Assert.Equal("Arabic", settings.Language);
        Assert.Equal("Dark", settings.Theme);
    }

    [Fact]
    public void WhatIsSaved_IsResolvedBackToTheSameChoices()
    {
        var settings = SettingsCoordinator.ToSettings(AppLanguage.Arabic, AppTheme.Dark);

        Assert.Equal(AppLanguage.Arabic, SettingsCoordinator.ResolveLanguage(settings, () => AppLanguage.English));
        Assert.Equal(AppTheme.Dark, SettingsCoordinator.ResolveTheme(settings, () => AppTheme.Light));
    }
}
