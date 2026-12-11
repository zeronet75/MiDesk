using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;
using WinForms = System.Windows.Forms;

namespace MiDesk;

public partial class AddressBookWindow : Window
{
    private List<Contact> _contacts;
    private Contact? _selected;
    private static readonly JsonSerializerOptions ExportOptions = new() { WriteIndented = true };

    public AddressBookWindow()
    {
        InitializeComponent();
        _contacts = ConfigStore.LoadContacts();
        ReloadList();
    }

    private void ReloadList()
    {
        ContactsList.Items.Clear();
        foreach (var c in _contacts.OrderByDescending(c => c.Favorite).ThenBy(c => c.Display))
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
            texts.Children.Add(new TextBlock
            {
                Text = $"{MainWindow.FormatId(c.Id)}   {c.Alias}",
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
        MacBox.Text = c.Mac;
        TagsBox.Text = c.Tags;
        FavoriteBox.IsChecked = c.Favorite;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        NameBox.Text = "";
        IdBox.Text = "";
        AliasBox.Text = "";
        MacBox.Text = "";
        TagsBox.Text = "";
        FavoriteBox.IsChecked = false;
        NameBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var id = new string(IdBox.Text.Where(char.IsDigit).ToArray());
        if (id.Length is < 6 or > 12)
        {
            MessageBox.Show(this, "El ID debe tener entre 6 y 12 dígitos.", "MiDesk");
            return;
        }

        if (_selected is null)
        {
            _selected = new Contact();
            _contacts.Add(_selected);
        }

        _selected.Name = NameBox.Text.Trim();
        _selected.Id = id;
        _selected.Alias = AliasBox.Text.Trim();
        _selected.Mac = MacBox.Text.Trim();
        _selected.Tags = TagsBox.Text.Trim();
        _selected.Favorite = FavoriteBox.IsChecked == true;

        ConfigStore.SaveContacts(_contacts);
        ReloadList();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (MessageBox.Show(this, $"¿Eliminar «{_selected.Display}»?", "MiDesk",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _contacts.Remove(_selected);
        _selected = null;
        ConfigStore.SaveContacts(_contacts);
        ReloadList();
        New_Click(sender, e);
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
            var json = JsonSerializer.Serialize(_contacts, ExportOptions);
            File.WriteAllText(dialog.FileName, json);
            MessageBox.Show(this, $"Exportados {_contacts.Count} contactos.", "MiDesk");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "MiDesk");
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
            _contacts = AddressBookService.Merge(_contacts, imported);
            ConfigStore.SaveContacts(_contacts);
            ReloadList();
            MessageBox.Show(this, $"Importados {imported.Count} contactos (fusionados por ID).", "MiDesk");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "MiDesk");
        }
    }

    private void Wake_Click(object sender, RoutedEventArgs e)
    {
        var mac = MacBox.Text.Trim();
        if (string.IsNullOrEmpty(mac))
        {
            MessageBox.Show(this, "El contacto no tiene dirección MAC.", "MiDesk");
            return;
        }

        try
        {
            WakeOnLan.Send(mac);
            MessageBox.Show(this, "Paquete mágico enviado a " + mac + ".", "MiDesk");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "MiDesk");
        }
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        var id = new string(IdBox.Text.Where(char.IsDigit).ToArray());
        if (id.Length is < 6 or > 12)
        {
            MessageBox.Show(this, "Introduzca un ID válido.", "MiDesk");
            return;
        }
        Close();
        _ = MainWindow.Instance?.ConnectAsync(id);
    }
}
