// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MiDesk.Services;

namespace MiDesk.Linux;

public sealed class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        var reject = new Button { Content = "Rechazar" };
        reject.Click += (_, _) => Close(false);
        var accept = new Button { Content = "Aceptar" };
        accept.Click += (_, _) => Close(true);
        buttons.Children.Add(reject);
        buttons.Children.Add(accept);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
    }
}

public sealed class InviteDialog : Window
{
    private readonly TextBox _target;
    private readonly TextBox _message;
    private readonly TextBlock _error;

    public string TargetId { get; private set; } = "";
    public string Message { get; private set; } = "";

    public InviteDialog(string? targetId = null)
    {
        Title = "Invitar";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "ID del equipo a invitar",
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4))
        });
        _target = new TextBox { Watermark = "ID numérico", Text = targetId ?? "" };
        panel.Children.Add(_target);
        panel.Children.Add(new TextBlock
        {
            Text = "Mensaje (opcional)",
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4))
        });
        _message = new TextBox
        {
            Text = "¿Puedes conectarte a mi equipo?",
            AcceptsReturn = true,
            Height = 80,
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(_message);
        _error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)) };
        panel.Children.Add(_error);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        var cancel = new Button { Content = "Cancelar" };
        cancel.Click += (_, _) => Close(false);
        var send = new Button { Content = "Enviar invitación" };
        send.Click += (_, _) =>
        {
            var id = IdentityService.NormalizeId(_target.Text ?? "");
            if (!IdentityService.IsValidId(id))
            {
                _error.Text = "ID no válido (6-12 dígitos).";
                return;
            }
            if (id == ConfigStore.Config.Id)
            {
                _error.Text = "No puede invitarse a sí mismo.";
                return;
            }
            TargetId = id;
            var text = (_message.Text ?? "").Trim();
            Message = text.Length == 0 ? "¿Puedes conectarte a mi equipo?" : text;
            Close(true);
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(send);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _target.Focus();
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
    }
}

public sealed class NewsWindow : Window
{
    public NewsWindow(IReadOnlyList<NewsItem> items)
    {
        Title = "Noticias";
        Width = 620;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "No hay noticias publicadas." });
        }
        foreach (var item in items)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontWeight = FontWeight.SemiBold,
                FontSize = 15
            });
            stack.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(item.Date))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.Date,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8))
                });
            }
            if (!string.IsNullOrWhiteSpace(item.Url))
            {
                var link = new Button { Content = "Abrir enlace" };
                var url = item.Url;
                link.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch { }
                };
                stack.Children.Add(link);
            }
            panel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x4A)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Child = stack
            });
        }
        Content = new ScrollViewer { Content = panel };
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
    }
}

public sealed class InvitationsWindow : Window
{
    private readonly StackPanel _list = new() { Margin = new Thickness(16), Spacing = 10 };

    public InvitationsWindow()
    {
        Title = "Invitaciones";
        Width = 620;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));
        Content = new ScrollViewer { Content = _list };
        LoadList();
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
    }

    private void LoadList()
    {
        _list.Children.Clear();
        var invitations = ConfigStore.LoadInvitations();
        if (invitations.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "No tiene invitaciones pendientes." });
            return;
        }

        foreach (var invitation in invitations)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(new TextBlock
            {
                Text = invitation.Display + (invitation.FromId.Length > 0
                    ? " · ID " + MainWindow.FormatId(invitation.FromId)
                    : ""),
                FontWeight = FontWeight.SemiBold
            });
            if (!string.IsNullOrWhiteSpace(invitation.Text))
                stack.Children.Add(new TextBlock { Text = invitation.Text, TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(new TextBlock
            {
                Text = invitation.ReceivedAt.ToString("dd/MM/yyyy HH:mm"),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8))
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var accept = new Button { Content = "Aceptar y conectar" };
            var copy = invitation;
            accept.Click += (_, _) =>
            {
                var items = ConfigStore.LoadInvitations();
                items.RemoveAll(i => i.Id == copy.Id);
                ConfigStore.SaveInvitations(items);
                Close(copy.FromId);
            };
            var remove = new Button { Content = "Eliminar" };
            remove.Click += (_, _) =>
            {
                var items = ConfigStore.LoadInvitations();
                items.RemoveAll(i => i.Id == copy.Id);
                ConfigStore.SaveInvitations(items);
                LoadList();
            };
            buttons.Children.Add(accept);
            buttons.Children.Add(remove);
            stack.Children.Add(buttons);

            _list.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x4A)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Child = stack
            });
        }
    }
}
