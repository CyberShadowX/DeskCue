namespace DeskCue.Services;

public static class AppUpdateServiceFactory
{
    public static IAppUpdateService Create(AppDistributionService distribution)
        => Create(distribution, static () => true);

    internal static IAppUpdateService Create(AppDistributionService distribution, Func<bool> autoSwitch)
    {
#if DESKCUE_STORE
        _ = distribution;
        return new StoreAppUpdateService();
#else
        var effective = distribution ?? AppDistributionService.Current;
        return effective.IsMicrosoftStore || effective.IsStorePackageIdentity
            ? new StoreAppUpdateService()
            : new AppUpdateService { AutoSwitchDownloadRoute = autoSwitch };
#endif
    }
}
