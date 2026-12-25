namespace pxdAudioSwitcher.Services;

/// <summary>"Start when I sign in" for the Store edition; the Run key doesn't work there.</summary>
public interface IStartupProvider
{
    Task<bool> IsEnabledAsync();
    Task<bool> SetAsync(bool enabled);
}

/// <summary>"Start when I sign in" for the Store edition: the package's StartupTask (packaging\\AppxManifest.xml).</summary>
internal sealed class StoreStartup : IStartupProvider
{
    private const string AppId = "pxdAudioSwitcher";

    public Task<bool> IsEnabledAsync() => Task.Run(() => pxdStandard.pxdStore.StartsAtSignIn(AppId));

    public Task<bool> SetAsync(bool enabled) => Task.Run(() =>
    {
        pxdStandard.pxdStore.SetStartAtSignIn(AppId, enabled);
        return pxdStandard.pxdStore.StartsAtSignIn(AppId);
    });
}
