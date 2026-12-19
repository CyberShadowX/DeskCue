using DeskCue.Models;
using DeskCue.Services;

namespace DeskCue.Tests;

/// <summary>
/// The post-restore machine-local path rebase runs on the restored settings
/// object. A null element in the widget list or in a file widget's items —
/// which the typed loader accepts — used to abort the whole pass with
/// NullReferenceException, so every other machine-local path stayed pointing
/// at the source profile after a cross-profile restore.
/// </summary>
public sealed class RestorePathRebaseNullElementTests
{
    private const string AliceDataPath = @"C:\Users\alice\AppData\Local\DeskCue\data";
    private const string BobProfile = @"C:\Users\bob";

    [Fact]
    public void Rebase_SkipsNullWidgetElements_AndStillRebasesEverythingElse()
    {
        var followsDefault = new WidgetConfig
        {
            Id = "follows",
            WidgetKind = WidgetKind.File,
            FollowsDefaultStoragePath = true,
            MappedFolderPath = @"C:\Users\alice\DeskCue\Work",
            Items = [null!],
        };
        var settings = new AppSettings
        {
            DefaultManagedStorageRootPath = @"C:\Users\alice\DeskCue",
            Widgets = [null!, followsDefault],
        };

        RestorePathRebaseResult result = RestoreMachineLocalPathRebase.Rebase(settings, AliceDataPath, BobProfile);

        Assert.Equal(1, result.SettingsPathsRebased);
        Assert.Equal(1, result.WidgetsRebased);
        Assert.Equal(@"C:\Users\bob\DeskCue", settings.DefaultManagedStorageRootPath);
        Assert.Equal(@"C:\Users\bob\DeskCue\Work", followsDefault.MappedFolderPath);
    }

    [Fact]
    public void Rebase_TreatsANullWidgetListAsEmpty()
    {
        var settings = new AppSettings
        {
            DefaultManagedStorageRootPath = @"C:\Users\alice\DeskCue",
            Widgets = null!,
        };

        RestorePathRebaseResult result = RestoreMachineLocalPathRebase.Rebase(settings, AliceDataPath, BobProfile);

        Assert.Equal(1, result.SettingsPathsRebased);
        Assert.Equal(0, result.WidgetsRebased);
        Assert.Equal(@"C:\Users\bob\DeskCue", settings.DefaultManagedStorageRootPath);
    }

    [Fact]
    public void RebaseFolderTree_LeavesNullItemsAlone_AndRebasesTheRemainingOnes()
    {
        var config = new WidgetConfig
        {
            MappedFolderPath = @"C:\Users\alice\DeskCue\Work",
            Items =
            [
                null!,
                new WidgetItemConfig { Path = @"C:\Users\alice\DeskCue\Work\a.txt" },
            ],
        };

        bool changed = WidgetPathRebaseHelper.RebaseFolderTree(
            config,
            @"C:\Users\alice\DeskCue\Work",
            @"C:\Users\bob\DeskCue\Work");

        Assert.True(changed);
        Assert.Equal(@"C:\Users\bob\DeskCue\Work", config.MappedFolderPath);
        Assert.Null(config.Items[0]);
        Assert.Equal(@"C:\Users\bob\DeskCue\Work\a.txt", config.Items[1].Path);
    }
}
