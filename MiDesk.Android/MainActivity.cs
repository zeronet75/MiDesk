using Avalonia;
using Avalonia.Android;

namespace MiDesk.Droid;

[Activity(
    Label = "@string/app_name",
    Theme = "@style/MyTheme.NoActionBar",
    MainLauncher = true,
    ConfigurationChanges = global::Android.Content.PM.ConfigChanges.Orientation
        | global::Android.Content.PM.ConfigChanges.ScreenSize
        | global::Android.Content.PM.ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity<App>
{
    public static MainActivity? Current { get; private set; }

    /// <summary>Acción a ejecutar con el gesto Atrás (terminar la sesión remota).</summary>
    public new Action? BackRequested { get; set; }

#pragma warning disable CA1422 // OnBackPressed está obsoleto en Android 33+, pero Avalonia lo sigue usando y funciona
    public override void OnBackPressed()
    {
        if (BackRequested is { } action)
        {
            action();
            return;
        }
        base.OnBackPressed();
    }
#pragma warning restore CA1422

    /// <summary>Pide permiso de proyección de pantalla (diálogo del sistema).</summary>
    public void RequestScreenShare()
    {
        var manager = (global::Android.Media.Projection.MediaProjectionManager)GetSystemService(MediaProjectionService)!;
        StartActivityForResult(manager.CreateScreenCaptureIntent(), 1001);
    }

    public void StopScreenShare() =>
        StopService(new global::Android.Content.Intent(this, typeof(ScreenShareService)));

    public void OpenAccessibilitySettings() =>
        StartActivity(new global::Android.Content.Intent(global::Android.Provider.Settings.ActionAccessibilitySettings));

    /// <summary>
    /// Abre el ajuste «Acceso a todos los archivos», necesario para leer el fondo de
    /// pantalla del sistema (miniatura de «Sesiones recientes»). Si ya está, avisa.
    /// </summary>
    public void OpenWallpaperAccessSettings()
    {
        // «Acceso a todos los archivos» solo existe desde Android 11 (API 30).
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        if (global::Android.OS.Environment.IsExternalStorageManager)
        {
            global::Android.Widget.Toast.MakeText(this,
                global::MiDesk.Services.LocalizationService.T("El fondo del sistema ya se usa"),
                global::Android.Widget.ToastLength.Short)?.Show();
            return;
        }
        StartActivity(new global::Android.Content.Intent(
            global::Android.Provider.Settings.ActionManageAllFilesAccessPermission,
            global::Android.Net.Uri.Parse("package:" + PackageName)));
    }

    /// <summary>
    /// True si el servicio de accesibilidad de MiDesk está habilitado. MIUI lo
    /// desengancha al actualizar o reiniciar la app, así que conviene comprobarlo.
    /// </summary>
    public bool IsAccessibilityServiceEnabled()
    {
        var enabled = global::Android.Provider.Settings.Secure.GetString(
            ContentResolver, global::Android.Provider.Settings.Secure.EnabledAccessibilityServices) ?? "";
        return enabled.Contains(PackageName ?? "com.zerotools.midesk", StringComparison.OrdinalIgnoreCase)
               && enabled.Contains("Accessibility", StringComparison.OrdinalIgnoreCase);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, global::Android.Content.Intent? data)
    {
        if (requestCode == 1001 && resultCode == Result.Ok && data is not null)
        {
            var intent = new global::Android.Content.Intent(this, typeof(ScreenShareService));
            intent.PutExtra(ScreenShareService.ExtraResultCode, (int)resultCode);
            intent.PutExtra(ScreenShareService.ExtraData, data);
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                StartForegroundService(intent);
            else
                StartService(intent);
        }
        base.OnActivityResult(requestCode, resultCode, data);
    }

    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();

    /// <summary>Oculta o restaura las barras de estado y navegación.</summary>
    public void SetImmersive(bool on)
    {
        try
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
            var controller = Window!.InsetsController;
            if (controller is null) return;
            if (on)
            {
                controller.Hide(global::Android.Views.WindowInsets.Type.StatusBars()
                    | global::Android.Views.WindowInsets.Type.NavigationBars());
                controller.SystemBarsBehavior = 1; // BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
            else
            {
                controller.Show(global::Android.Views.WindowInsets.Type.StatusBars()
                    | global::Android.Views.WindowInsets.Type.NavigationBars());
            }
        }
        catch (Exception ex) { global::Android.Util.Log.Error("MiDesk", "SetImmersive: " + ex); }
    }
}
