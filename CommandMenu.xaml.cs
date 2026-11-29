using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PocketPlayer;

public partial class CommandMenu : Window
{
    internal sealed record Command(string Name, string Shortcut, string Keywords, Action Run);

    private readonly IReadOnlyList<Command> commands;
    internal Command SelectedCommand => Results.SelectedItem as Command;

    internal CommandMenu(IReadOnlyList<Command> commands)
    {
        this.commands = commands;
        InitializeComponent();
        FilterCommands(this, null);
        Loaded += (_, _) => Search.Focus();
    }

    private void FilterCommands(object sender, TextChangedEventArgs e)
    {
        if (Results == null || Run == null)
            return;

        var terms = Search.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var matches = commands.Where(command => terms.All(term =>
            command.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            command.Shortcut.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            command.Keywords.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        Results.ItemsSource = matches;
        Results.SelectedIndex = matches.Length == 0 ? -1 : 0;
        if (matches.Length > 0)
            Results.ScrollIntoView(matches[0]);
        EmptyResults.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateRunButton(object sender, SelectionChangedEventArgs e)
    {
        if (Run != null)
            Run.IsEnabled = SelectedCommand != null;
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !e.IsRepeat))
        {
            e.Handled = true;
            DialogResult = false;
        }
        else if (Search.IsKeyboardFocusWithin && (e.Key is Key.Up or Key.Down) && Results.Items.Count > 0)
        {
            e.Handled = true;
            int direction = e.Key == Key.Up ? -1 : 1;
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + direction, 0, Results.Items.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem);
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
                 (Search.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            RunSelectedCommand(sender, e);
        }
    }

    private void RunSelectedCommand(object sender, RoutedEventArgs e)
    {
        if (SelectedCommand != null)
            DialogResult = true;
    }

    private void RunClickedCommand(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Results, source) is ListBoxItem)
            RunSelectedCommand(sender, e);
    }
}
