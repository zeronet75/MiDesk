// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using MiDesk.Services;

namespace MiDesk;

public partial class PasswordWindow : Window
{
    public enum Mode { Ask, Set }

    private readonly Mode _mode;
    public string Password { get; private set; } = "";

    public PasswordWindow() : this(Mode.Ask) { }

    public PasswordWindow(Mode mode)
    {
        InitializeComponent();
        _mode = mode;

        if (mode == Mode.Set)
        {
            TitleText.Text = LocalizationService.T("Cambiar la contraseña de este puesto de trabajo");
            HintText.Text = LocalizationService.T("Deje el campo vacío para quitar la contraseña de acceso no vigilado.");
            ConfirmPanel.Visibility = Visibility.Visible;
            OkButton.Content = LocalizationService.T("Guardar");
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == Mode.Ask)
        {
            Password = Box1.Password;
            DialogResult = true;
            return;
        }

        if (Box1.Password.Length is > 0 and < 4)
        {
            ErrorText.Text = LocalizationService.T("La contraseña debe tener al menos 4 caracteres.");
            return;
        }
        if (Box1.Password != Box2.Password)
        {
            ErrorText.Text = LocalizationService.T("Las contraseñas no coinciden.");
            return;
        }

        if (Box1.Password.Length == 0)
        {
            ConfigStore.Config.PasswordHash = "";
            ConfigStore.Config.Unattended = false;
        }
        else
        {
            IdentityService.SetPassword(ConfigStore.Config, Box1.Password);
        }
        ConfigStore.Save();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
