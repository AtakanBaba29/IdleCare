using System.IO;
using IdleCare.Desktop;

internal static class CacheAuditTests
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IdleCare-CacheAudit-");
        try
        {
            var settings = new MaintenanceSettings { EkUygulamaOnbellegiTemizle = true, TarayiciOnbellegiTemizle = false };
            foreach (var channel in new[] { @"Google\Chrome Beta", @"Google\Chrome SxS", @"Google\Chrome Dev",
                @"Microsoft\Edge Beta", @"Microsoft\Edge SxS", @"Microsoft\Edge Dev" })
            {
                var profile = root.CreateSubdirectory(Path.Combine(channel, "User Data", "Default"));
                var cache = profile.CreateSubdirectory("Cache");
                var entry = Path.Combine(cache.FullName, "entry.cache");
                var state = Path.Combine(profile.FullName, "Cookies");
                try
                {
                    File.WriteAllText(entry, "private");
                    File.WriteAllText(state, "session");
                    var result = new MaintenanceResult();
                    CleanupEngine.CleanAppFolder(cache.FullName, true, false, settings, result, CancellationToken.None);
                    check(File.Exists(entry) && result.DeletedFiles == 0 &&
                        CleanupScope.SkipAppFolder(Path.Combine(root.FullName, channel), settings),
                        "generic cache cleanup respects browser profiles in " + channel);
                }
                finally
                {
                    File.Delete(entry);
                    File.Delete(state);
                    cache.Delete();
                    profile.Delete();
                    profile.Parent!.Delete();
                    profile.Parent.Parent!.Delete();
                    profile.Parent.Parent.Parent!.Delete();
                }
            }
            check(!CleanupScope.SkipAppFolder(Path.Combine(root.FullName, @"Microsoft\EdgeWebView\Cache"), settings)
                && !CleanupScope.SkipAppFolder(Path.Combine(root.FullName, @"Google\ChromeHelper\Cache"), settings),
                "similar app names do not disable normal cache cleanup");
            var appCache = root.CreateSubdirectory("Cache");
            var browser = appCache.CreateSubdirectory("BraveSoftware");
            var privateFile = Path.Combine(browser.FullName, "Cookies");
            var regular = Path.Combine(appCache.FullName, "public.cache");
            try
            {
                File.WriteAllText(privateFile, "session");
                File.WriteAllText(regular, "cache");
                var result = new MaintenanceResult();
                CleanupEngine.CleanAppFolder(appCache.FullName, true, false, settings, result, CancellationToken.None);
                check(File.Exists(privateFile) && !File.Exists(regular) && result.DeletedFiles == 1,
                    "browser exclusions also apply during recursive cleanup of a parent cache");
            }
            finally
            {
                File.Delete(privateFile);
                File.Delete(regular);
                browser.Delete();
                appCache.Delete();
            }
        }
        finally { root.Delete(); }
    }
}
