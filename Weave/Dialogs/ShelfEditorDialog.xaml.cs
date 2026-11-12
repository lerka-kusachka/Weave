using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Weave.Data;
using Weave.Services;

namespace Weave.Dialogs;

public enum ShelfEditorAction { None, Rename, Delete }

/// <summary>Отдельное окно управления полками; не изменяет базу напрямую.</summary>
public partial class ShelfEditorDialog : Window
{
    private bool _replacingEmoji;
    private bool _changingSelection;

    public ShelfEditorAction Action { get; private set; } = ShelfEditorAction.None;
    public Shelf? SelectedShelf { get; private set; }
    public string NewName { get; private set; } = "";

    public ShelfEditorDialog(IEnumerable<Shelf> shelves, long? selectedShelfId = null)
    {
        InitializeComponent();
        var items = shelves.ToList();
        ShelfChoices.ItemsSource = items;
        ShelfChoices.SelectedItem = items.FirstOrDefault(s => s.Id == selectedShelfId)
                                    ?? items.FirstOrDefault();
        SaveButton.IsEnabled = items.Count > 0;
        DeleteButton.IsEnabled = items.Count > 0;
        if (items.Count == 0)
        {
            ErrorText.Text = "Пока нет полок для редактирования. Сначала создайте полку.";
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void DialogHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ShelfChoices_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingSelection) return;
        if (ShelfChoices.SelectedItem is not Shelf shelf) return;
        _changingSelection = true;
        try
        {
            NameInput.Text = shelf.Name;
            NameInput.CaretIndex = NameInput.Text.Length;
            ErrorText.Visibility = Visibility.Collapsed;
        }
        finally { _changingSelection = false; }
    }

    private void NameInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_replacingEmoji || _changingSelection || NameInput.SelectionLength > 0) return;
        string original = NameInput.Text;
        string expanded = EmojiShortcuts.Expand(original);
        if (expanded == original) return;
        int caret = Math.Clamp(NameInput.CaretIndex, 0, original.Length);
        int nextCaret = EmojiShortcuts.Expand(original[..caret]).Length;
        _replacingEmoji = true;
        try
        {
            NameInput.Text = expanded;
            NameInput.CaretIndex = Math.Min(nextCaret, expanded.Length);
        }
        finally { _replacingEmoji = false; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ShelfChoices.SelectedItem is not Shelf shelf) return;
        var name = EmojiShortcuts.Expand(NameInput.Text).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorText.Text = "Введите название полки.";
            ErrorText.Visibility = Visibility.Visible;
            NameInput.Focus();
            return;
        }
        SelectedShelf = shelf;
        NewName = name;
        Action = ShelfEditorAction.Rename;
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ShelfChoices.SelectedItem is not Shelf shelf) return;
        SelectedShelf = shelf;
        Action = ShelfEditorAction.Delete;
        DialogResult = true; // подтверждение удаления выполняется в главном окне
    }
}
