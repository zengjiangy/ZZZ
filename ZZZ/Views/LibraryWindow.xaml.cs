using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Text.Json;
using ZZZ.Models;
using ZZZ.ViewModels;
using ZZZ.Services;

namespace ZZZ.Views;

public partial class LibraryWindow : Window
{
    private readonly MainViewModel _main;
    private readonly ObservableCollection<UserScript> _scripts;
    private readonly HashSet<string> _faviconLoads = new(StringComparer.OrdinalIgnoreCase);
    public LibraryWindow(MainViewModel main, int initialTabIndex = 0)
    {
        InitializeComponent();
        _main = main;
        Owner = Application.Current.MainWindow;
        RefreshBookmarkGroups();
        RefreshHistoryView();
        _scripts = new ObservableCollection<UserScript>(main.Services.UserScripts.Items.Select(Clone));
        ScriptsGrid.ItemsSource = _scripts;
        if (_scripts.Count > 0) ScriptsGrid.SelectedIndex = 0;
        if (initialTabIndex >= 0 && initialTabIndex < LibraryTabs.Items.Count) LibraryTabs.SelectedIndex = initialTabIndex;
    }
    private void OpenBookmark_Click(object sender, RoutedEventArgs e) { if (BookmarksGrid.SelectedItem is Bookmark b) { _main.CreateTab(b.Url); Close(); } }
    private void BookmarksGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => OpenBookmark_Click(sender, e);
    private async void RemoveBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarksGrid.SelectedItem is not Bookmark b) return;
        try { await _main.Services.Bookmarks.RemoveAsync(b); RefreshBookmarkGroups(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("Bookmarks"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private async void SaveBookmarks_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            BookmarksGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            BookmarksGrid.CommitEdit(DataGridEditingUnit.Row, true);
            foreach (var bookmark in _main.Services.Bookmarks.Items.Where(x => string.IsNullOrWhiteSpace(x.Title)))
                bookmark.Title = Uri.TryCreate(bookmark.Url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host) ? uri.Host : bookmark.Url;
            await _main.Services.Bookmarks.SaveAsync();
            RefreshBookmarkGroups();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("Bookmarks"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private async void ImportBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Bookmarks HTML|*.html;*.htm" };
        if (d.ShowDialog() != true) return;
        try { await _main.Services.Bookmarks.ImportHtmlAsync(d.FileName); RefreshBookmarkGroups(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("Bookmarks"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private async void ExportBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Filter = "HTML|*.html", FileName = "zzz-bookmarks.html" };
        if (d.ShowDialog() != true) return;
        try { await _main.Services.Bookmarks.ExportHtmlAsync(d.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("Bookmarks"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void OpenHistory_Click(object sender, RoutedEventArgs e) { if (HistoryGrid.SelectedItem is HistoryEntry h) { _main.CreateTab(h.Url); Close(); } }
    private void HistoryGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => OpenHistory_Click(sender, e);
    private async void RemoveHistory_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry h) return;
        try { await _main.Services.History.RemoveAsync(h); RefreshHistoryView(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("History"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ClearDataWindow(new ZZZ.Configuration.ClearDataSelection { History = true, Cache = false, Cookies = false }, true) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try { await _main.Services.History.ClearAsync(); RefreshHistoryView(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("History"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void NewScript_Click(object sender, RoutedEventArgs e) { var s = new UserScript { Name = "New script", Match = "*", Code = "// Runs after navigation\n" }; _scripts.Add(s); ScriptsGrid.SelectedItem = s; }
    private async void ImportScript_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Userscripts|*.user.js;*.js|All files|*.*" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var imported = await _main.Services.UserScripts.ImportAsync(dialog.FileName);
            var existing = _scripts.FirstOrDefault(x => x.Namespace == imported.Namespace && x.Name == imported.Name);
            if (existing is not null) _scripts.Remove(existing);
            var copy = Clone(imported);
            _scripts.Add(copy);
            ScriptsGrid.SelectedItem = copy;
            await _main.ReapplySettingsAsync(reloadPages: true);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, LocalizationService.Text("Userscripts"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void RemoveScript_Click(object sender, RoutedEventArgs e) { if (ScriptsGrid.SelectedItem is UserScript s && ConfirmSensitive("RemoveScript")) _scripts.Remove(s); }
    private async void SaveScripts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ScriptsGrid.CommitEdit();
            await _main.Services.UserScripts.SaveAsync(_scripts);
            await _main.ReapplySettingsAsync(reloadPages: true);
        }
        catch (Exception ex) { MessageBox.Show(this, LocalizationService.Text("ScriptSaveFailed") + Environment.NewLine + ex.Message, LocalizationService.Text("Userscripts"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void ScriptsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) { }
    private void BookmarkGroupFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshBookmarkView();
    private void BookmarkSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshBookmarkView();
    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistoryView();
    private void RefreshBookmarkGroups()
    {
        var selected = BookmarkGroupFilterBox.SelectedItem as string ?? LocalizationService.Text("AllGroups");
        var groups = new[] { LocalizationService.Text("AllGroups"), LocalizationService.Text("Ungrouped") }
            .Concat(_main.Services.Bookmarks.Items.Select(x => x.Group?.Trim() ?? string.Empty).Where(x => x.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(x => x))
            .ToArray();
        BookmarkGroupFilterBox.ItemsSource = groups;
        BookmarkGroupFilterBox.SelectedItem = groups.FirstOrDefault(x => string.Equals(x, selected, StringComparison.CurrentCultureIgnoreCase)) ?? groups[0];
        RefreshBookmarkView();
    }
    private void RefreshBookmarkView()
    {
        if (BookmarkGroupFilterBox.SelectedItem is not string selected) return;
        var all = LocalizationService.Text("AllGroups");
        var ungrouped = LocalizationService.Text("Ungrouped");
        var query = BookmarkSearchBox.Text.Trim();
        var byGroup = selected == all
            ? _main.Services.Bookmarks.Items
            : selected == ungrouped
                ? _main.Services.Bookmarks.Items.Where(x => string.IsNullOrWhiteSpace(x.Group)).ToArray()
                : _main.Services.Bookmarks.Items.Where(x => string.Equals(x.Group?.Trim(), selected, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        foreach (var bookmark in byGroup)
        {
            bookmark.Favicon ??= _main.Services.Favicons.GetCached(bookmark.Url);
            QueueFavicon(bookmark.Url, bookmark.Favicon);
        }
        BookmarksGrid.ItemsSource = query.Length == 0 ? byGroup : byGroup.Where(x => Matches(query, x.Title, x.Url, x.Group)).ToArray();
    }
    private void RefreshHistoryView()
    {
        var query = HistorySearchBox?.Text.Trim() ?? string.Empty;
        foreach (var entry in _main.Services.History.Items)
        {
            entry.Favicon ??= _main.Services.Favicons.GetCached(entry.Url);
            QueueFavicon(entry.Url, entry.Favicon);
        }
        HistoryGrid.ItemsSource = query.Length == 0
            ? _main.Services.History.Items
            : _main.Services.History.Items.Where(x => Matches(query, x.Title, x.Url, x.VisitedUtc.ToString("g"))).ToArray();
    }
    private void QueueFavicon(string url, System.Windows.Media.ImageSource? current)
    {
        if (current is not null) return;
        var origin = FaviconOrigin(url);
        if (origin.Length > 0 && _faviconLoads.Add(origin)) _ = HydrateFaviconAsync(url, origin);
    }
    private async Task HydrateFaviconAsync(string url, string origin)
    {
        var image = await _main.Services.Favicons.GetOrFetchAsync(url);
        if (image is null) return;
        foreach (var bookmark in _main.Services.Bookmarks.Items.Where(x => FaviconOrigin(x.Url) == origin).ToArray()) bookmark.Favicon = image;
        foreach (var entry in _main.Services.History.Items.Where(x => FaviconOrigin(x.Url) == origin).ToArray()) entry.Favicon = image;
    }
    private static string FaviconOrigin(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        ? uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant()
        : string.Empty;
    private static bool Matches(string query, params string?[] values) => values.Any(x => x is { Length: > 0 } && x.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
    private bool ConfirmSensitive(string operationKey)
    {
        var operation = LocalizationService.Text(operationKey);
        if (MessageBox.Show(this, string.Format(LocalizationService.Text("SensitiveConfirmFirst"), operation), operation, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
        return MessageBox.Show(this, string.Format(LocalizationService.Text("SensitiveConfirmFinal"), operation), operation, MessageBoxButton.YesNo, MessageBoxImage.Stop) == MessageBoxResult.Yes;
    }
    private static UserScript Clone(UserScript source) => JsonSerializer.Deserialize<UserScript>(JsonSerializer.Serialize(source)) ?? new UserScript();
}
