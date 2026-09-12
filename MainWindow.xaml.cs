using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ARSS.Core.Monitoring;
using ARSS.Pages;
using ARSS.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace ARSS;

public sealed partial class MainWindow : Window
{
    private bool _focusPageAfterNavigation;
    private long _focusRequestId;

    public MainWindow()
    {
        InitializeComponent();
        NavView.DisplayModeChanged += NavView_DisplayModeChanged;
        ApplyNavigationDisplayMode();

        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        NavigatePrimary(typeof(RssPage));
    }

    private void NavView_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) =>
        ApplyNavigationDisplayMode();

    private void ApplyNavigationDisplayMode()
    {
        if (NavView is null) return;
        var expanded = NavView.DisplayMode == NavigationViewDisplayMode.Expanded;
        NavView.IsPaneToggleButtonVisible = !expanded;
        if (expanded) NavView.IsPaneOpen = true;
    }

    private void NavView_BackRequested(
        NavigationView sender,
        NavigationViewBackRequestedEventArgs args)
    {
        if (NavFrame.CanGoBack)
        {
            _focusPageAfterNavigation = true;
            NavFrame.GoBack();
        }
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        _focusPageAfterNavigation = true;
        if (args.IsSettingsInvoked)
        {
            NavigatePrimary(typeof(SettingsPage));
        }
        else if (args.InvokedItemContainer is NavigationViewItem item)
        {
            switch (item.Tag)
            {
                case "rss":
                    NavigatePrimary(typeof(RssPage));
                    break;
                case "podcasts":
                    NavigatePrimary(typeof(PodcastsPage));
                    break;
                case "guide":
                    NavigatePrimary(typeof(TvGuidePage));
                    break;
                default:
                    throw new InvalidOperationException($"Unknown navigation item tag: {item.Tag}");
            }
        }
    }

    private void NavigatePrimary(Type pageType, object? parameter = null)
    {
        ++_focusRequestId;
        var navigated = false;
        if (NavFrame.CurrentSourcePageType != pageType || parameter is not null)
        {
            navigated = NavFrame.Navigate(pageType, parameter);
        }

        NavFrame.BackStack.Clear();
        NavView.IsBackEnabled = false;

        // Navigating to an overview that is already visible does not raise
        // Frame.Navigated. Complete the pending focus request here so that it
        // cannot leak into a later, unrelated navigation.
        if (!navigated && _focusPageAfterNavigation)
        {
            _focusPageAfterNavigation = false;
            QueueFocusCurrentPage();
        }
    }

    internal void OpenNotificationTarget(NotificationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Kind)
        {
            case NotificationTargetKind.Podcast:
                NavigatePrimary(typeof(PodcastsPage), target);
                break;
            case NotificationTargetKind.RssOverview:
                _focusPageAfterNavigation = true;
                NavigatePrimary(typeof(RssPage));
                break;
            case NotificationTargetKind.PodcastOverview:
                _focusPageAfterNavigation = true;
                NavigatePrimary(typeof(PodcastsPage));
                break;
            default:
                throw new ArgumentException(
                    "This notification target cannot be opened inside ARSS.",
                    nameof(target));
        }
    }

    private void NavFrame_Navigated(object sender, NavigationEventArgs e)
    {
        NavView.IsBackEnabled = NavFrame.CanGoBack;
        NavView.SelectedItem = e.SourcePageType switch
        {
            var page when page == typeof(RssPage) => RssNavigationItem,
            var page when page == typeof(PodcastsPage) => PodcastsNavigationItem,
            var page when page == typeof(TvGuidePage) => GuideNavigationItem,
            var page when page == typeof(SettingsPage) => NavView.SettingsItem,
            _ => NavView.SelectedItem,
        };

        if (_focusPageAfterNavigation)
        {
            _focusPageAfterNavigation = false;
            QueueFocusCurrentPage();
        }
    }

    private void QueueFocusCurrentPage()
    {
        var requestId = ++_focusRequestId;
        if (NavFrame.Content is not FrameworkElement page)
        {
            return;
        }

        void QueueAfterLoaded()
        {
            // Finish the navigation event before focusing its content, but do
            // not wait an arbitrary timer that can overtake the user's next key.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (requestId == _focusRequestId && page.IsLoaded && ReferenceEquals(NavFrame.Content, page))
                {
                    _ = FocusCurrentPageSafelyAsync();
                }
            });
        }

        if (page.IsLoaded)
        {
            QueueAfterLoaded();
        }
        else
        {
            void PageLoaded(object sender, RoutedEventArgs args)
            {
                page.Loaded -= PageLoaded;
                QueueAfterLoaded();
            }

            page.Loaded += PageLoaded;
        }
    }

    internal void FocusInitialPage() => QueueFocusCurrentPage();

    internal void FocusPrimaryNavigation()
    {
        // Returning to the section menu changes focus, not the selected page.
        // In compact layouts open the pane before focusing its selected item.
        ++_focusRequestId;
        _focusPageAfterNavigation = false;
        NavView.IsPaneOpen = true;
        NavView.UpdateLayout();
        var selected = NavView.SelectedItem as NavigationViewItem ?? RssNavigationItem;
        selected.StartBringIntoView();
        selected.Focus(FocusState.Keyboard);
    }

    private async Task FocusCurrentPageAsync()
    {
        switch (NavFrame.Content)
        {
            case RssPage rssPage:
                await rssPage.FocusInitialControlAsync();
                break;
            case PodcastsPage podcastsPage:
                await podcastsPage.FocusInitialControlAsync();
                break;
            case SettingsPage settingsPage:
                await settingsPage.FocusInitialControlAsync();
                break;
        }
    }

    private async Task FocusCurrentPageSafelyAsync()
    {
        try
        {
            await FocusCurrentPageAsync();
        }
        catch (Exception exception)
        {
            // Focus is best effort during navigation and shutdown. Observe the
            // asynchronous failure so it cannot surface as an unhandled task.
            try
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Unable to focus the current page: {exception}");
            }
            catch
            {
                // Diagnostics must never make a focus failure fatal.
            }
        }
    }

    internal void RefreshNotificationStatus()
    {
        if (NavFrame.Content is SettingsPage settingsPage)
        {
            settingsPage.UpdateNotificationStatus();
        }
    }

    internal void ShowNotificationUnavailable()
    {
        ShowAccessibleError(
            Strings.Get("NotificationUnavailableTitle"),
            Strings.Get("NotificationUnavailableBody"));
    }

    internal void ShowAccessibleError(string title, string message)
    {
        // Reopening the live InfoBar makes repeated failures observable to
        // screen readers even when a previous message is still displayed.
        ActivationInfoBar.IsOpen = false;
        ActivationInfoBar.Title = title;
        ActivationInfoBar.Message = message;
        ActivationInfoBar.Severity = InfoBarSeverity.Error;
        ActivationInfoBar.IsOpen = true;
    }
}
