using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ZZZ.Configuration;
using ZZZ.ViewModels;
using ZZZ.Views;
using System.Collections.Specialized;
using System.ComponentModel;
using ZZZ.Services;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZZZ;

public partial class MainWindow : Window
{
    private readonly Dictionary<BrowserTabViewModel, BrowserTabView> _tabViews = [];
    private readonly DispatcherTimer _autoHideMonitorTimer;
    private BrowserTabViewModel? _splitTab;
    private BrowserTabViewModel? _findTab;
    private CancellationTokenSource? _addressSuggestionCancellation;
    private Point _tabDragStart;
    private BrowserTabViewModel? _draggedTab;
    private ListBox? _dragSourceList;
    private DateTime? _autoHideOutsideSinceUtc;
    private int _openToolbarMenus;
    private bool _isFullscreen;
    private bool _splitVertical;
    private bool _splitOrientationManuallySet;
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private WindowState _stateBeforeFullscreen;
    private WindowStyle _styleBeforeFullscreen;
    private ResizeMode _resizeBeforeFullscreen;
    private MainViewModel ViewModel => (MainViewModel)DataContext;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    public MainWindow()
    {
        InitializeComponent();
        _autoHideMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _autoHideMonitorTimer.Tick += AutoHideMonitorTimer_Tick;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel oldVm) { oldVm.PropertyChanged -= ViewModel_PropertyChanged; oldVm.Tabs.CollectionChanged -= Tabs_CollectionChanged; oldVm.Services.Browser.KeyRequested -= Browser_KeyRequested; }
            if (e.NewValue is MainViewModel newVm) { newVm.PropertyChanged += ViewModel_PropertyChanged; newVm.Tabs.CollectionChanged += Tabs_CollectionChanged; newVm.Services.Browser.KeyRequested += Browser_KeyRequested; ShowSelectedTab(newVm.SelectedTab); }
        };
        SizeChanged += Window_SizeChanged;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedTab)) ShowSelectedTab(ViewModel.SelectedTab);
    }

    private void Tabs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Move) return;
        var removed = e.Action == NotifyCollectionChangedAction.Reset
            ? _tabViews.Keys.Where(x => !ViewModel.Tabs.Contains(x)).ToArray()
            : e.OldItems?.Cast<BrowserTabViewModel>().ToArray() ?? [];
        foreach (var tab in removed)
        {
            _tabViews.Remove(tab);
            if (ReferenceEquals(_findTab, tab)) CloseFind();
            if (ReferenceEquals(_splitTab, tab)) CloseSplit();
        }
    }

    private void ShowSelectedTab(BrowserTabViewModel? tab)
    {
        if (tab is null) { TabContentHost.Content = null; return; }
        if (ReferenceEquals(tab, _splitTab)) CloseSplit();
        if (!_tabViews.TryGetValue(tab, out var view)) { view = new BrowserTabView { DataContext = tab }; _tabViews[tab] = view; }
        TabContentHost.Content = view;
    }

    private void TabsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: BrowserTabViewModel tab } || DataContext is not MainViewModel vm) return;
        vm.SelectedTab = tab;
        tab.Activate();
        ShowSelectedTab(tab);
    }

    private void TabsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (IsInsideTabCloseButton(e.OriginalSource as DependencyObject, list))
        {
            _draggedTab = null;
            _dragSourceList = null;
            return;
        }
        _dragSourceList = list;
        _tabDragStart = e.GetPosition(list);
        _draggedTab = FindTabContainer(list, e.OriginalSource as DependencyObject)?.DataContext as BrowserTabViewModel;
    }

    private void HorizontalTabsList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject host) return;
        var scrollViewer = FindVisualChild<ScrollViewer>(host);
        if (scrollViewer is null || scrollViewer.ScrollableWidth <= 0) return;
        var offset = scrollViewer.HorizontalOffset - e.Delta * 0.6;
        scrollViewer.ScrollToHorizontalOffset(Math.Max(0, Math.Min(scrollViewer.ScrollableWidth, offset)));
        e.Handled = true;
    }

    private void TabsList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Middle-click closes the tab under the pointer, matching mainstream
        // browser tab strips.
        if (e.ChangedButton != MouseButton.Middle || sender is not ListBox list) return;
        if (FindTabContainer(list, e.OriginalSource as DependencyObject)?.DataContext is not BrowserTabViewModel tab) return;
        ViewModel.CloseTabCommand.Execute(tab);
        e.Handled = true;
    }

    private void TabsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedTab is null) return;
        if (_dragSourceList is not { } list) return;
        var current = e.GetPosition(list);
        if (Math.Abs(current.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var tab = _draggedTab;
        _draggedTab = null;
        var container = list.ItemContainerGenerator.ContainerFromItem(tab) as ListBoxItem;
        if (container is not null) container.Opacity = 0.55;
        DragDrop.DoDragDrop(list, new DataObject(typeof(BrowserTabViewModel), tab), DragDropEffects.Move);
        if (container is not null) container.Opacity = 1;
        _dragSourceList = null;
    }

    private void TabsList_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not ListBox list || e.Data.GetData(typeof(BrowserTabViewModel)) is not BrowserTabViewModel tab)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = DragDropEffects.Move;
        var oldIndex = ViewModel.WorkspaceTabs.IndexOf(tab);
        var destination = GetTabDestination(list, e, tab);
        if (oldIndex >= 0 && destination >= 0 && oldIndex != destination)
        {
            ViewModel.Services.Tabs.MoveWithinWorkspace(tab, destination);
            AnimateTabReorder(list, oldIndex, destination);
        }
        e.Handled = true;
    }

    private void TabsList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(BrowserTabViewModel)) is not BrowserTabViewModel tab) return;
        if (sender is not ListBox list) return;
        var destination = GetTabDestination(list, e, tab);
        if (destination >= 0) ViewModel.Services.Tabs.MoveWithinWorkspace(tab, destination);
        ViewModel.SelectedTab = tab;
        e.Handled = true;
    }

    private int GetTabDestination(ListBox list, DragEventArgs e, BrowserTabViewModel tab)
    {
        var insertionIndex = ViewModel.WorkspaceTabs.Count;
        if (FindTabContainer(list, e.OriginalSource as DependencyObject) is { } targetContainer && targetContainer.DataContext is BrowserTabViewModel target)
        {
            insertionIndex = ViewModel.WorkspaceTabs.IndexOf(target);
            var pointer = e.GetPosition(targetContainer);
            var after = ReferenceEquals(list, VerticalTabsList) ? pointer.Y > targetContainer.ActualHeight / 2 : pointer.X > targetContainer.ActualWidth / 2;
            if (after) insertionIndex++;
        }
        var sourceIndex = ViewModel.WorkspaceTabs.IndexOf(tab);
        if (sourceIndex < 0) return -1;
        if (sourceIndex < insertionIndex) insertionIndex--;
        return Math.Max(0, Math.Min(insertionIndex, ViewModel.WorkspaceTabs.Count - 1));
    }

    private void AnimateTabReorder(ListBox list, int oldIndex, int newIndex)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var vertical = ReferenceEquals(list, VerticalTabsList);
            var first = Math.Min(oldIndex, newIndex);
            var last = Math.Max(oldIndex, newIndex);
            for (var index = first; index <= last; index++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item) continue;
                var distance = vertical ? Math.Max(1, item.ActualHeight) : Math.Max(1, item.ActualWidth);
                var from = index == newIndex ? (oldIndex - newIndex) * distance : oldIndex < newIndex ? distance : -distance;
                var transform = item.RenderTransform as TranslateTransform ?? new TranslateTransform();
                item.RenderTransform = transform;
                var animation = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(170))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                transform.BeginAnimation(vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty, animation, HandoffBehavior.SnapshotAndReplace);
            }
        }), System.Windows.Threading.DispatcherPriority.Render);
    }

    private static ListBoxItem? FindTabContainer(ListBox list, DependencyObject? source)
    {
        while (source is not null && !ReferenceEquals(source, list))
        {
            if (source is ListBoxItem item && ItemsControl.ItemsControlFromItemContainer(item) == list) return item;
            source = source is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private static bool IsInsideTabCloseButton(DependencyObject? source, DependencyObject stopAt)
    {
        while (source is not null && !ReferenceEquals(source, stopAt))
        {
            if (source is Button { Tag: string tag } && string.Equals(tag, "TabCloseButton", StringComparison.Ordinal)) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private void TabContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu }) UpdateTabContextMenu(menu);
    }

    private void TabStripContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu }) UpdateTabContextMenu(menu);
    }

    private void UpdateTabContextMenu(ContextMenu menu)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.ReopenClosedTabCommand.NotifyCanExecuteChanged();
        var reopenGesture = ShortcutRouter.GestureFor(vm.Services.Settings.Current, BrowserActionIds.ReopenClosedTab);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (string.Equals(item.Tag as string, BrowserActionIds.ReopenClosedTab, StringComparison.OrdinalIgnoreCase))
                item.InputGestureText = reopenGesture;
        }
    }

    private void AutoHideZone_MouseEnter(object sender, MouseEventArgs e)
    {
        if (DataContext is MainViewModel { IsAutoHideAddressBar: true, IsFullscreen: false })
            RevealAutoHideToolbar(focusAddress: false);
    }

    private void ToolbarRevealTrigger_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RevealAutoHideToolbar(focusAddress: true);
        e.Handled = true;
    }

    private void Toolbar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _autoHideOutsideSinceUtc = null;

    private void Toolbar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is MainViewModel { IsAutoHideAddressBar: true, IsAutoHideToolbarRevealed: true } && !_autoHideMonitorTimer.IsEnabled)
            _autoHideMonitorTimer.Start();
    }

    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is MainViewModel { IsAutoHideAddressBar: true, IsAutoHideToolbarRevealed: true } && !_autoHideMonitorTimer.IsEnabled)
            _autoHideMonitorTimer.Start();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel { IsAutoHideAddressBar: true, IsAutoHideToolbarRevealed: true } &&
            _openToolbarMenus == 0 && !AddressSuggestionsPopup.IsOpen && !WorkspacePopup.IsOpen)
            HideAutoHideToolbar();
    }

    private void RevealAutoHideToolbar(bool focusAddress)
    {
        if (DataContext is not MainViewModel vm || vm.IsFullscreen) return;
        if (vm.IsAutoHideAddressBar && vm.Services.Settings.Current.Ui.ShowToolbar)
        {
            _autoHideOutsideSinceUtc = null;
            if (!vm.IsAutoHideToolbarRevealed) vm.IsAutoHideToolbarRevealed = true;
            if (!_autoHideMonitorTimer.IsEnabled) _autoHideMonitorTimer.Start();
        }
        if (focusAddress && vm.Services.Settings.Current.Ui.ShowToolbar && vm.Services.Settings.Current.Ui.ShowAddressBar)
        {
            UpdateLayout();
            AddressBox.Focus();
            AddressBox.SelectAll();
        }
    }

    private void HideAutoHideToolbar()
    {
        _autoHideMonitorTimer.Stop();
        _autoHideOutsideSinceUtc = null;
        if (DataContext is MainViewModel vm && vm.IsAutoHideToolbarRevealed) vm.IsAutoHideToolbarRevealed = false;
    }

    private void AutoHideMonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.IsAutoHideAddressBar || !vm.IsAutoHideToolbarRevealed || vm.IsFullscreen)
        {
            _autoHideMonitorTimer.Stop();
            _autoHideOutsideSinceUtc = null;
            return;
        }
        if (ShouldKeepAutoHideToolbarOpen())
        {
            _autoHideOutsideSinceUtc = null;
            return;
        }
        _autoHideOutsideSinceUtc ??= DateTime.UtcNow;
        if ((DateTime.UtcNow - _autoHideOutsideSinceUtc.Value).TotalMilliseconds >= 380)
            HideAutoHideToolbar();
    }

    private bool ShouldKeepAutoHideToolbarOpen()
    {
        if (_openToolbarMenus > 0 || AddressSuggestionsPopup.IsOpen || WorkspacePopup.IsOpen) return true;
        if (AddressBox.IsKeyboardFocusWithin || Toolbar.IsKeyboardFocusWithin) return true;
        if (!GetCursorPos(out var cursor)) return false;
        var screenPoint = new Point(cursor.X, cursor.Y);
        return IsScreenPointInside(Toolbar, screenPoint, bottomPadding: 6) ||
               IsScreenPointInside(TabBar, screenPoint, bottomPadding: 2) ||
               IsScreenPointInside(ToolbarRevealTrigger, screenPoint, bottomPadding: 4);
    }

    private static bool IsScreenPointInside(FrameworkElement element, Point screenPoint, double bottomPadding = 0)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        try
        {
            var local = element.PointFromScreen(screenPoint);
            return local.X >= 0 && local.X <= element.ActualWidth && local.Y >= 0 && local.Y <= element.ActualHeight + bottomPadding;
        }
        catch { return false; }
    }

    private void TrackToolbarMenu(ContextMenu menu)
    {
        menu.Opened += (_, _) =>
        {
            _openToolbarMenus++;
            _autoHideOutsideSinceUtc = null;
        };
        menu.Closed += (_, _) =>
        {
            _openToolbarMenus = Math.Max(0, _openToolbarMenus - 1);
            if (DataContext is MainViewModel { IsAutoHideAddressBar: true, IsAutoHideToolbarRevealed: true } && !_autoHideMonitorTimer.IsEnabled)
                _autoHideMonitorTimer.Start();
        };
    }

    private void WorkspaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is UIElement target) WorkspacePopup.PlacementTarget = target;
        WorkspacePopup.IsOpen = true;
    }

    private void AddWorkspace_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CreateWorkspaceCommand.Execute(NewWorkspaceNameBox.Text);
        NewWorkspaceNameBox.Clear();
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (AddressSuggestionsPopup.IsOpen && e.Key is Key.Down or Key.Up)
        {
            var count = AddressSuggestionsList.Items.Count;
            if (count == 0) return;
            AddressSuggestionsList.SelectedIndex = e.Key == Key.Down
                ? Math.Min(count - 1, AddressSuggestionsList.SelectedIndex + 1)
                : AddressSuggestionsList.SelectedIndex < 0 ? count - 1 : Math.Max(0, AddressSuggestionsList.SelectedIndex - 1);
            AddressSuggestionsList.ScrollIntoView(AddressSuggestionsList.SelectedItem);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (AddressSuggestionsPopup.IsOpen)
            {
                CloseAddressSuggestions();
                e.Handled = true;
                return;
            }
            if (DataContext is MainViewModel { IsAutoHideAddressBar: true })
            {
                Keyboard.ClearFocus();
                HideAutoHideToolbar();
                e.Handled = true;
                return;
            }
        }
        if (e.Key != Key.Enter) return;
        if (AddressSuggestionsList.SelectedItem is AddressSuggestion selected)
        {
            ExecuteAddressSuggestion(selected);
            e.Handled = true;
            return;
        }
        CloseAddressSuggestions();
        ViewModel.SelectedTab?.NavigateAddress();
        Keyboard.ClearFocus();
        if (DataContext is MainViewModel { IsAutoHideAddressBar: true, IsAutoHideToolbarRevealed: true } && !_autoHideMonitorTimer.IsEnabled)
            _autoHideMonitorTimer.Start();
        e.Handled = true;
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e) => QueueAddressSuggestions();
    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => QueueAddressSuggestions();

    private async void QueueAddressSuggestions()
    {
        _addressSuggestionCancellation?.Cancel();
        _addressSuggestionCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _addressSuggestionCancellation = cancellation;
        if (!AddressBox.IsKeyboardFocused || DataContext is not MainViewModel vm || vm.SelectedTab?.IsPrivate == true)
        {
            CloseAddressSuggestions(cancelRequest: false);
            return;
        }

        var query = AddressBox.Text.Trim();
        var history = BuildHistorySuggestions(vm, query);
        ShowAddressSuggestions(history);
        if (query.Length < 2 || LooksLikeAddress(query)) return;

        try { await Task.Delay(180, cancellation.Token); }
        catch (OperationCanceledException) { return; }
        var settings = vm.Services.Settings.Current;
        var engine = settings.SearchEngines.FirstOrDefault(x => x.Id == settings.ActiveSearchEngineId) ?? settings.SearchEngines.FirstOrDefault();
        if (engine is null) return;
        var online = await SearchSuggestionService.GetAsync(engine, query, cancellation.Token);
        if (cancellation.IsCancellationRequested || !AddressBox.IsKeyboardFocused || !string.Equals(query, AddressBox.Text.Trim(), StringComparison.Ordinal)) return;
        var combined = history.Concat(online.Select(x => new AddressSuggestion
        {
            Value = x,
            Title = x,
            Subtitle = engine.Name,
            Kind = LocalizationService.Text("SearchSuggestion")
        })).GroupBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase).Select(x => x.First()).Take(8).ToArray();
        ShowAddressSuggestions(combined);
    }

    private static IReadOnlyList<AddressSuggestion> BuildHistorySuggestions(MainViewModel vm, string query)
    {
        return vm.Services.History.Items
            .Where(x => query.Length == 0 || x.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 || x.Url.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            .GroupBy(x => x.Url, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .Take(5)
            .Select(x => new AddressSuggestion
            {
                Value = x.Url,
                Title = string.IsNullOrWhiteSpace(x.Title) ? x.Url : x.Title,
                Subtitle = x.Url,
                Kind = LocalizationService.Text("History")
            }).ToArray();
    }

    private void ShowAddressSuggestions(IReadOnlyList<AddressSuggestion> suggestions)
    {
        var selectedValue = (AddressSuggestionsList.SelectedItem as AddressSuggestion)?.Value;
        AddressSuggestionsList.ItemsSource = suggestions;
        AddressSuggestionsList.SelectedItem = selectedValue is null
            ? null
            : suggestions.FirstOrDefault(x => string.Equals(x.Value, selectedValue, StringComparison.CurrentCultureIgnoreCase));
        AddressSuggestionsPopup.IsOpen = suggestions.Count > 0;
    }

    private void AddressSuggestionsList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (AddressSuggestionsList.SelectedItem is AddressSuggestion selected) ExecuteAddressSuggestion(selected);
    }

    private void ExecuteAddressSuggestion(AddressSuggestion suggestion)
    {
        CloseAddressSuggestions();
        ViewModel.SelectedTab?.NavigateText(suggestion.Value);
        Keyboard.ClearFocus();
    }

    private void CloseAddressSuggestions(bool cancelRequest = true)
    {
        AddressSuggestionsPopup.IsOpen = false;
        AddressSuggestionsList.ItemsSource = null;
        if (!cancelRequest) return;
        _addressSuggestionCancellation?.Cancel();
        _addressSuggestionCancellation?.Dispose();
        _addressSuggestionCancellation = null;
    }

    private static bool LooksLikeAddress(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out _)) return true;
        return !value.Any(char.IsWhiteSpace) && (value.Contains('.') || value.StartsWith("localhost", StringComparison.OrdinalIgnoreCase));
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (TryHandleShortcut(key, Keyboard.Modifiers, ViewModel.SelectedTab)) e.Handled = true;
    }

    private bool TryHandleShortcut(Key key, ModifierKeys modifiers, BrowserTabViewModel? target)
    {
        if (!ShortcutRouter.TryResolve(ViewModel.Services.Settings.Current, key, modifiers, out var actionId, out var tabNumber)) return false;
        _ = ExecuteActionAsync(actionId, target, tabNumber);
        return true;
    }

    private async void OpenLibrary()
    {
        await ViewModel.Services.EnsureBackgroundInitializedAsync();
        new LibraryWindow(ViewModel).ShowDialog();
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        var settings = ViewModel.Services.Settings.Current;
        var menu = new ContextMenu();
        foreach (var configured in settings.Menu.Where(x => x.Visible))
        {
            var definition = BrowserActionCatalog.Find(configured.ActionId);
            if (definition?.ShowInMenu != true) continue;
            if (definition.SeparatorBefore && menu.Items.Count > 0 && menu.Items[menu.Items.Count - 1] is not Separator) menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuAction(definition.Id));
        }
        menu.PlacementTarget = sender as UIElement ?? MenuButton;
        TrackToolbarMenu(menu);
        menu.IsOpen = true;
    }

    private MenuItem CreateMenuAction(string actionId)
    {
        var settings = ViewModel.Services.Settings.Current;
        if (actionId == BrowserActionIds.SplitScreen) return BuildSplitMenu();
        if (actionId == BrowserActionIds.Theme)
        {
            var theme = new MenuItem { Header = LocalizationService.Text("Theme") };
            theme.Items.Add(ThemeItem(AppearanceMode.System, "FollowSystem"));
            theme.Items.Add(ThemeItem(AppearanceMode.Light, "Light"));
            theme.Items.Add(ThemeItem(AppearanceMode.Dark, "Dark"));
            return theme;
        }
        if (actionId == BrowserActionIds.CompactMode)
        {
            var compact = new MenuItem
            {
                Header = LocalizationService.Text("CompactMode"), IsCheckable = true,
                IsChecked = settings.Ui.CompactMode,
                InputGestureText = ShortcutRouter.GestureFor(settings, actionId)
            };
            compact.Click += async (_, _) => await ExecuteActionAsync(actionId);
            return compact;
        }
        if (actionId == BrowserActionIds.AutoHideAddressBar)
        {
            var autoHide = new MenuItem
            {
                Header = LocalizationService.Text("AutoHideAddressBar"), IsCheckable = true,
                IsChecked = settings.Ui.AutoHideAddressBar,
                InputGestureText = ShortcutRouter.GestureFor(settings, actionId)
            };
            autoHide.Click += async (_, _) => await ExecuteActionAsync(actionId);
            return autoHide;
        }
        if (actionId == BrowserActionIds.Grayscale)
        {
            var grayscale = new MenuItem
            {
                Header = LocalizationService.Text("GrayscaleMode"), IsCheckable = true,
                IsChecked = settings.Ui.GrayscaleMode,
                InputGestureText = ShortcutRouter.GestureFor(settings, actionId)
            };
            grayscale.Click += async (_, _) => await ExecuteActionAsync(actionId);
            return grayscale;
        }
        var definition = BrowserActionCatalog.Find(actionId)!;
        var labelKey = actionId == BrowserActionIds.ReaderMode && ViewModel.SelectedTab?.IsReaderMode == true
            ? "ExitReadingMode" : definition.LabelKey;
        var item = Item(LocalizationService.Text(labelKey), async (_, _) => await ExecuteActionAsync(actionId),
            ShortcutRouter.GestureFor(settings, actionId));
        return item;
    }

    private async Task ExecuteActionAsync(string actionId, BrowserTabViewModel? target = null, int tabNumber = 0)
    {
        try
        {
            var tab = target ?? ViewModel.SelectedTab;
            var settings = ViewModel.Services.Settings.Current;
            switch (actionId)
            {
                case BrowserActionIds.NewTab: ViewModel.CreateTab(BrowserHome.GetHomeUrl(settings)); break;
                case BrowserActionIds.NewPrivateTab: ViewModel.CreateTab(BrowserHome.GetHomeUrl(settings), true); break;
                case BrowserActionIds.CloseTab when tab is not null: ViewModel.CloseTabCommand.Execute(tab); break;
                case BrowserActionIds.ReopenClosedTab: ViewModel.ReopenClosedTabCommand.Execute(null); break;
                case BrowserActionIds.FocusAddress: await RestoreChromeAsync(focusAddress: true, restoreAll: false); break;
                case BrowserActionIds.RestoreInterface: await RestoreChromeAsync(focusAddress: false, restoreAll: true); break;
                case BrowserActionIds.Reload: tab?.ReloadCommand.Execute(null); break;
                case BrowserActionIds.Back: tab?.BackCommand.Execute(null); break;
                case BrowserActionIds.Forward: tab?.ForwardCommand.Execute(null); break;
                case BrowserActionIds.Bookmark: ViewModel.AddBookmarkCommand.Execute(null); break;
                case BrowserActionIds.Library:
                    await ViewModel.Services.EnsureBackgroundInitializedAsync();
                    new LibraryWindow(ViewModel).ShowDialog();
                    break;
                case BrowserActionIds.Downloads: new DownloadsWindow(ViewModel.Services.Downloads).Show(); break;
                case BrowserActionIds.TaskManager: new TaskManagerWindow(ViewModel).Show(); break;
                case BrowserActionIds.SavePdf: await (tab?.SaveAsPdfAsync() ?? Task.CompletedTask); break;
                case BrowserActionIds.SaveMht: await (tab?.SaveAsMhtAsync() ?? Task.CompletedTask); break;
                case BrowserActionIds.Print: tab?.Print(); break;
                case BrowserActionIds.ReaderMode when tab is not null: await tab.ToggleReaderModeCommand.ExecuteAsync(null); break;
                case BrowserActionIds.Find: ShowFind(tab); break;
                case BrowserActionIds.NextTab: ViewModel.SelectAdjacentTab(1); break;
                case BrowserActionIds.PreviousTab: ViewModel.SelectAdjacentTab(-1); break;
                case BrowserActionIds.SelectTabNumber: ViewModel.SelectTabNumber(tabNumber); break;
                case BrowserActionIds.CloseSplit: if (_splitTab is not null) CloseSplit(); break;
                case BrowserActionIds.Fullscreen: ToggleFullscreen(); break;
                case BrowserActionIds.DeveloperTools: OpenDeveloperTools(); break;
                case BrowserActionIds.ClearData: await ClearBrowsingDataAsync(); break;
                case BrowserActionIds.CompactMode:
                    settings.Ui.CompactMode = !settings.Ui.CompactMode;
                    ViewModel.RefreshChromeLayout();
                    await ViewModel.Services.Settings.SaveAsync();
                    break;
                case BrowserActionIds.AutoHideAddressBar:
                    settings.Ui.AutoHideAddressBar = !settings.Ui.AutoHideAddressBar;
                    if (settings.Ui.AutoHideAddressBar) settings.Ui.ShowToolbar = true;
                    HideAutoHideToolbar();
                    ViewModel.RefreshChromeLayout();
                    await ViewModel.Services.Settings.SaveAsync();
                    break;
                case BrowserActionIds.Grayscale:
                    settings.Ui.GrayscaleMode = !settings.Ui.GrayscaleMode;
                    await ViewModel.Services.Settings.SaveAsync();
                    await ViewModel.ReapplySettingsAsync();
                    break;
                case BrowserActionIds.Settings: new SettingsWindow(ViewModel).ShowDialog(); break;
                case BrowserActionIds.Exit: Close(); break;
            }
        }
        catch { }
    }

    private async Task RestoreChromeAsync(bool focusAddress, bool restoreAll)
    {
        if (_isFullscreen) ToggleFullscreen();
        var ui = ViewModel.Services.Settings.Current.Ui;
        var settingsChanged = false;
        if (!ui.ShowToolbar) { ui.ShowToolbar = true; settingsChanged = true; }
        if (!ui.ShowAddressBar) { ui.ShowAddressBar = true; settingsChanged = true; }
        if (restoreAll)
        {
            if (!ui.ShowTabBar) { ui.ShowTabBar = true; settingsChanged = true; }
            if (ui.AutoHideAddressBar) { ui.AutoHideAddressBar = false; settingsChanged = true; }
        }
        if (restoreAll) HideAutoHideToolbar();
        ViewModel.RefreshChromeLayout();
        if (focusAddress) RevealAutoHideToolbar(focusAddress: true);
        if (!settingsChanged) return;
        try { await ViewModel.Services.Settings.SaveAsync(); }
        catch { /* Recovery must still work when the settings directory is read-only. */ }
    }

    private static MenuItem Item(string title, RoutedEventHandler handler, string gesture = "")
    {
        var item = new MenuItem { Header = title, InputGestureText = gesture };
        item.Click += handler;
        return item;
    }

    private void OpenDeveloperTools()
    {
        if (!ViewModel.Services.Settings.Current.Advanced.EnableDeveloperTools)
        {
            new SettingsWindow(ViewModel, showAdvanced: true).ShowDialog();
            return;
        }
        ViewModel.SelectedTab?.OpenDevToolsCommand.Execute(null);
    }

    private MenuItem ThemeItem(AppearanceMode mode, string labelKey)
    {
        var item = new MenuItem
        {
            Header = LocalizationService.Text(labelKey), IsCheckable = true,
            IsChecked = ViewModel.Services.Settings.Current.Appearance == mode
        };
        item.Click += async (_, _) =>
        {
            try
            {
                ViewModel.Services.Settings.Current.Appearance = mode;
                await ViewModel.Services.Settings.SaveAsync();
                await ViewModel.ReapplySettingsAsync();
            }
            catch { }
        };
        return item;
    }

    private async Task ClearBrowsingDataAsync()
    {
        var dialog = new ClearDataWindow(ViewModel.Services.Settings.Current.Privacy.ClearOnExitItems) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await ViewModel.Services.Privacy.ClearAsync(dialog.Selection);
        if (ViewModel.SelectedTab is { } tab) tab.Status = LocalizationService.Text("ClearComplete");
    }

    private async void ScriptsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.Services.EnsureBackgroundInitializedAsync();
            var menu = new ContextMenu { PlacementTarget = ScriptsButton };
            var tab = ViewModel.SelectedTab;
            var settings = ViewModel.Services.Settings.Current;
            if (!settings.Advanced.EnableUserScripts)
            {
                menu.Items.Add(new MenuItem { Header = LocalizationService.Text("UserScriptsDisabledHint"), IsEnabled = false });
            }
            else
            {
                var commands = tab?.UserScriptMenuCommands.ToArray() ?? [];
                if (commands.Length > 0)
                {
                    menu.Items.Add(new MenuItem { Header = LocalizationService.Text("ScriptCommands"), IsEnabled = false });
                    var multiScript = commands.Select(x => x.ScriptId).Distinct(StringComparer.Ordinal).Count() > 1;
                    foreach (var command in commands)
                    {
                        var label = multiScript && !string.IsNullOrWhiteSpace(command.ScriptName)
                            ? $"{command.ScriptName} · {command.Caption}"
                            : command.Caption;
                        var item = new MenuItem { Header = label };
                        item.Click += (_, _) => tab?.InvokeUserScriptCommand(command.CommandId);
                        menu.Items.Add(item);
                    }
                }

                var pageUrl = tab?.Url ?? string.Empty;
                var matchingScripts = string.IsNullOrWhiteSpace(pageUrl)
                    ? []
                    : ViewModel.Services.UserScripts.Items.Where(x => UserScriptMatcher.IsMatch(x, pageUrl)).ToArray();
                if (matchingScripts.Length > 0)
                {
                    if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                    menu.Items.Add(new MenuItem { Header = LocalizationService.Text("ActiveScriptsOnPage"), IsEnabled = false });
                    foreach (var script in matchingScripts)
                    {
                        var toggle = new MenuItem
                        {
                            Header = string.IsNullOrWhiteSpace(script.Name) ? script.Id : script.Name,
                            IsCheckable = true,
                            IsChecked = script.Enabled
                        };
                        toggle.Click += async (_, _) =>
                        {
                            try
                            {
                                script.Enabled = !script.Enabled;
                                await ViewModel.Services.UserScripts.SaveAsync(ViewModel.Services.UserScripts.Items.ToArray());
                                await ViewModel.ReapplySettingsAsync(reloadPages: true);
                            }
                            catch (Exception ex)
                            {
                                MessageBox.Show(this, ex.Message, LocalizationService.Text("Userscripts"), MessageBoxButton.OK, MessageBoxImage.Warning);
                            }
                        };
                        menu.Items.Add(toggle);
                    }
                }

                if (menu.Items.Count == 0)
                    menu.Items.Add(new MenuItem { Header = LocalizationService.Text("NoActiveScripts"), IsEnabled = false });
            }

            menu.Items.Add(new Separator());
            var manage = new MenuItem { Header = LocalizationService.Text("ManageUserscripts") };
            manage.Click += async (_, _) =>
            {
                try
                {
                    await ViewModel.Services.EnsureBackgroundInitializedAsync();
                    new LibraryWindow(ViewModel, initialTabIndex: 2).ShowDialog();
                }
                catch { }
            };
            menu.Items.Add(manage);
            TrackToolbarMenu(menu);
            menu.IsOpen = true;
        }
        catch { }
    }

    private void MediaButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MediaButton };
        var tab = ViewModel.SelectedTab;
        var playerPath = ViewModel.Services.Settings.Current.Advanced.ExternalPlayerPath;
        if (tab is not null && !string.IsNullOrWhiteSpace(playerPath) &&
            Uri.TryCreate(tab.Url, UriKind.Absolute, out var pageUri) &&
            (pageUri.Scheme == Uri.UriSchemeHttp || pageUri.Scheme == Uri.UriSchemeHttps))
        {
            var openPage = new MenuItem { Header = LocalizationService.Text("OpenPageExternal") };
            openPage.Click += (_, _) => OpenExternalPlayer(playerPath, tab.Url);
            menu.Items.Add(openPage);
            if (tab.MediaResources.Count > 0) menu.Items.Add(new Separator());
        }

        foreach (var media in tab?.MediaResources ?? [])
        {
            var item = new MenuItem { Header = media.ToString(), ToolTip = media.Url };
            item.Click += (_, _) => TrySetClipboardText(media.Url);
            if (!string.IsNullOrWhiteSpace(playerPath))
            {
                var open = new MenuItem { Header = LocalizationService.Text("OpenExternal") };
                open.Click += (_, _) => OpenExternalPlayer(playerPath, media.Url);
                item.Items.Add(open);
            }
            var copy = new MenuItem { Header = LocalizationService.Text("CopyUrl") };
            copy.Click += (_, _) => TrySetClipboardText(media.Url);
            item.Items.Add(copy);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = LocalizationService.Text("NoMediaDetected"), IsEnabled = false });
        TrackToolbarMenu(menu);
        menu.IsOpen = true;
    }

    private static void TrySetClipboardText(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }

    private void OpenExternalPlayer(string playerPath, string url)
    {
        if (ExternalPlayerLauncher.TryOpen(playerPath, url, out var error)) return;
        MessageBox.Show(this,
            string.Format(LocalizationService.Text("ExternalPlayerFailed"), error),
            LocalizationService.Text("ExternalPlayer"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_shutdownComplete) return;
        e.Cancel = true;
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        IsEnabled = false;
        _autoHideMonitorTimer.Stop();
        CloseAddressSuggestions();
        ViewModel.Services.Browser.BeginShutdown();
        await IgnoreShutdownError(ViewModel.FlushSessionJournalAsync);
        await IgnoreShutdownError(ViewModel.Services.Settings.SaveAsync);
        await IgnoreShutdownError(ViewModel.Services.PrepareForShutdownAsync);
        // Clear last, after navigation has stopped and background history loading
        // has settled, so nothing can recreate data after the privacy operation.
        await IgnoreShutdownError(ViewModel.Services.Privacy.ClearOnExitAsync);
        // Dispose every controller and wait for WebView2 child processes before
        // the window disappears. This gives portable drives a clear safe-eject
        // boundary instead of leaving Chromium file handles behind.
        await IgnoreShutdownError(ViewModel.Services.CompleteShutdownAsync);
        _shutdownComplete = true;
        Close();
    }

    private static async Task IgnoreShutdownError(Func<Task> operation)
    {
        try { await operation(); }
        catch { }
    }

    private MenuItem BuildSplitMenu()
    {
        var split = new MenuItem { Header = LocalizationService.Text("SplitScreen") };
        foreach (var tab in ViewModel.Tabs.Where(x => !ReferenceEquals(x, ViewModel.SelectedTab)))
        {
            var item = new MenuItem { Header = tab.Title, ToolTip = tab.Url, IsCheckable = true, IsChecked = ReferenceEquals(tab, _splitTab) };
            item.Click += (_, _) => OpenSplit(tab);
            split.Items.Add(item);
        }
        if (_splitTab is not null)
        {
            split.Items.Add(new Separator());
            split.Items.Add(Item(LocalizationService.Text("CloseSplit"), (_, _) => CloseSplit(), "Ctrl+Shift+W"));
        }
        if (split.Items.Count == 0)
        {
            split.Items.Add(Item(LocalizationService.Text("OpenNewSplit"), (_, _) =>
            {
                var primary = ViewModel.SelectedTab;
                ViewModel.CreateTab(BrowserHome.GetHomeUrl(ViewModel.Services.Settings.Current));
                var created = ViewModel.SelectedTab;
                ViewModel.SelectedTab = primary;
                if (created is not null) OpenSplit(created);
            }));
        }
        return split;
    }

    private void OpenSplit(BrowserTabViewModel tab)
    {
        _splitTab = tab;
        ViewModel.SelectedTab?.ResetZoom();
        tab.ResetZoom();
        if (!_tabViews.TryGetValue(tab, out var view)) { view = new BrowserTabView { DataContext = tab }; _tabViews[tab] = view; }
        SecondaryTabContentHost.Content = view;
        SplitBar.Visibility = Visibility.Visible;
        _splitOrientationManuallySet = false;
        _splitVertical = BrowserArea.ActualWidth < 1400;
        UpdateSplitLayout();
    }

    private void CloseSplit()
    {
        if (ReferenceEquals(_findTab, _splitTab)) CloseFind();
        _splitTab = null;
        SecondaryTabContentHost.Content = null;
        SplitBar.Visibility = Visibility.Collapsed;
        ResetSplitLayout();
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            _stateBeforeFullscreen = WindowState;
            _styleBeforeFullscreen = WindowStyle;
            _resizeBeforeFullscreen = ResizeMode;
            HideAutoHideToolbar();
            ViewModel.IsFullscreen = true;
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal; WindowStyle = _styleBeforeFullscreen; ResizeMode = _resizeBeforeFullscreen; WindowState = _stateBeforeFullscreen;
            ViewModel.IsFullscreen = false;
            ViewModel.RefreshChromeLayout();
        }
    }

    private void ShowFind(BrowserTabViewModel? target = null) { _findTab = target ?? ViewModel.SelectedTab; FindBar.Visibility = Visibility.Visible; FindBox.Focus(); FindBox.SelectAll(); }
    private void CloseFind() { FindBar.Visibility = Visibility.Collapsed; _findTab = null; }
    private void CloseFind_Click(object sender, RoutedEventArgs e) => CloseFind();
    private async void FindNext_Click(object sender, RoutedEventArgs e) => await ((_findTab ?? ViewModel.SelectedTab)?.FindAsync(FindBox.Text, false) ?? Task.CompletedTask);
    private async void FindPrevious_Click(object sender, RoutedEventArgs e) => await ((_findTab ?? ViewModel.SelectedTab)?.FindAsync(FindBox.Text, true) ?? Task.CompletedTask);
    private async void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseFind(); e.Handled = true; return; }
        if (e.Key == Key.Enter) { await ((_findTab ?? ViewModel.SelectedTab)?.FindAsync(FindBox.Text, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ?? Task.CompletedTask); e.Handled = true; }
    }

    private void Browser_KeyRequested(object? sender, BrowserKeyEventArgs e)
    {
        e.Handled = TryHandleShortcut(e.Key, e.Modifiers, e.Tab);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_splitTab is null || _splitOrientationManuallySet) return;
        var useVertical = BrowserArea.ActualWidth < 1400;
        if (useVertical != _splitVertical) { _splitVertical = useVertical; UpdateSplitLayout(); }
    }

    private void ToggleSplitOrientation_Click(object sender, RoutedEventArgs e)
    {
        _splitVertical = !_splitVertical;
        _splitOrientationManuallySet = true;
        UpdateSplitLayout();
    }

    private void UpdateSplitLayout()
    {
        if (_splitTab is null) return;
        if (_splitVertical)
        {
            PrimaryColumn.Width = new GridLength(1, GridUnitType.Star); SplitterColumn.Width = SecondaryColumn.Width = new GridLength(0);
            PrimaryRow.Height = SecondaryRow.Height = new GridLength(1, GridUnitType.Star); HorizontalSplitterRow.Height = new GridLength(5);
            Grid.SetRow(TabContentHost, 0); Grid.SetColumn(TabContentHost, 0); Grid.SetRowSpan(TabContentHost, 1); Grid.SetColumnSpan(TabContentHost, 3);
            Grid.SetRow(SecondaryTabContentHost, 2); Grid.SetColumn(SecondaryTabContentHost, 0); Grid.SetRowSpan(SecondaryTabContentHost, 1); Grid.SetColumnSpan(SecondaryTabContentHost, 3);
            SplitDivider.Visibility = Visibility.Collapsed; HorizontalSplitDivider.Visibility = Visibility.Visible;
            SplitOrientationButton.Content = "↔";
        }
        else
        {
            PrimaryColumn.Width = SecondaryColumn.Width = new GridLength(1, GridUnitType.Star); SplitterColumn.Width = new GridLength(5);
            PrimaryRow.Height = new GridLength(1, GridUnitType.Star); HorizontalSplitterRow.Height = SecondaryRow.Height = new GridLength(0);
            Grid.SetRow(TabContentHost, 0); Grid.SetColumn(TabContentHost, 0); Grid.SetRowSpan(TabContentHost, 3); Grid.SetColumnSpan(TabContentHost, 1);
            Grid.SetRow(SecondaryTabContentHost, 0); Grid.SetColumn(SecondaryTabContentHost, 2); Grid.SetRowSpan(SecondaryTabContentHost, 3); Grid.SetColumnSpan(SecondaryTabContentHost, 1);
            SplitDivider.Visibility = Visibility.Visible; HorizontalSplitDivider.Visibility = Visibility.Collapsed;
            SplitOrientationButton.Content = "↕";
        }
    }

    private void ResetSplitLayout()
    {
        PrimaryColumn.Width = new GridLength(1, GridUnitType.Star); SplitterColumn.Width = SecondaryColumn.Width = new GridLength(0);
        PrimaryRow.Height = new GridLength(1, GridUnitType.Star); HorizontalSplitterRow.Height = SecondaryRow.Height = new GridLength(0);
        Grid.SetRow(TabContentHost, 0); Grid.SetColumn(TabContentHost, 0); Grid.SetRowSpan(TabContentHost, 1); Grid.SetColumnSpan(TabContentHost, 1);
        Grid.SetRow(SecondaryTabContentHost, 0); Grid.SetColumn(SecondaryTabContentHost, 2); Grid.SetRowSpan(SecondaryTabContentHost, 1); Grid.SetColumnSpan(SecondaryTabContentHost, 1);
        SplitDivider.Visibility = HorizontalSplitDivider.Visibility = Visibility.Collapsed;
    }

    private void CloseSplit_Click(object sender, RoutedEventArgs e) => CloseSplit();
    private void PrimaryZoomOut_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedTab?.ZoomBy(-0.1);
    private void PrimaryZoomReset_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedTab?.ResetZoom();
    private void PrimaryZoomIn_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedTab?.ZoomBy(0.1);
    private void SecondaryZoomOut_Click(object sender, RoutedEventArgs e) => _splitTab?.ZoomBy(-0.1);
    private void SecondaryZoomReset_Click(object sender, RoutedEventArgs e) => _splitTab?.ResetZoom();
    private void SecondaryZoomIn_Click(object sender, RoutedEventArgs e) => _splitTab?.ZoomBy(0.1);

    private sealed class AddressSuggestion
    {
        public string Value { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
    }
}
