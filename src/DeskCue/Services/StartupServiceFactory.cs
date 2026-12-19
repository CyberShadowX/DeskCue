namespace DeskCue.Services;

public static class StartupServiceFactory
{
    public static IStartupService Create(AppDistributionService distribution, SettingsService? settingsService = null)
    {
#if DESKCUE_STORE
        _ = distribution;
        _ = settingsService;
        return new StoreStartupService();
#else
        var effective = distribution ?? AppDistributionService.Current;
        return effective.IsMicrosoftStore || effective.IsStorePackageIdentity
            ? new StoreStartupService()
            : new DirectStartupService(settingsService);
#endif
    }
}
