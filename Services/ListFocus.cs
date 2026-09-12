using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace ARSS.Services;

internal static class ListFocus
{
    internal static void Configure(ListView list)
    {
        list.PreviewKeyDown += IgnoreRepeatedActivation;
        list.ContainerContentChanging += NameItemContainer;
    }

    internal static void ConfigureBackNavigation(ListView list, Action goBack)
    {
        // This is deliberately local to the feed lists, not a window accelerator:
        // Backspace in dialogs, search boxes or player controls keeps its meaning.
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != VirtualKey.Back || HasKeyboardModifiers() ||
                !IsNonEditingListFocus(list))
            {
                return;
            }

            // Consume before moving focus. Holding the key must not continue
            // from an article through its channel straight into the sidebar.
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown)
            {
                goBack();
            }
        };
    }

    private static bool HasKeyboardModifiers() =>
        IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Menu) ||
        IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.LeftWindows) ||
        IsKeyDown(VirtualKey.RightWindows);

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static bool IsNonEditingListFocus(ListView list)
    {
        for (var element = FocusManager.GetFocusedElement(list.XamlRoot) as DependencyObject;
             element is not null;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox)
            {
                return false;
            }

            if (ReferenceEquals(element, list))
            {
                return true;
            }
        }

        return false;
    }

    private static void NameItemContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            // A recycled row must never announce the previous channel's name.
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
        }
        else
        {
            SetItemName(args.ItemContainer, args.Item);
        }
    }

    private static void SetItemName(DependencyObject row, object item)
    {
        if (item is IAccessibleListItem accessible)
        {
            AutomationProperties.SetName(row, accessible.AccessibleName);
        }
    }

    private static void IgnoreRepeatedActivation(object sender, KeyRoutedEventArgs e)
    {
        // A held Enter can outlive navigation into another list. Ignore its
        // repeats before WinUI raises ItemClick there, but keep arrow repeats.
        if (e.Key is VirtualKey.Enter or VirtualKey.Space && e.KeyStatus.WasKeyDown)
        {
            e.Handled = true;
        }
    }

    internal static void SelectedOrFirst(ListView list)
    {
        // Focus the actual row, not just the ListView's outer control. Selection
        // is navigation state only; it must never open a feed or a media item.
        var selected = list.SelectedItem ?? (list.Items.Count > 0 ? list.Items[0] : null);
        if (selected is not null)
        {
            list.ScrollIntoView(selected);
            list.UpdateLayout();
            if (list.ContainerFromItem(selected) is ListViewItem row)
            {
                // Set the actual container name before selection can move focus
                // or cause a screen reader to query its automation peer.
                SetItemName(row, selected);
                list.SelectedItem = selected;
                if (row.Focus(FocusState.Keyboard))
                {
                    return;
                }
            }
        }

        list.StartBringIntoView();
        list.Focus(FocusState.Keyboard);
    }
}
