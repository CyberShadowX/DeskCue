namespace DeskCue.Services.ShellIntegration;

public static class ShellContextMenuConstants
{
    // Direct Sparse MSIX (`CyberShadowX.DeskCue.Shell`) CLSIDs
    public const string DirectItemMenuClsid = "4995EC9C-59CE-554A-955B-17AD08F8CCB4";
    public const string DirectBackgroundMenuClsid = "11552D65-22AA-55F5-B8E5-8CBD24515F28";

    // Microsoft Store MSIX (`CyberShadowX.DeskCue`) CLSIDs
    public const string StoreItemMenuClsid = "6516C25F-C95A-5425-87B7-6817F08968B8";
    public const string StoreBackgroundMenuClsid = "176E4E83-E356-5068-B0FA-E950B9D7748E";

    public const string DirectSparsePackageIdentityName = "CyberShadowX.DeskCue.Shell";
    public const string DirectSparsePackagePublisher = "CN=CyberShadowX";
    public const string DirectSparseMsixFileName = "DeskCue.Shell.msix";
    public const string ShellExtensionDllFileName = "deskcue_shell_ext.dll";

    public const string StateFileName = "shell-menu-state.json";
    public const string PendingImportsSubdirectoryName = "pending-shell-imports";
    public const string ShellQueueArgument = "--shell-queue";
    public const string ShellQueueProtocolUri = "deskcue://shell-queue";
    public const string UnregisterSparseMsixArgument = "--unregister-shell-sparse-msix";

    public const string ActionSendToWidget = "send_to_widget";
    public const string ActionMoreWidgets = "more_widgets";
    public const string ActionCreateWidgetAndImport = "create_widget_and_import";
    public const string ActionMapFolders = "map_folders";
    public const string ActionOrganizeDesktop = "organize_desktop";
    public const string ActionCreateManagedWidget = "create_managed_widget";
    public const string ActionToggleWidgets = "toggle_widgets";
    public const string ActionOpenSettings = "open_settings";
}
