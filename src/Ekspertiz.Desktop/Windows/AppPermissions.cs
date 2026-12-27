using System.Diagnostics;
using System.Security.Principal;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// Windows masaüstü uygulamalarına mikrofon ve kamerayı tek tek değil, ortak bir ayarla açar.
/// Uygulama bu ayarı yalnızca okur; değiştirmek için kullanıcıyı Windows Ayarları'na götürür.
/// </summary>
internal static class AppPermissions
{
    public const string Microphone = "microphone", Camera = "webcam";
    private const string Store = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    public static bool IsAllowed(string capability)
    {
        bool Denied(RegistryKey root, string path)
        {
            using var key = root.OpenSubKey(path);
            return string.Equals(key?.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase);
        }
        return !Denied(Registry.LocalMachine, Store + capability) && !Denied(Registry.CurrentUser, Store + capability)
            && !Denied(Registry.CurrentUser, Store + capability + @"\NonPackaged");
    }

    /// <summary>Windows'un sormadığı, uygulamanın kendi sorduğu izinler. İzinler sayfasında verilir, test her seferinde sormaz.</summary>
    public const string Internet = "internet", DiskWrite = "diske-yazma";

    /// <summary>Uygulama izinlerinin saklandığı klasör; ana pencere açılırken verilir.</summary>
    public static string Folder { get; set; } = "";

    public static bool IsGranted(string name) => File.Exists(GrantPath(name));

    public static void SetGranted(string name, bool granted)
    {
        try
        {
            if (granted) { Directory.CreateDirectory(Folder); File.WriteAllText(GrantPath(name), ""); }
            else File.Delete(GrantPath(name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Kaydedilemezse izin eski halinde kalır.
    }

    private static string GrantPath(string name) => Path.Combine(Folder, "izin-" + name);

    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static async void OpenSettings(string capability) =>
        await global::Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-" + capability));

    /// <summary>Windows'un kendi onay penceresiyle yeniden açar. Kullanıcı vazgeçerse false döner ve uygulama açık kalır.</summary>
    public static bool RestartElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
        Microsoft.UI.Xaml.Application.Current.Exit();
        return true;
    }

    /// <summary>İzin kapalıysa testin altında görünen açıklama. İzin açılınca pencereye dönüldüğünde kaybolur.</summary>
    public static StackPanel Notice(string capability, string deviceName)
    {
        var button = new Button { Content = "İzni aç", Padding = new Thickness(12, 6, 12, 6) };
        button.Click += (_, _) => OpenSettings(capability);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children =
            {
                ExpectedResultsPanel.Text($"Bu özellik için {deviceName} izni kapalı.", 13, true, Theme.Warn),
                button
            }
        };
        ((TextBlock)row.Children[0]).VerticalAlignment = VerticalAlignment.Center;
        void Refresh() => row.Visibility = IsAllowed(capability) ? Visibility.Collapsed : Visibility.Visible;
        void OnActivated(object sender, WindowActivatedEventArgs e) => Refresh();
        MainWindow.Shell.Activated += OnActivated;
        row.Unloaded += (_, _) => MainWindow.Shell.Activated -= OnActivated;
        Refresh();
        return row;
    }
}
