using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

[assembly: AssemblyTitle("Установка Codex Providers для Orca")]
[assembly: AssemblyDescription("Выбор провайдеров Codex в Orca для Windows")]
[assembly: AssemblyProduct("Codex Providers for Orca")]
[assembly: AssemblyVersion("2.2.1.0")]
[assembly: AssemblyFileVersion("2.2.1.0")]

namespace ProvidersSetup
{
    internal sealed class SetupWindow
    {
        internal readonly Window View;
        internal int ExitCode = 2;
        private OrcaHost host;
        private bool installing, done, locating;
        private readonly bool codex;
        private readonly string[] update;
        private readonly Button primary, cancel, browse;
        private readonly TextBlock step;

        private T Element<T>(string name) where T : FrameworkElement { return (T)View.FindName(name); }
        private void Visible(string name, bool show) { Element<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }
        private void Text(string name, string value) { Element<TextBlock>(name).Text = value; }
        private static Brush Color(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }

        internal SetupWindow(string[] args)
        {
            update = args;
            using (var stream = typeof(SetupWindow).Assembly.GetManifestResourceStream("Window.xaml"))
                View = (Window)XamlReader.Load(stream);
            primary = Element<Button>("Primary");
            cancel = Element<Button>("Cancel");
            browse = Element<Button>("Browse");
            step = Element<TextBlock>("Step");
            codex = OrcaHost.HasCodex();
            Text("Subtitle","Плагин для Orca  ·  Версия " + Package.Release);
            Text("CodexTitle", codex ? "Codex CLI найден" : "Codex CLI не найден");
            if (!codex) Text("CodexDetail","Плагин можно установить сейчас. Для работы меню понадобится Codex CLI, например из WinGet.");
            Visible("CodexDetail", !codex);
            Mark("CodexMark",codex);
            Visible("OrcaMark",false);
            primary.IsEnabled = browse.IsEnabled = false;
            View.MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 12);
            View.Loaded += delegate { Locate(); };
            browse.Click += delegate { Browse(); };
            cancel.Click += delegate { if (!installing) View.Close(); };
            primary.Click += delegate { if (done) View.Close(); else if (host == null) Browse(); else Begin(); };
            View.PreviewKeyDown += (sender,e) => { if (e.Key == Key.Escape && !installing) { e.Handled = true; View.Close(); } };
            View.Closing += (sender,e) => { if (installing) e.Cancel = true; };
        }

        private void Mark(string name, bool ok)
        {
            Grid mark = Element<Grid>(name);
            mark.Visibility = Visibility.Visible;
            ((Ellipse)mark.Children[0]).Fill = Color(ok ? "#D9F6ED" : "#FFF0C5");
            var icon = (System.Windows.Shapes.Path)mark.Children[1];
            icon.Stroke = Color(ok ? "#007B68" : "#985200");
            icon.Data = Geometry.Parse(ok ? "M 1.8,6 L 5,9.2 11.3,2.7" : "M 6.5,2 L 6.5,7 M 6.5,10 L 6.5,10.2");
        }

        private async void Locate()
        {
            if (locating) return;
            locating = true;
            OrcaHost found = null;
            try { found = await Task.Run(() => OrcaHost.Find()); }
            catch (Exception) { }
            locating = false;
            if (View.IsLoaded)
            {
                Present(found);
                if (update.Length > 0 && found != null) Begin();
            }
        }

        private void Present(OrcaHost found)
        {
            host = found;
            bool ok = host != null;
            Text("OrcaTitle",ok ? "Orca " + host.VersionText : "Orca не найдена");
            var path = Element<TextBlock>("OrcaPath");
            path.Text = ok ? host.DesktopExe : "Укажите Orca.exe в папке установленного приложения.";
            path.ToolTip = path.Text;
            path.TextWrapping = ok ? TextWrapping.NoWrap : TextWrapping.Wrap;
            Mark("OrcaMark",ok);
            browse.IsEnabled = true;
            Visible("Browse",ok);
            Visible("Notice",ok);
            Visible("Result",false);
            primary.IsEnabled = true;
            primary.Content = ok ? "Установить" : "Выбрать Orca.exe…";
        }

        private void Browse()
        {
            if (installing || done || locating) return;
            var picker = new OpenFileDialog { Title = "Укажите Orca.exe", Filter = "Приложение Orca|Orca.exe", CheckFileExists = true, Multiselect = false };
            if (host != null) picker.InitialDirectory = System.IO.Path.GetDirectoryName(host.DesktopExe);
            if (picker.ShowDialog(View) != true) return;
            var selected = OrcaHost.FromPath(picker.FileName);
            if (selected == null)
            {
                MessageBox.Show(View,"Не удалось найти настольную Orca и её командную строку в этой папке. Выберите Orca.exe из полной установки Orca для Windows.","Выбор приложения",MessageBoxButton.OK,MessageBoxImage.Information);
                return;
            }
            Present(selected);
        }

        private void Result(bool success, string heading, string message)
        {
            installing = false;
            done = success;
            ExitCode = success ? 0 : 1;
            View.Title = success ? "Codex Providers для Orca" : "Установка плагина для Orca";
            Visible("Activity",false);
            Element<ProgressBar>("Progress").IsIndeterminate = false;
            Visible("Result",true);
            Visible("Checks",!success);
            Visible("Notice",!success);
            Visible("Description",!success);
            Element<Border>("Result").Background = Color(success ? "#E7F8F1" : "#FFF4DF");
            Element<TextBlock>("Heading").Foreground = Color(success ? "#006550" : "#854300");
            Text("Heading",heading);
            Text("Details",message);
            primary.Content = success ? "Готово" : "Повторить";
            primary.IsEnabled = cancel.IsEnabled = browse.IsEnabled = true;
            Visible("Cancel",!success);
            primary.Focus();
        }

        private async void Begin()
        {
            if (installing || done || locating || host == null) return;
            installing = true;
            primary.IsEnabled = cancel.IsEnabled = browse.IsEnabled = false;
            Visible("Notice",false);
            Visible("Result",false);
            Visible("Activity",true);
            step.Text = "Подготовка к установке…";
            Element<ProgressBar>("Progress").IsIndeterminate = true;
            var engine = new Package(host, update => View.Dispatcher.Invoke(new Action(() => step.Text = update)));
            try
            {
                var heading = await Task.Run(() => engine.Install(update));
                Result(true,heading,update.Length > 0 ? "В текущем профиле Orca работает версия " + Package.Release + ". Настройки провайдеров сохранены. В разделе «Модели» можно настроить или приостановить проверку каталогов." : codex ?
                    "Откройте меню провайдера в левом нижнем углу Orca. Выбор действует для новых чатов. В разделе «Модели» можно изменить интервал проверки или поставить её на паузу." :
                    "Orca запустила плагин. Установите Codex CLI через WinGet, затем откройте меню «Codex ▾» в левом нижнем углу Orca и нажмите F5.");
            }
            catch (Exception ex)
            {
                string message = "Проверьте установку Orca и доступ к папке профиля Windows. Затем повторите попытку.";
                if (ex is SetupFailure) message = ex.Message;
                else if (ex is UnauthorizedAccessException || ex is IOException)
                    message = "Не удалось записать файлы плагина. Проверьте свободное место и доступ к папке профиля Windows.";
                else if (ex is Win32Exception) message = "Не удалось запустить командную строку Orca. Выберите Orca.exe из папки установленного приложения.";
                Result(false,"Не удалось завершить установку",message);
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 0 && (args.Length != 4 || args[0] != "--update" || args[1] != Package.Release ||
                String.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH")))) return 2;
            try
            {
                using (var mutex = new Mutex(false,@"Local\Orca.CodexProviders.Setup.v2"))
                {
                    bool taken;
                    try { taken = mutex.WaitOne(0); } catch (AbandonedMutexException) { taken = true; }
                    if (!taken)
                    {
                        MessageBox.Show("Окно установки уже открыто.","Codex Providers",MessageBoxButton.OK,MessageBoxImage.Information);
                        return 2;
                    }
                    try
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                        var setup = new SetupWindow(args);
                        app.Run(setup.View);
                        return setup.ExitCode;
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (Exception)
            {
                MessageBox.Show("Не удалось открыть установщик. Проверьте наличие .NET Framework 4.8 в Windows.","Codex Providers",MessageBoxButton.OK,MessageBoxImage.Warning);
                return 1;
            }
        }
    }
}
