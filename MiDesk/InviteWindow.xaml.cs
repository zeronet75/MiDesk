using System.Windows;
using MiDesk.Services;

namespace MiDesk;

public partial class InviteWindow : Window
{
    public string TargetId { get; private set; } = "";
    public string Message { get; private set; } = "";
    public bool CopyConnectionInfo { get; private set; }

    public InviteWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            TargetBox.Focus();
            MessageBox.CaretIndex = MessageBox.Text.Length;
        };
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        var id = IdentityService.NormalizeId(TargetBox.Text);
        if (!IdentityService.IsValidId(id))
        {
            ErrorText.Text = "ID no válido: introduzca el ID numérico del equipo (6-12 dígitos).";
            TargetBox.Focus();
            return;
        }
        if (id == ConfigStore.Config.Id)
        {
            ErrorText.Text = "No puede invitarse a sí mismo.";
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
