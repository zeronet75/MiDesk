// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using MiDesk.Services;
using QRCoder;

namespace MiDesk;

/// <summary>Muestra el ID de este equipo como código QR para compartirlo.</summary>
public partial class QrWindow : Window
{
    public QrWindow()
    {
        InitializeComponent();
        var id = ConfigStore.Config.Id;
        IdText.Text = MainWindow.FormatId(id);
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(id, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            using (var stream = new MemoryStream(png))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();
            QrImage.Source = image;
        }
        catch (Exception ex)
        {
            Log.Write("QR: " + ex.Message);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ConfigStore.Config.Id);
        }
        catch (Exception ex)
        {
            Log.Write("Copiar ID: " + ex.Message);
        }
    }
}
