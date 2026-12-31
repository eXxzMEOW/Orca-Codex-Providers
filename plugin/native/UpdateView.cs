using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class MenuView
{
    private CancellationTokenSource updates;
    private ReleaseInfo selectedRelease;
    private StackPanel releaseRows;
    private Button install;
    internal Releases.Request Download;
    internal bool InUpdates { get { return Get<StackPanel>("Updates").Visibility == Visibility.Visible; } }

    private void InitUpdates()
    {
        releaseRows = Get<StackPanel>("ReleaseRows");
        install = Get<Button>("Install");
        Get<Button>("OpenUpdates").ToolTip = "Обновления плагина · v" + Releases.Current;
        Get<TextBlock>("VersionInfo").Text = "Установлена v" + Releases.Current + "   ·   GitHub Releases";
        Get<Button>("OpenUpdates").Click += delegate { Page("updates"); };
        install.Click += delegate { InstallSelected(); };
        Download = null;
    }

    private void Status(string text, bool error = false)
    {
        var block = Get<TextBlock>("UpdateNotice");
        block.Text = text;
        block.Foreground = Ink(error ? "Problem" : "Muted");
        Remeasure(releaseRows);
    }

    private void StopUpdates()
    {
        if (updates == null) return;
        updates.Cancel(); updates.Dispose(); updates = null;
        Refresh.IsEnabled = releaseRows.IsEnabled = install.IsEnabled = true;
    }

    private void SelectRelease(ReleaseInfo release)
    {
        selectedRelease = release;
        foreach (Button button in releaseRows.Children)
            button.Background = button.DataContext == release ? Ink("Active") : Brushes.Transparent;
        Show(install,release != null);
        if (release == null) return;
        install.Content = "Обновить до " + release.Number;
        Status("Загрузим установщик с GitHub, сверим SHA-256 и обновим плагин в этом профиле Orca.");
    }

    private Button ReleaseRow(ReleaseInfo release)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = release.tag_name, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0,0,6,0) });
        var label = new TextBlock { Text = release.Label, Foreground = Ink(release.CanInstall ? "Accent" : "Muted"), FontSize = 12 };
        Grid.SetColumn(label,1); grid.Children.Add(label);
        var row = new Button { DataContext = release, Content = grid, Height = 36, IsEnabled = release.CanInstall, ToolTip = release.tag_name };
        AutomationProperties.SetName(row,release.tag_name + ", " + release.Label);
        row.Click += delegate { SelectRelease(release); };
        return row;
    }

    private async void LoadReleases()
    {
        StopUpdates();
        var cancel = (updates = new CancellationTokenSource()).Token;
        releaseRows.Children.Clear(); SelectRelease(null);
        Refresh.IsEnabled = false;
        Status("Получаем список выпусков с GitHub…");
        try
        {
            var releases = await Releases.List(cancel, Download);
            if (cancel.IsCancellationRequested) return;
            foreach (var release in releases) releaseRows.Children.Add(ReleaseRow(release));
            SelectRelease(releases.FirstOrDefault(r => r.CanInstall));
            if (selectedRelease == null) Status(releases.Length == 0 ? "Выпусков пока нет." :
                releases.Any(r => r.Number > Releases.Current && !r.prerelease) ? "Для новой версии нет проверяемого установщика." : "Доступных обновлений нет.");
        }
        catch (Exception error)
        {
            if (!cancel.IsCancellationRequested) Status(error is ReleaseFailure ? error.Message : "Не удалось получить список. Проверьте сеть и нажмите F5.",true);
        }
        finally { if (!cancel.IsCancellationRequested) Refresh.IsEnabled = true; }
    }

    private async void InstallSelected()
    {
        var release = selectedRelease;
        if (!InUpdates || updates == null || !install.IsEnabled || release == null || !release.CanInstall) return;
        var cancel = updates.Token;
        install.IsEnabled = Refresh.IsEnabled = releaseRows.IsEnabled = false;
        Status("Загружаем " + release.tag_name + " и проверяем контрольную сумму…");
        try
        {
            var bytes = await Releases.Fetch(release,cancel,Download);
            if (cancel.IsCancellationRequested || !InUpdates || release != selectedRelease) return;
            Releases.Launch(release,bytes);
            close();
        }
        catch (Exception error)
        {
            if (cancel.IsCancellationRequested) return;
            Status(error is ReleaseFailure ? error.Message : "Не удалось скачать или запустить установщик. Обновите список и повторите.",true);
            install.IsEnabled = Refresh.IsEnabled = releaseRows.IsEnabled = true;
        }
    }
}
