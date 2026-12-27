using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Tek rapor: ekranda okunan metin ile kaydedilen PDF aynı içeriktir.</summary>
internal static class ReportPanel
{
    public static UIElement Build(string text, string fileName, Func<string, Task> save)
    {
        var status = ExpectedResultsPanel.Text("Okuduğunuz bu rapor, seçtiğiniz yere PDF olarak kaydedilir.", 13, false, Theme.Muted);
        status.VerticalAlignment = VerticalAlignment.Center;
        var show = Theme.Button("Klasörde göster", false);
        show.Visibility = Visibility.Collapsed;
        string? saved = null;
        show.Click += (_, _) => Process.Start("explorer.exe", $"/select,\"{saved}\"");
        var button = Theme.Button("Raporu kaydet", true);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                var path = await PickPathAsync(fileName);
                if (path is null) return;
                status.Text = "Rapor kaydediliyor…";
                await save(path);
                saved = path;
                status.Text = "Kaydedildi: " + path;
                status.Foreground = Theme.Brush(Theme.Good);
                show.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                status.Text = "Rapor kaydedilemedi. Başka bir klasör seçip yeniden deneyin. " + ex.Message;
                status.Foreground = Theme.Brush(Theme.Bad);
            }
            finally { button.IsEnabled = true; }
        };

        var actions = new Grid { ColumnSpacing = 16 };
        foreach (var child in new FrameworkElement[] { button, status, show })
        {
            Grid.SetColumn(child, actions.ColumnDefinitions.Count);
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = child == status ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            actions.Children.Add(child);
        }
        return Theme.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ExpectedResultsPanel.Text("Rapor", 16, true), actions,
                new Border
                {
                    Background = Theme.Brush(Theme.Inner), CornerRadius = new CornerRadius(8),
                    Child = new ScrollViewer { MaxHeight = 460, Content = Compose(text) }
                }
            }
        });
    }

    /// <summary>Boş satırdan sonra gelen ilk satır bölüm başlığıdır.</summary>
    private static TextBlock Compose(string text)
    {
        var block = ExpectedResultsPanel.Text("", 13, false);
        block.LineHeight = 21;
        block.Padding = new Thickness(16, 14, 16, 16);
        block.IsTextSelectionEnabled = true;
        bool heading = true;
        foreach (var line in text.ReplaceLineEndings("\n").TrimEnd().Split('\n'))
        {
            var run = new Run { Text = line };
            if (heading && line.Length > 0) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            heading = line.Length == 0;
            block.Inlines.Add(run);
            block.Inlines.Add(new LineBreak());
        }
        return block;
    }

    /// <summary>
    /// Windows'un "Farklı Kaydet" penceresi. WinUI seçicisi yönetici olarak açılınca çalışmadığı için
    /// klasik pencere kullanılır; kullanıcı vazgeçerse null döner.
    /// </summary>
    private static Task<string?> PickPathAsync(string fileName)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Shell);
        var done = new TaskCompletionSource<string?>();
        var thread = new Thread(() =>
        {
            const int capacity = 1024;
            var file = Marshal.AllocHGlobal(capacity * 2);
            try
            {
                var name = string.Concat(fileName.Split(Path.GetInvalidFileNameChars())) + ".pdf";
                Marshal.Copy((name + "\0").ToCharArray(), 0, file, name.Length + 1);
                var dialog = new OpenFileName
                {
                    Size = Marshal.SizeOf<OpenFileName>(), Owner = hwnd, Filter = "PDF dosyası (*.pdf)\0*.pdf\0\0", File = file, MaxFile = capacity,
                    InitialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Title = "Raporu nereye kaydedelim?",
                    DefaultExtension = "pdf", Flags = 0x2 | 0x8 | 0x800 | 0x80000 // üzerine yazmadan önce sor, klasör var olmalı
                };
                if (GetSaveFileName(ref dialog)) done.SetResult(Marshal.PtrToStringUni(file));
                else if (CommDlgExtendedError() is var error and not 0) done.SetException(new IOException($"Kaydetme penceresi açılamadı ({error})."));
                else done.SetResult(null);
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { Marshal.FreeHGlobal(file); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int Size;
        public IntPtr Owner, Instance;
        public string Filter;
        public string? CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public IntPtr File;
        public int MaxFile;
        public IntPtr FileTitle;
        public int MaxFileTitle;
        public string InitialDir, Title;
        public int Flags;
        public short FileOffset, FileExtension;
        public string DefaultExtension;
        public IntPtr CustomData, Hook, TemplateName, Reserved;
        public int ReservedInt, FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetSaveFileNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileName(ref OpenFileName dialog);

    [DllImport("comdlg32.dll")]
    private static extern int CommDlgExtendedError();
}
