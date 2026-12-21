// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using MiDesk.Services;

namespace MiDesk;

public partial class InviteWindow : Window
{
    public string TargetId { get; private set; } = "";
    public string Message { get; private set; } = "";
    public bool CopyConnectionInfo { get; private set; }

    private sealed record Entry(string Display, string Id)
    {
        public override string ToString() => Display;
    }

    private bool _loadingContacts;

    public InviteWindow(string? presetId = null)
    {
        InitializeComponent();
        LoadContacts();
        if (!string.IsNullOrWhiteSpace(presetId))
        {
            TargetBox.Text = presetId;
            var normalized = IdentityService.NormalizeId(presetId);
            for (var i = 0; i < ContactBox.Items.Count; i++)
            {
                if (ContactBox.Items[i] is Entry entry && entry.Id == normalized)
                {
                    _loadingContacts = true;
                    ContactBox.SelectedIndex = i;
                    _loadingContacts = false;
                    break;
                }
            }
        }
        Loaded += (_, _) =>
        {
            TargetBox.Focus();
            TargetBox.CaretIndex = TargetBox.Text.Length;
            MessageBox.CaretIndex = MessageBox.Text.Length;
        };
    }

    private void LoadContacts()
    {
        _loadingContacts = true;
        var items = new List<Entry> { new("— Escribir ID manualmente —", "") };
        var seen = new HashSet<string>();
        foreach (var contact in ConfigStore.LoadContacts().OrderByDescending(c => c.Favorite).ThenBy(c => c.Display))
        {
            var id = IdentityService.NormalizeId(contact.Id);
            if (id.Length == 0 || !seen.Add(id)) continue;
            items.Add(new Entry($"{contact.Display} — {MainWindow.FormatId(id)}", id));
        }
        foreach (var recent in ConfigStore.LoadRecents())
        {
            var id = IdentityService.NormalizeId(recent.Id);
            if (id.Length == 0 || !seen.Add(id)) continue;
            items.Add(new Entry($"{recent.Display} — {MainWindow.FormatId(id)} (reciente)", id));
        }
        ContactBox.ItemsSource = items;
        ContactBox.SelectedIndex = 0;
        _loadingContacts = false;
    }

    private void ContactBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingContacts) return;
        if (ContactBox.SelectedItem is Entry entry && entry.Id.Length > 0)
            TargetBox.Text = entry.Id;
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        var id = IdentityService.NormalizeId(TargetBox.Text);
        if (!IdentityService.IsValidId(id))
        {
            ErrorText.Text = LocalizationService.T("ID no válido: introduzca el ID numérico del equipo (6-12 dígitos).");
            TargetBox.Focus();
            return;
        }
        if (id == ConfigStore.Config.Id)
        {
            ErrorText.Text = LocalizationService.T("No puede invitarse a sí mismo.");
            TargetBox.Focus();
            return;
        }

        TargetId = id;
        var text = MessageBox.Text.Trim();
        Message = text.Length == 0 ? "¿Puedes conectarte a mi equipo?" : text;
        DialogResult = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        CopyConnectionInfo = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
