using DeskCue.Contracts;
using DeskCue.Controls.WidgetContents;
using DeskCue.Models;

namespace DeskCue.Services;

internal sealed class CustomWidgetContentProvider : IWidgetContentProvider
{
    public WidgetKind WidgetKind => WidgetKind.Custom;
    public bool CanCreateDetachedContent => true;

    public IWidgetContent CreateDetachedContent(WidgetConfig config, WidgetContentProviderContext context)
    {
        return new CustomWidgetContentAdapter(
            config,
            context.LocalizationService,
            settingsService: context.SettingsService);
    }
}
