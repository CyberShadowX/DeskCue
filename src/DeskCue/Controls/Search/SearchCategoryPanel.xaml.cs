using Microsoft.UI.Xaml.Controls;

namespace DeskCue.Controls.Search;

public sealed partial class SearchCategoryPanel : UserControl
{
    public SearchCategoryPanel() => InitializeComponent();

    internal SearchCategoryEditor Editor => ScopeList;
    internal Button Reset => ResetButton;
    internal Button Settings => OpenSettingsButton;
    internal Button Dismiss => DismissButton;
}
