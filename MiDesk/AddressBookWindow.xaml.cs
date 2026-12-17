// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;
using WinForms = System.Windows.Forms;

namespace MiDesk;

public partial class AddressBookWindow : Window
{
    private List<Contact> _all;
    private Contact? _selected;
    private bool _refreshing;
    private static readonly JsonSerializerOptions ExportOptions = new() { WriteIndented = true };

    public AddressBookWindow()
    {
        InitializeComponent();
        _all = ConfigStore.LoadContacts();
        ReloadList();
    }

    private void ReloadList()
    {
        var selectedBook = BookFilter.SelectedItem as string ?? "Todas";
        var selectedTag = TagFilter.SelectedItem as string ?? "Todas";
        _refreshing = true;
        var books = new List<string> { "Todas" };
        books.AddRange(AddressBookService.Books(_all));
        BookFilter.ItemsSource = books;
        BookFilter.SelectedItem = books.Contains(selectedBook, StringComparer.OrdinalIgnoreCase)
            ? selectedBook
            : "Todas";

        var tags = new List<string> { "Todas" };
        tags.AddRange(AddressBookService.TagPaths(_all));
        TagFilter.ItemsSource = tags;
        TagFilter.SelectedItem = tags.Contains(selectedTag, StringComparer.OrdinalIgnoreCase)
            ? selectedTag
            : "Todas";
        _refreshing = false;

        ContactsList.Items.Clear();
        foreach (var c in AddressBookService.Filter(
                         _all, BookFilter.SelectedItem as string, FilterBox.Text, TagFilter.SelectedItem as string)
                     .OrderByDescending(c => c.Favorite).ThenBy(c => c.Display))
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock
            {
                Text = c.Favorite ? "★" : "▣",
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = c.Favorite
                    ? (System.Windows.Media.Brush)FindResource("Accent")
                    : (System.Windows.Media.Brush)FindResource("Muted")
            });
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = c.Display, FontWeight = FontWeights.SemiBold });
            var detail = $"{MainWindow.FormatId(c.Id)}   {c.Alias}";
            if (!string.IsNullOrWhiteSpace(c.Book)) detail += $"   [{c.Book}]";
            texts.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("Muted")
            });
            panel.Children.Add(texts);
            ContactsList.Items.Add(new ListBoxItem { Content = panel, Tag = c });
        }
    }

    private void ContactsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContactsList.SelectedItem is not ListBoxItem item || item.Tag is not Contact c) return;
        _selected = c;
        NameBox.Text = c.Name;
        IdBox.Text = c.Id;
        AliasBox.Text = c.Alias;
        BookBox.Text = c.Book;
        MacBox.Text = c.Mac;
        TagsBox.Text = c.Tags;
        FavoriteBox.IsChecked = c.Favorite;
        TrustedBox.IsChecked = c.Trusted;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        NameBox.Text = "";
        IdBox.Text = "";
        AliasBox.Text = "";
        BookBox.Text = BookFilter.SelectedItem as string is { } book && book != "Todas"
            ? book
            : "Personal";
        MacBox.Text = "";
        TagsBox.Text = "";
        FavoriteBox.IsChecked = false;
        TrustedBox.IsChecked = false;
        NameBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var id = new string(IdBox.Text.Where(char.IsDigit).ToArray());
        if (id.Length is < 6 or > 12)
        {
            Ui.Alert(this, "El ID debe tener entre 6 y 12 dígitos.", "MiDesk");
            return;
        }

        var isNew = _selected is null;
        var previousId = isNew ? "" : _selected!.Id;
        var previouslyTrusted = !isNew && _selected!.Trusted;

        if (_selected is null)
        {
            _selected = new Contact();
            _all.Add(_selected);
        }

        _selected.Name = NameBox.Text.Trim();
        _selected.Id = id;
        _selected.Alias = AliasBox.Text.Trim();
        _selected.Book = string.IsNullOrWhiteSpace(BookBox.Text) ? "Personal" : BookBox.Text.Trim();
        _selected.Mac = MacBox.Text.Trim();
        _selected.Tags = TagsBox.Text.Trim();
        _selected.Favorite = FavoriteBox.IsChecked == true;
        _selected.Trusted = TrustedBox.IsChecked == true;

        ConfigStore.SaveContacts(_all);
        foreach (var revokedId in AddressBookTrust.RevokedIds(previousId, previouslyTrusted,
                     _selected.Id, _selected.Trusted))
        {
            ConfigStore.SetTrusted(revokedId, false);
        }
        if (_selected.Trusted) ConfigStore.SetTrusted(_selected.Id, true);
        ReloadList();
    }

    private void Invite_Click(object sender, RoutedEventArgs e)
    {
        var id = new string(IdBox.Text.Where(char.IsDigit).ToArray());
        if (id.Length is < 6 or > 12)
        {
            Ui.Alert(this, "Introduzca un ID válido.", "MiDesk");
            return;
        }
        Close();
        _ = MainWindow.Instance?.InviteAsync(id);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (Ui.Alert(this, Ui.Format("¿Eliminar «{0}»?", _selected.Display), "MiDesk",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var deletedId = _selected.Id;
        _all.Remove(_selected);
        _selected = null;
        ConfigStore.SaveContacts(_all);
        if (!string.IsNullOrWhiteSpace(deletedId)) ConfigStore.SetTrusted(deletedId, false);
        ReloadList();
        New_Click(sender, e);
    }

    private void BookFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) ReloadList();
    }

    private void TagFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) ReloadList();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ReloadList();

    private void NewBook_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptWindow.Ask(this, "Nueva libreta", "Nombre de la libreta:");
        if (string.IsNullOrWhiteSpace(name)) return;

        var clean = name.Trim();
        _refreshing = true;
        var books = new List<string> { "Todas" };
        books.AddRange(AddressBookService.Books(_all));
        if (!books.Contains(clean, StringComparer.OrdinalIgnoreCase)) books.Add(clean);
        BookFilter.ItemsSource = books;
        BookFilter.SelectedItem = clean;
        var tags = new List<string> { "Todas" };
        tags.AddRange(AddressBookService.TagPaths(_all));
        TagFilter.ItemsSource = tags;
        TagFilter.SelectedItem = "Todas";
        _refreshing = false;
        BookBox.Text = clean;
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.SaveFileDialog
        {
            Title = "Exportar libreta",
            Filter = "JSON|*.json",
            FileName = "midesk-contactos.json"
        };
        if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;

        try
        {
            var json = JsonSerializer.Serialize(_all, ExportOptions);
            File.WriteAllText(dialog.FileName, json);
            Ui.Alert(this, Ui.Format("Exportados {0} contactos.", _all.Count), "MiDesk");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "MiDesk");
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.OpenFileDialog
        {
            Title = "Importar libreta",
            Filter = "JSON|*.json"
        };
        if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;

        try
        {
            var imported = JsonSerializer.Deserialize<List<Contact>>(File.ReadAllText(dialog.FileName))
                           ?? new List<Contact>();
            _all = AddressBookService.Merge(_all, imported);
            ConfigStore.SaveContacts(_all);
            ReloadList();
            Ui.Alert(this, Ui.Format("Importados {0} contactos (fusionados por ID).", imported.Count), "MiDesk");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "MiDesk");
        }
    }

    private void Wake_Click(object sender, RoutedEventArgs e)
    {
        var mac = MacBox.Text.Trim();
        if (string.IsNullOrEmpty(mac))
        {
            Ui.Alert(this, "El contacto no tiene dirección MAC.", "MiDesk");
            return;
        }

        try
        {
            WakeOnLan.Send(mac);
            Ui.Alert(this, LocalizationService.T("Paquete mágico enviado a ") + mac + ".", "MiDesk");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "MiDesk");
        }
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        var id = new string(IdBox.Text.Where(char.IsDigit).ToArray());
        if (id.Length is < 6 or > 12)
        {
            Ui.Alert(this, "Introduzca un ID válido.", "MiDesk");
            return;
        }
        Close();
        _ = MainWindow.Instance?.ConnectAsync(id);
    }
}

/// <summary>Calcula qué IDs pierden la confianza al guardar o eliminar un contacto.</summary>
internal static class AddressBookTrust
{
    public static IReadOnlyList<string> RevokedIds(string? previousId, bool previouslyTrusted,
        string? newId, bool nowTrusted)
    {
        var revoked = new List<string>();
        var oldNormalized = IdentityService.NormalizeId(previousId ?? "");
        var newNormalized = IdentityService.NormalizeId(newId ?? "");

        if (previouslyTrusted && oldNormalized.Length > 0 && oldNormalized != newNormalized)
            revoked.Add(previousId!);
        if (!nowTrusted && newNormalized.Length > 0)
            revoked.Add(newId!);

        return revoked;
    }
}
