using System.Collections.ObjectModel;
using ARSS.Core.Directories;
using ARSS.Core.Feeds;
using ARSS.Core.Infrastructure;
using ARSS.Core.Storage;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Provider;
using Windows.System;

namespace ARSS.Pages;

public sealed partial class SubscriptionManagerPage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private readonly LatestRequestGate _requestGate = new();
    private readonly List<ManagedSubscriptionView> _subscriptions = [];
    private SubscriptionKind _kind;
    private bool _loaded;
    private bool _busy;

    public SubscriptionManagerPage()
    {
        InitializeComponent();
        ListFocus.Configure(CurrentSubscriptionList);
        UpdateActionAvailability();
    }

    public ObservableCollection<ManagedSubscriptionView> VisibleSubscriptions { get; } = [];

    public ObservableCollection<DirectoryEntryView> DirectoryResults { get; } = [];

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _kind = e.Parameter is SubscriptionKind kind
            ? kind
            : throw new InvalidOperationException("The subscription manager requires a subscription kind.");
        SetDefaultButton.Visibility = _kind == SubscriptionKind.Rss ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = Strings.Get(_kind == SubscriptionKind.Rss
            ? "RssManagerTitle"
            : "PodcastManagerTitle");
        DirectoryHeader.Text = Strings.Get(_kind == SubscriptionKind.Rss
            ? "RssDirectoryHeader"
            : "PodcastDirectoryHeader");
        DirectoryNote.Text = Strings.Get(_kind == SubscriptionKind.Rss
            ? "RssDirectoryNote"
            : "PodcastDirectoryNote");
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        SetBusy(true);
        StatusText.Text = Strings.Get("LoadingSubscriptions");
        Control? focusTarget = FilterBox;
        try
        {
            var values = await _services.LoadSubscriptionsWithDefaultsAsync();
            _subscriptions.Clear();
            _subscriptions.AddRange(values
                .Where(item => item.Kind == _kind)
                .Select(item => new ManagedSubscriptionView(item)));
            ApplyFilter();
            StatusText.Text = Strings.Format("LoadedSubscriptions", _subscriptions.Count);
            if (VisibleSubscriptions.Count > 0)
            {
                CurrentSubscriptionList.SelectedIndex = 0;
                focusTarget = CurrentSubscriptionList;
            }
            else
            {
                focusTarget = FilterBox;
            }
        }
        catch (Exception error)
        {
            StatusText.Text = Strings.Format("SubscriptionLoadFailed", error.Message);
        }
        finally
        {
            SetBusy(false);
            QueueFocus(focusTarget);
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => _requestGate.Cancel();

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
        if (_loaded && !_busy)
        {
            StatusText.Text = Strings.Format("FilteredSubscriptions", VisibleSubscriptions.Count);
        }
    }

    private void ApplyFilter()
    {
        var selectedId = (CurrentSubscriptionList.SelectedItem as ManagedSubscriptionView)?.Model.Id;
        var defaultUrl = _services.SettingsStore.Load().DefaultRssFeedUrl;
        for (var index = 0; index < _subscriptions.Count; index++)
        {
            var model = _subscriptions[index].Model;
            var defaultLabel = FeedPresentationPolicy.IsDefault(model, defaultUrl) ? Strings.Get("FeedParityDefaultMarker") : null;
            var displayTitle = defaultLabel is null ? model.Title : $"{model.Title}, {defaultLabel}";
            if (_subscriptions[index].DisplayTitle != displayTitle)
                _subscriptions[index] = new ManagedSubscriptionView(model, defaultLabel);
        }
        var filtered = _subscriptions.Where(item =>
            DirectorySearch.Matches(FilterBox.Text, item.Title, item.Url));
        VisibleSubscriptions.Clear();
        foreach (var item in filtered)
        {
            VisibleSubscriptions.Add(item);
        }

        if (selectedId is Guid id)
        {
            CurrentSubscriptionList.SelectedItem = VisibleSubscriptions.FirstOrDefault(item => item.Model.Id == id);
        }

        UpdateActionAvailability();
    }

    private async void AddManualButton_Click(object sender, RoutedEventArgs e)
    {
        var title = new TextBox
        {
            Header = Strings.Get("OptionalFeedTitleLabel"),
            MaxLength = OpmlCodec.MaximumTitleCodePoints,
        };
        var url = new TextBox
        {
            Header = Strings.Get("FeedUrlLabel"),
            PlaceholderText = "https://",
            MaxLength = OpmlCodec.MaximumUrlCodePoints,
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(title);
        content.Children.Add(url);
        var validation = DialogValidationText();
        content.Children.Add(validation);
        Uri? address = null;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.Get(_kind == SubscriptionKind.Rss
                ? "AddRssDialogTitle"
                : "AddPodcastDialogTitle"),
            Content = content,
            PrimaryButtonText = Strings.Get("Add"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Opened += (_, _) => title.Focus(FocusState.Programmatic);
        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.Primary ||
                TryCreateWebUri(url.Text, out address!))
            {
                return;
            }

            args.Cancel = true;
            validation.Text = Strings.Get("InvalidFeedAddress");
            validation.Visibility = Visibility.Visible;
            url.Focus(FocusState.Programmatic);
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await AddSubscriptionAsync(title.Text, address!);
    }

    private async void RenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentSubscriptionList.SelectedItem is not ManagedSubscriptionView selected)
        {
            StatusText.Text = Strings.Get("NoSelection");
            return;
        }

        var title = new TextBox
        {
            Header = Strings.Get("FeedTitleLabel"),
            Text = selected.Title,
            MaxLength = OpmlCodec.MaximumTitleCodePoints,
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(title);
        var validation = DialogValidationText();
        content.Children.Add(validation);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.Get("RenameSubscriptionDialogTitle"),
            Content = content,
            PrimaryButtonText = Strings.Get("Rename"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Opened += (_, _) =>
        {
            title.Focus(FocusState.Programmatic);
            title.SelectAll();
        };
        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.Primary || title.Text.Trim().Length > 0)
            {
                return;
            }

            args.Cancel = true;
            validation.Text = Strings.Get("InvalidSubscriptionTitle");
            validation.Visibility = Visibility.Visible;
            title.Focus(FocusState.Programmatic);
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var updatedTitle = title.Text.Trim();
        var index = _subscriptions.IndexOf(selected);
        var updated = new ManagedSubscriptionView(selected.Model with { Title = updatedTitle });
        _subscriptions[index] = updated;
        SetBusy(true);
        try
        {
            await SaveAsync();
            ApplyFilter();
            CurrentSubscriptionList.SelectedItem = VisibleSubscriptions.FirstOrDefault(item => item.Model.Id == updated.Model.Id);
            StatusText.Text = Strings.Format("SubscriptionRenamed", updated.Title);
        }
        catch (Exception error)
        {
            _subscriptions[index] = selected;
            ApplyFilter();
            StatusText.Text = Strings.Format("SubscriptionSaveFailed", error.Message);
        }
        finally
        {
            SetBusy(false);
            QueueFocus(CurrentSubscriptionList);
        }
    }

    private async void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentSubscriptionList.SelectedItem is not ManagedSubscriptionView selected)
        {
            StatusText.Text = Strings.Get("NoSelection");
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.Get("RemoveSubscriptionDialogTitle"),
            Content = Strings.Format("RemoveSubscriptionQuestion", selected.Title),
            PrimaryButtonText = Strings.Get("Remove"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var index = _subscriptions.IndexOf(selected);
        _subscriptions.RemoveAt(index);
        Control focusTarget = FilterBox;
        SetBusy(true);
        try
        {
            await SaveAsync();
            ApplyFilter();
            if (VisibleSubscriptions.Count > 0)
            {
                CurrentSubscriptionList.SelectedIndex = Math.Min(index, VisibleSubscriptions.Count - 1);
                focusTarget = CurrentSubscriptionList;
            }
            StatusText.Text = Strings.Format("SubscriptionRemovedNamed", selected.Title);
            ReconcileDefaultFeed();
        }
        catch (Exception error)
        {
            _subscriptions.Insert(index, selected);
            ApplyFilter();
            StatusText.Text = Strings.Format("SubscriptionSaveFailed", error.Message);
        }
        finally
        {
            SetBusy(false);
            QueueFocus(focusTarget);
        }
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        StorageFile? file;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".opml");
            picker.FileTypeFilter.Add(".xml");
            InitializePicker(picker);
            file = await picker.PickSingleFileAsync();
        }
        catch (Exception error)
        {
            StatusText.Text = Strings.Format("OpmlImportFailed", error.Message);
            return;
        }

        if (file is null)
        {
            return;
        }

        SetBusy(true);
        Control? focusTarget = null;
        StatusText.Text = Strings.Get("ImportingOpml");
        try
        {
            await using var stream = await file.OpenStreamForReadAsync();
            var imported = OpmlCodec.Read(stream, _kind);
            var knownUrls = _subscriptions
                .Select(item => item.Model.Url.AbsoluteUri.TrimEnd('/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var knownIds = _subscriptions
                .Select(item => item.Model.Id)
                .ToHashSet();
            var additions = new List<ManagedSubscriptionView>();
            foreach (var candidate in imported)
            {
                if (!knownUrls.Add(candidate.Url.AbsoluteUri.TrimEnd('/')))
                {
                    continue;
                }

                var unique = knownIds.Add(candidate.Id)
                    ? candidate
                    : FeedSubscription.Create(candidate.Title, candidate.Url.AbsoluteUri, _kind);
                knownIds.Add(unique.Id);
                additions.Add(new ManagedSubscriptionView(unique));
            }

            if (additions.Count == 0)
            {
                StatusText.Text = Strings.Get("NoNewOpmlSubscriptions");
                return;
            }

            _subscriptions.AddRange(additions);
            try
            {
                await SaveAsync();
            }
            catch
            {
                foreach (var addition in additions)
                {
                    _subscriptions.Remove(addition);
                }
                throw;
            }

            FilterBox.Text = string.Empty;
            ApplyFilter();
            CurrentSubscriptionList.SelectedItem = VisibleSubscriptions.First(
                item => item.Model.Id == additions[0].Model.Id);
            focusTarget = CurrentSubscriptionList;
            StatusText.Text = Strings.Format("OpmlImported", additions.Count);
        }
        catch (Exception error)
        {
            StatusText.Text = Strings.Format("OpmlImportFailed", error.Message);
        }
        finally
        {
            SetBusy(false);
            QueueFocus(focusTarget);
        }
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        StorageFile? file;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = _kind == SubscriptionKind.Rss
                    ? "ARSS-RSS"
                    : "ARSS-Podcasts",
            };
            picker.FileTypeChoices.Add(
                Strings.Get("OpmlFileType"),
                new List<string> { ".opml" });
            InitializePicker(picker);
            file = await picker.PickSaveFileAsync();
        }
        catch (Exception error)
        {
            StatusText.Text = Strings.Format("OpmlExportFailed", error.Message);
            return;
        }

        if (file is null)
        {
            return;
        }

        SetBusy(true);
        StatusText.Text = Strings.Get("ExportingOpml");
        try
        {
            CachedFileManager.DeferUpdates(file);
            await using (var stream = await file.OpenStreamForWriteAsync())
            {
                stream.SetLength(0);
                OpmlCodec.Write(stream, _subscriptions.Select(item => item.Model), _kind);
                await stream.FlushAsync();
            }

            var update = await CachedFileManager.CompleteUpdatesAsync(file);
            StatusText.Text = update == FileUpdateStatus.Complete
                ? Strings.Format("OpmlExported", file.Name)
                : Strings.Get("OpmlExportIncomplete");
        }
        catch (Exception error)
        {
            StatusText.Text = Strings.Format("OpmlExportFailed", error.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void SearchDirectoryButton_Click(object sender, RoutedEventArgs e) =>
        await SearchDirectoryAsync();

    private async Task SearchDirectoryAsync()
    {
        var query = DirectoryQueryBox.Text.Trim();
        if (query.Length == 0)
        {
            StatusText.Text = Strings.Get("EnterDirectoryQuery");
            DirectoryQueryBox.Focus(FocusState.Programmatic);
            return;
        }

        using var request = _requestGate.Begin();
        SetBusy(true);
        Control? focusTarget = null;
        DirectoryResults.Clear();
        StatusText.Text = Strings.Format("SearchingDirectory", query);
        try
        {
            var results = _kind == SubscriptionKind.Rss
                ? _services.RssDirectory.Search(query)
                : await _services.PodcastDirectory.SearchAsync(query, cancellationToken: request.Token);
            if (!request.IsCurrent)
            {
                return;
            }

            foreach (var result in results)
            {
                DirectoryResults.Add(new DirectoryEntryView(result));
            }

            StatusText.Text = DirectoryResults.Count == 0
                ? Strings.Get("NoDirectoryResults")
                : Strings.Format("DirectoryResultsFound", DirectoryResults.Count);
            if (DirectoryResults.Count > 0)
            {
                DirectoryResultList.SelectedIndex = 0;
                focusTarget = DirectoryResultList;
            }
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            // A later search or navigation replaced this request.
        }
        catch (Exception error)
        {
            if (request.IsCurrent)
            {
                StatusText.Text = Strings.Format("DirectorySearchFailed", error.Message);
            }
        }
        finally
        {
            if (request.IsCurrent)
            {
                SetBusy(false);
                QueueFocus(focusTarget);
            }
        }
    }

    private async void AddDirectoryResultButton_Click(object sender, RoutedEventArgs e)
    {
        if (DirectoryResultList.SelectedItem is not DirectoryEntryView selected)
        {
            StatusText.Text = Strings.Get("NoDirectorySelection");
            return;
        }

        await AddSubscriptionAsync(selected.Entry.Title, selected.Entry.Url);
    }

    private async Task AddSubscriptionAsync(string requestedTitle, Uri address)
    {
        if (_subscriptions.Any(item => SameFeed(item.Model.Url, address)))
        {
            StatusText.Text = Strings.Get("SubscriptionAlreadyExists");
            return;
        }

        using var request = _requestGate.Begin();
        SetBusy(true);
        Control? focusTarget = null;
        StatusText.Text = Strings.Format("ValidatingFeed", address.Host);
        try
        {
            var parsed = await _services.FeedClient.FetchAsync(address, request.Token);
            if (!request.IsCurrent)
            {
                return;
            }

            var title = requestedTitle.Trim();
            if (title.Length == 0)
            {
                title = parsed.Title.Trim();
            }
            if (title.Length == 0)
            {
                title = address.Host;
            }

            var subscription = FeedSubscription.Create(title, address.AbsoluteUri, _kind);
            var added = new ManagedSubscriptionView(subscription);
            _subscriptions.Add(added);
            try
            {
                await SaveAsync();
            }
            catch
            {
                _subscriptions.Remove(added);
                throw;
            }

            ApplyFilter();
            FilterBox.Text = string.Empty;
            ApplyFilter();
            CurrentSubscriptionList.SelectedItem = VisibleSubscriptions.First(item => item.Model.Id == subscription.Id);
            focusTarget = CurrentSubscriptionList;
            StatusText.Text = Strings.Format("SubscriptionAdded", title);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            // A later operation or navigation replaced this request.
        }
        catch (Exception error)
        {
            if (request.IsCurrent)
            {
                StatusText.Text = Strings.Format("FeedValidationFailed", error.Message);
            }
        }
        finally
        {
            if (request.IsCurrent)
            {
                SetBusy(false);
                QueueFocus(focusTarget);
            }
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        var all = await _services.Subscriptions.LoadAsync(cancellationToken);
        await _services.Subscriptions.SaveAsync(
            all.Where(item => item.Kind != _kind)
                .Concat(_subscriptions.Select(item => item.Model)),
            cancellationToken);
    }

    private void DirectoryQueryBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            SearchDirectoryButton_Click(sender, e);
        }
    }

    private void DirectoryResultList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            AddDirectoryResultButton_Click(sender, e);
        }
    }

    private void CurrentSubscriptionList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Delete:
                e.Handled = true;
                RemoveButton_Click(sender, e);
                break;
            case VirtualKey.F2:
                e.Handled = true;
                RenameButton_Click(sender, e);
                break;
        }
    }

    private void CurrentSubscriptionList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateActionAvailability();

    private void DirectoryResultList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateActionAvailability();

    private void SetBusy(bool value)
    {
        _busy = value;
        AddManualButton.IsEnabled = !value;
        FilterBox.IsEnabled = !value;
        CurrentSubscriptionList.IsEnabled = !value;
        ImportButton.IsEnabled = !value;
        DirectoryQueryBox.IsEnabled = !value;
        SearchDirectoryButton.IsEnabled = !value;
        DirectoryResultList.IsEnabled = !value;
        UpdateActionAvailability();
    }

    private void UpdateActionAvailability()
    {
        var subscriptionSelected = CurrentSubscriptionList.SelectedItem is ManagedSubscriptionView;
        RenameButton.IsEnabled = !_busy && subscriptionSelected;
        RemoveButton.IsEnabled = !_busy && subscriptionSelected;
        SetDefaultButton.IsEnabled = !_busy && subscriptionSelected && _kind == SubscriptionKind.Rss;
        CopyFeedUrlButton.IsEnabled = !_busy && subscriptionSelected;
        OpenFeedUrlButton.IsEnabled = !_busy && subscriptionSelected;
        ExportButton.IsEnabled = !_busy && _subscriptions.Count > 0;
        AddDirectoryResultButton.IsEnabled =
            !_busy && DirectoryResultList.SelectedItem is DirectoryEntryView;
    }

    private static TextBlock DialogValidationText()
    {
        var result = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Assertive);
        return result;
    }

    private void QueueFocus(Control? target)
    {
        if (target is null)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            target.StartBringIntoView();
            if (target is not ListView list || list.SelectedItem is not { } selected)
            {
                target.Focus(FocusState.Programmatic);
                return;
            }

            list.ScrollIntoView(selected, ScrollIntoViewAlignment.Leading);
            DispatcherQueue.TryEnqueue(() =>
            {
                var focusTarget = list.ContainerFromItem(selected) as Control ?? list;
                focusTarget.StartBringIntoView();
                focusTarget.Focus(FocusState.Programmatic);
            });
        });
    }

    private static bool TryCreateWebUri(string value, out Uri address)
    {
        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var candidate) &&
            (candidate.Scheme == Uri.UriSchemeHttp || candidate.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrWhiteSpace(candidate.Host) &&
            string.IsNullOrEmpty(candidate.UserInfo))
        {
            address = candidate;
            return true;
        }

        address = null!;
        return false;
    }

    private static bool SameFeed(Uri left, Uri right) =>
        left.AbsoluteUri.TrimEnd('/').Equals(
            right.AbsoluteUri.TrimEnd('/'),
            StringComparison.OrdinalIgnoreCase);

    private static void InitializePicker(object picker)
    {
        var window = ((App)Application.Current).MainWindow;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
    }
}

public sealed class ManagedSubscriptionView : IAccessibleListItem
{
    public ManagedSubscriptionView(FeedSubscription model, string? defaultLabel = null)
    {
        Model = model;
        Title = model.Title;
        Url = model.Url.AbsoluteUri;
        DisplayTitle = defaultLabel is null ? Title : $"{Title}, {defaultLabel}";
        AccessibleName = $"{DisplayTitle}, {Url}";
    }

    internal FeedSubscription Model { get; }

    public string Title { get; }

    public string DisplayTitle { get; }

    public string Url { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}

public sealed class DirectoryEntryView
{
    public DirectoryEntryView(DirectoryEntry entry)
    {
        Entry = entry;
        Title = entry.Title;
        Details = string.IsNullOrWhiteSpace(entry.Detail)
            ? entry.Url.AbsoluteUri
            : $"{entry.Detail}, {entry.Url.AbsoluteUri}";
        AccessibleName = $"{Title}, {Details}";
    }

    internal DirectoryEntry Entry { get; }

    public string Title { get; }

    public string Details { get; }

    public string AccessibleName { get; }
}
