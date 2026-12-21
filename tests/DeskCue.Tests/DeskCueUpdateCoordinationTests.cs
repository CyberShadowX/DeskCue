using System.Net;
using DeskCue.Models;
using DeskCue.Services;

namespace DeskCue.Tests;

public sealed class DeskCueUpdateCoordinationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DeskCue.Tests", Guid.NewGuid().ToString("N"));
    private const string Previous = "1.6.3.7";
    private const string Target = "1.6.4.7";

    private sealed class Feed : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Requests;
        internal bool FailFirst;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            int index = Interlocked.Increment(ref Requests);
            if (index == 1)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                if (FailFirst) throw new HttpRequestException("simulated offline manifest");
            }
            if (request.RequestUri!.Host == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "schemaVersion": 1, "version": "1.6.4.7",
                      "downloadUrl": "https://github.com/CyberShadowX/DeskCue/releases/download/v1.6.4.7/DeskCue_Setup_1.6.4.7_x64.exe",
                      "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "size": 100,
                      "arm64DownloadUrl": "https://github.com/CyberShadowX/DeskCue/releases/download/v1.6.4.7/DeskCue_Setup_1.6.4.7_arm64.exe",
                      "arm64Sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "arm64Size": 120
                    }
                    """)
            };
        }
    }

    [Fact]
    public async Task ConcurrentManualAndBackgroundChecksShareOneResultButSequentialRefreshesAreFresh()
    {
        using var feed = new Feed();
        using var client = new HttpClient(feed);
        var service = new AppUpdateService(client, updateRootPath: _root);
        int events = 0;
        service.CheckCompleted += _ => Interlocked.Increment(ref events);
        Task<AppUpdateCheckResult> first = service.CheckForUpdatesAsync(Previous);
        await feed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<AppUpdateCheckResult> manual = service.CheckForUpdatesAsync(Previous);
        feed.Resume.TrySetResult();
        var replies = await Task.WhenAll(first, manual);
        Assert.Equal(1, feed.Requests);
        Assert.Equal(1, events);
        Assert.Same(replies[0], replies[1]);
        Assert.True(replies[0].IsUpdateAvailable);
        Assert.Equal(Target, replies[0].Manifest!.Version);
        Assert.EndsWith($"_{AppUpdateService.CurrentInstallerArchitectureSuffix}.exe", replies[0].Manifest!.DownloadUrl);
        await service.CheckForUpdatesAsync(Previous);
        Assert.Equal(2, feed.Requests);
        Assert.Equal(2, events);
    }

    [Fact]
    public async Task APreviousVersionResultCannotBeReusedForTheInstalledTarget()
    {
        using var feed = new Feed();
        using var client = new HttpClient(feed);
        var service = new AppUpdateService(client, updateRootPath: _root);
        var prior = service.CheckForUpdatesAsync(Previous);
        await feed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var current = service.CheckForUpdatesAsync(Target);
        feed.Resume.TrySetResult();
        Assert.True((await prior).IsUpdateAvailable);
        Assert.Equal(AppUpdateCheckStatus.UpToDate, (await current).Status);
        Assert.Same(await current, service.LastCheckResult);
        Assert.Equal(2, feed.Requests);
    }

    [Fact]
    public async Task CancellingAnActiveCheckDoesNotTriggerFallbackOrPoisonTheNextCheck()
    {
        using var feed = new Feed();
        using var client = new HttpClient(feed);
        var service = new AppUpdateService(client, updateRootPath: _root);
        using var stop = new CancellationTokenSource();
        int events = 0;
        service.CheckCompleted += _ => Interlocked.Increment(ref events);
        var pending = service.CheckForUpdatesAsync(Previous, stop.Token);
        await feed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Null(service.LastCheckResult);
        Assert.Null(service.LastCheckTimeUtc);
        Assert.Equal(1, feed.Requests);
        Assert.Equal(0, events);
        var result = await service.CheckForUpdatesAsync(Previous);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal(2, feed.Requests);
        Assert.Equal(1, events);
    }

    [Fact]
    public async Task CancellingOneWaiterDoesNotCancelTheTransferOrOverwriteCachedState()
    {
        using var feed = new Feed();
        using var client = new HttpClient(feed);
        var service = new AppUpdateService(client, updateRootPath: _root);
        using var stop = new CancellationTokenSource();
        var primary = service.CheckForUpdatesAsync(Previous);
        await feed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var waiting = service.CheckForUpdatesAsync(Previous, stop.Token);
        stop.Cancel();
        feed.Resume.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        var result = await primary;
        Assert.True(result.IsUpdateAvailable);
        Assert.Same(result, service.LastCheckResult);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckForUpdatesAsync(Previous, stop.Token));
        Assert.Same(result, service.LastCheckResult);
        Assert.Equal(1, feed.Requests);
    }

    [Fact]
    public async Task FailureStillUsesTheFallbackAndAllowsAnImmediateManualRetry()
    {
        using var feed = new Feed { FailFirst = true };
        using var client = new HttpClient(feed);
        var service = new AppUpdateService(client, updateRootPath: _root);
        feed.Resume.TrySetResult();
        Assert.Equal(AppUpdateCheckStatus.Failed, (await service.CheckForUpdatesAsync(Previous)).Status);
        Assert.Equal(2, feed.Requests);
        Assert.True((await service.CheckForUpdatesAsync(Previous)).IsUpdateAvailable);
        Assert.Equal(3, feed.Requests);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
