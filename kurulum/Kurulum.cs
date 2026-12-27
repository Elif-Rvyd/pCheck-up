// pCheck-up kurulum programı. Windows ile gelen .NET Framework derleyicisiyle derlenir (C# 5).
// Görünümü Kurulum.xaml dosyasındadır. Yönetici izni istemez; yalnızca geçerli kullanıcı için kurar.
// Aynı kod paketsiz derlenince kaldırma programı olur.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;

[assembly: AssemblyTitle("pCheck-up Kurulumu")]
[assembly: AssemblyProduct("pCheck-up")]

static class Kurulum
{
    const string AppExe = "Ekspertiz.Desktop.exe", Remover = "EkspertizKaldir.exe", Marker = "ekspertiz.kurulum", List = "ekspertiz.dosyalar";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Ekspertiz";

    /// Eski adla kurulmuş kopya varsa kayıtlar yerinde kalsın diye o klasör kullanılır. Kaldırırken işaret silindiği için bir kez belirlenir.
    static readonly string DefaultFolder = FindFolder();

    static string FindFolder()
    {
        string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), old = Path.Combine(programs, "Ekspertiz");
        return File.Exists(Path.Combine(old, Marker)) ? old : Path.Combine(programs, "pCheck-up");
    }

    [STAThread]
    static int Main(string[] args)
    {
        // Yalnızca deneme için: dosyaları verilen boş klasöre açar, kısayol ve kayıt oluşturmaz.
        if (args.Length == 2 && args[0] == "/ac") { Extract(args[1], delegate { }); return 0; }
        if (args.Length == 2 && args[0] == "/sil") { RemoveFiles(args[1]); return 0; }
        // Yalnızca deneme için: ekranları verilen klasörle çalıştırır, kısayol ve kayıt oluşturmaz.
        if (args.Length == 2 && args[0] == "/deneme") trial = Path.GetFullPath(args[1]);
        new Application().Run(new Sihirbaz(IsInstaller).Window);
        return 0;
    }

    static string trial;
    internal static string Folder { get { return trial ?? DefaultFolder; } }
    internal static bool IsInstaller { get { return Assembly.GetExecutingAssembly().GetManifestResourceInfo("paket.zip") != null; } }
    internal static bool IsInstalled { get { return File.Exists(Path.Combine(Folder, Marker)); } }
    internal static string SessionsLeft { get { string s = Path.Combine(Folder, "Sessions"); return Directory.Exists(s) ? s : null; } }

    /// Açılınca kaplayacağı alan, bayt.
    internal static long NeededBytes()
    {
        long total = 0;
        using (Stream data = Assembly.GetExecutingAssembly().GetManifestResourceStream("paket.zip"))
        using (ZipArchive zip = new ZipArchive(data, ZipArchiveMode.Read))
            foreach (ZipArchiveEntry entry in zip.Entries) total += entry.Length;
        return total;
    }

    internal static void Install(bool desktop, long needed, Action<int> progress)
    {
        string target = Folder;
        if (IsRunning(target)) throw new IOException("pCheck-up şu anda açık. Kapatıp yeniden deneyin.");
        if (!IsInstalled && new DriveInfo(Path.GetPathRoot(target)).AvailableFreeSpace < needed)
            throw new IOException("Diskte yeterli yer yok. Yer açıp yeniden deneyin.");
        Extract(target, progress);
        if (trial != null) return;
        RemoveShortcuts("Ekspertiz.lnk"); // eski ad
        string exe = Path.Combine(target, AppExe);
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "pCheck-up.lnk"), exe);
        if (desktop) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "pCheck-up.lnk"), exe);
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "pCheck-up");
            key.SetValue("DisplayIcon", exe);
            key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            key.SetValue("EstimatedSize", (int)(needed / 1024));
            key.SetValue("InstallLocation", target);
            key.SetValue("UninstallString", "\"" + Path.Combine(target, Remover) + "\"");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
    }

    static void Extract(string target, Action<int> progress)
    {
        target = Path.GetFullPath(target);
        if (Directory.Exists(target) && Directory.GetFileSystemEntries(target).Length > 0 && !File.Exists(Path.Combine(target, Marker)))
            throw new IOException("Klasörde başka dosyalar var, kurulum durduruldu: " + target);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, Marker), "");
        string prefix = target.TrimEnd('\\') + "\\";
        using (Stream data = Assembly.GetExecutingAssembly().GetManifestResourceStream("paket.zip"))
        using (ZipArchive zip = new ZipArchive(data, ZipArchiveMode.Read))
        using (StreamWriter list = new StreamWriter(Path.Combine(target, List)))
        {
            int done = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string file = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Paket bozuk.");
                if (entry.Name.Length > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    entry.ExtractToFile(file, true);
                    list.WriteLine(file.Substring(prefix.Length));
                }
                progress(++done * 100 / zip.Entries.Count);
            }
        }
    }

    /// Açık programın dosyası yazmaya açılamaz. Yönetici olarak açılmış uygulama da böyle anlaşılır; süreç listesinde yolu okunamıyor.
    static bool IsRunning(string folder)
    {
        string exe = Path.Combine(folder, AppExe);
        if (!File.Exists(exe)) return false;
        try { using (File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
        catch (IOException) { return true; }
    }

    static void RemoveShortcuts(string name)
    {
        foreach (Environment.SpecialFolder place in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
            File.Delete(Path.Combine(Environment.GetFolderPath(place), name));
    }

    static void Shortcut(string path, string exe)
    {
        Type type = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(type);
        object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
        Type t = link.GetType();
        t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
        t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(exe) });
        t.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    internal static void Uninstall()
    {
        string folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (!File.Exists(Path.Combine(folder, Marker)) || !string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Bu klasörde kurulu bir pCheck-up bulunamadı.");
        if (IsRunning(folder)) throw new IOException("pCheck-up şu anda açık. Kapatıp yeniden deneyin.");
        RemoveFiles(folder);
        if (trial != null) return;
        RemoveShortcuts("pCheck-up.lnk");
        Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
    }

    /// Yalnızca kurulumun yazdığı dosyaları siler; Sessions klasörü ve sonradan eklenen dosyalar kalır.
    static void RemoveFiles(string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        string list = Path.Combine(folder, List);
        if (!File.Exists(Path.Combine(folder, Marker)) || !File.Exists(list)) return;
        string self = Assembly.GetExecutingAssembly().Location;
        foreach (string name in File.ReadAllLines(list))
        {
            string file = Path.GetFullPath(Path.Combine(folder, name));
            if (!file.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) || string.Equals(file, self, StringComparison.OrdinalIgnoreCase)) continue;
            File.Delete(file);
        }
        string[] folders = Directory.GetDirectories(folder, "*", SearchOption.AllDirectories);
        Array.Sort(folders, delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
        foreach (string sub in folders)
            if (Directory.GetFileSystemEntries(sub).Length == 0) Directory.Delete(sub);
        File.Delete(list);
        File.Delete(Path.Combine(folder, Marker));
    }

    internal static void Launch() { Process.Start(Path.Combine(Folder, AppExe)); }

    /// Windows'un onay penceresiyle açar; kullanıcı vazgeçerse false döner.
    internal static bool LaunchAsAdmin()
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(Folder, AppExe)) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Folder }); return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}

/// Kurulum ve kaldırma ekranlarının akışı.
sealed class Sihirbaz
{
    static readonly string[] StepNames = { "Başlangıç", "Seçenekler", "Kurulum", "Bitti" };

    public readonly Window Window;
    readonly bool installer, update;
    readonly long needed;
    readonly Button next, second;
    Action onNext, onSecond;
    bool busy;

    public Sihirbaz(bool installer)
    {
        this.installer = installer;
        update = installer && Kurulum.IsInstalled;
        using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Kurulum.xaml")) Window = (Window)XamlReader.Load(xaml);
        next = Get<Button>("Next");
        second = Get<Button>("Second");
        next.Click += delegate { onNext(); };
        second.Click += delegate { onSecond(); };
        Get<Button>("Exit").Click += delegate { Window.Close(); };
        Get<Button>("Minimize").Click += delegate { Window.WindowState = WindowState.Minimized; };
        Get<Grid>("Drag").MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) Window.DragMove(); };
        Window.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) Window.Close(); };
        Get<Button>("RunAdmin").Click += delegate
        {
            if (Kurulum.LaunchAsAdmin()) { Window.Close(); return; }
            Get<TextBlock>("AdminResult").Text = "Yönetici izni verilmedi. Yeniden deneyebilir veya normal açabilirsiniz.";
            Get<TextBlock>("AdminResult").Visibility = Visibility.Visible;
        };
        // Yarım kurulum kalmasın diye kopyalama sırasında kapanmaz.
        Window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = busy; };
        Version v = Assembly.GetExecutingAssembly().GetName().Version;
        Get<TextBlock>("Version").Text = "Sürüm " + v.ToString(3);

        if (installer)
        {
            needed = Kurulum.NeededBytes();
            Get<TextBlock>("Folder").Text = Kurulum.Folder;
            Get<TextBlock>("Space").Text = "Yaklaşık " + needed / 1048576 + " MB yer kaplar.";
            if (update)
            {
                Get<TextBlock>("WelcomeTitle").Text = "pCheck-up'ı güncelleyin";
                Get<TextBlock>("WelcomeLead").Text = "Bu bilgisayarda pCheck-up kurulu. Yeni sürüm üzerine kurulur, test kayıtlarınız korunur.";
                Get<TextBlock>("WorkingTitle").Text = "pCheck-up güncelleniyor";
            }
            ShowWelcome();
        }
        else
        {
            Window.Title = "pCheck-up'ı kaldır";
            ShowConfirm();
        }
    }

    T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

    void Show(string page, int step, string nextText, Action nextAction, string secondText, Action secondAction)
    {
        foreach (FrameworkElement item in Get<Grid>("Pages").Children) item.Visibility = item.Name == page ? Visibility.Visible : Visibility.Collapsed;
        if (SystemParameters.ClientAreaAnimation)
            Get<StackPanel>(page).BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        SetButton(next, nextText);
        SetButton(second, secondText);
        onNext = nextAction;
        onSecond = secondAction;
        if (nextText != null) next.Focus();
        if (installer) DrawSteps(step);
    }

    static void SetButton(Button button, string text)
    {
        button.Content = text;
        button.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void ShowWelcome() { Show("Welcome", 0, "Devam", ShowOptions, "Vazgeç", Window.Close); }

    void ShowOptions() { Show("Options", 1, update ? "Güncelle" : "Kur", Install, "Geri", ShowWelcome); }

    void ShowConfirm()
    {
        DoneText("pCheck-up kaldırılsın mı?", "Program dosyaları ve kısayollar silinir. Test kayıtlarınız ve raporlarınız kalır.", null);
        Show("Done", 0, "Kaldır", Remove, "Vazgeç", Window.Close);
    }

    void Install()
    {
        bool shortcut = Get<CheckBox>("Desktop").IsChecked == true;
        ProgressBar bar = Get<ProgressBar>("Bar");
        TextBlock percent = Get<TextBlock>("Percent"), doing = Get<TextBlock>("Doing");
        bar.Value = 0;
        percent.Text = "%0";
        doing.Text = "Dosyalar kopyalanıyor";
        Show("Working", 2, null, null, null, null);
        int last = 0;
        Run(delegate
        {
            Kurulum.Install(shortcut, needed, delegate(int p)
            {
                if (p == last) return;
                last = p;
                Window.Dispatcher.BeginInvoke((Action)delegate { bar.Value = p; percent.Text = "%" + p; if (p == 100) doing.Text = "Kısayollar hazırlanıyor"; });
            });
        }, delegate(Exception error)
        {
            if (error == null)
            {
                DoneText(update ? "pCheck-up güncellendi" : "pCheck-up kuruldu", "Başlat menüsünden" + (shortcut ? " veya masaüstünden" : "") + " açabilirsiniz.", true);
                Get<Border>("AdminNotice").Visibility = Visibility.Visible;
                Show("Done", 3, "pCheck-up'ı aç", delegate { Kurulum.Launch(); Window.Close(); }, "Kapat", Window.Close);
            }
            else
            {
                DoneText("Kurulum tamamlanamadı", error.Message, false);
                Show("Done", 2, "Yeniden dene", Install, "Kapat", Window.Close);
            }
        });
    }

    void Remove()
    {
        next.IsEnabled = second.IsEnabled = false;
        Run(Kurulum.Uninstall, delegate(Exception error)
        {
            next.IsEnabled = second.IsEnabled = true;
            if (error == null)
            {
                string left = Kurulum.SessionsLeft;
                DoneText("pCheck-up kaldırıldı", left == null ? "Program bu bilgisayardan silindi." : "Test kayıtlarınız burada duruyor:\n" + left, true);
                Show("Done", 0, "Kapat", Window.Close, null, null);
            }
            else
            {
                DoneText("Kaldırılamadı", error.Message, false);
                Show("Done", 0, "Yeniden dene", Remove, "Kapat", Window.Close);
            }
        });
    }

    void Run(Action work, Action<Exception> finished)
    {
        busy = true;
        Get<Button>("Exit").IsEnabled = false;
        Thread worker = new Thread(delegate()
        {
            Exception error = null;
            try { work(); }
            catch (Exception ex) { error = ex; }
            Window.Dispatcher.BeginInvoke((Action)delegate { busy = false; Get<Button>("Exit").IsEnabled = true; finished(error); });
        });
        worker.SetApartmentState(ApartmentState.STA); // kısayol COM nesnesi için
        worker.IsBackground = true;
        worker.Start();
    }

    /// good: true yeşil onay, false kırmızı çarpı, null soru.
    void DoneText(string title, string text, bool? good)
    {
        Get<TextBlock>("DoneTitle").Text = title;
        Get<TextBlock>("DoneLead").Text = text;
        System.Windows.Shapes.Path mark = Get<System.Windows.Shapes.Path>("DoneMark");
        mark.Data = Geometry.Parse(good == true ? "M18,29 L25,36 L39,21" : good == false ? "M20,20 L36,36 M36,20 L20,36" : "M28,17 L28,31 M28,39 L28,39.1");
        mark.Stroke = Paint(good == true ? "#24683A" : good == false ? "#B01C1C" : "#8A5400");
        Get<Ellipse>("DoneCircle").Fill = Paint(good == true ? "#E6F2E8" : good == false ? "#F9EDD8" : "#FDF1D6");
    }

    void DrawSteps(int current)
    {
        StackPanel list = Get<StackPanel>("Steps");
        list.Children.Clear();
        for (int i = 0; i < StepNames.Length; i++)
        {
            bool done = i < current || i == StepNames.Length - 1 && i == current, now = i == current;
            Grid dot = new Grid { Width = 26, Height = 26 };
            dot.Children.Add(new Ellipse { Fill = Paint(done ? "#24683A" : now ? "#5A3E2B" : "#FFFEF9") });
            dot.Children.Add(new TextBlock
            {
                Text = done ? "\uE73E" : (i + 1).ToString(), FontFamily = new FontFamily(done ? "Segoe MDL2 Assets" : "Segoe UI"), FontSize = 12,
                Foreground = Paint(done || now ? "#FFFFFF" : "#735743"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 7) };
            row.Children.Add(dot);
            row.Children.Add(new TextBlock
            {
                Text = StepNames[i], Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                FontWeight = now ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Paint(now ? "#5A3E2B" : "#735743")
            });
            list.Children.Add(row);
        }
    }

    static Brush Paint(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }
}
