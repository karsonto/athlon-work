using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Toolkit.Uwp.Notifications;

namespace Athlon.Agent.App.Services;

/// <summary>Windows Action Center toast (bottom-right) for update install feedback.</summary>
internal static class WindowsAppToast
{
    private const string AppUserModelId = "Athlon.Agent";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    public static void EnsureAppIdentity()
    {
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }
        catch
        {
            // Non-fatal: toast may still work for packaged installs.
        }
    }

    public static void ShowUpdateApplying(string title, string body)
    {
        try
        {
            EnsureAppIdentity();

            var builder = new ToastContentBuilder()
                .AddText(title)
                .AddText(body);

            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "toast-app-icon.png");
            if (File.Exists(iconPath))
            {
                builder.AddAppLogoOverride(new Uri(iconPath), ToastGenericAppLogoCrop.Circle);
            }

            builder.Show(toast =>
            {
                toast.ExpirationTime = DateTimeOffset.Now.AddMinutes(3);
            });
        }
        catch (Exception ex)
        {
            App.StartupTrace($"Windows update toast failed: {ex.Message}");
        }
    }
}
