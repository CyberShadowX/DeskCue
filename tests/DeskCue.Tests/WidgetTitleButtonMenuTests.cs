namespace DeskCue.Tests;

public sealed class WidgetTitleButtonMenuTests
{
    [Fact]
    public void TitleStyleMenu_OnlyChangesLocalChromeAndNeverGlobalButtonPreferences()
    {
        string root = FindRepositoryRoot();
        string builder = File.ReadAllText(Path.Combine(root, "src/DeskCue/Services/WidgetChromeMenuBuilder.cs"));
        Assert.DoesNotContain("WidgetHoverButtonActions", builder);
        Assert.DoesNotContain("App.Current", builder);
        Assert.Contains("WidgetGroupChromePolicy.IsSupportedGroupMode", builder);
        Assert.DoesNotContain("Widget.Group.ChromeLocked", builder);
        Assert.Contains("panel.AddChoice", builder);
        string settings = File.ReadAllText(Path.Combine(root, "src/DeskCue/Views/SettingsWindow.xaml"));
        Assert.Contains("TitleAlignments", settings);
        Assert.Contains("TitleAlignment, Mode=TwoWay", settings);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "DeskCue", "DeskCue.csproj")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the DeskCue repository root.");
    }
}
