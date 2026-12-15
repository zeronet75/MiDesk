# Avalonia.X11 parcheado (XDND directo)

Avalonia 11.3.23 no implementa XDND en su backend X11, por lo que arrastrar archivos
desde el escritorio a la ventana principal de `MiDesk.Linux` no generaba eventos de
drop. Este proyecto compila una `Avalonia.X11.dll` exacta para 11.3.23 (misma versión,
nombre y clave pública) desde las fuentes de Avalonia añadiendo un destino XDND.

## Fuentes

Se necesita el código fuente de Avalonia 11.3.23 en `AvaloniaSrc` (por defecto
`%USERPROFILE%\AppData\Local\Temp\opencode\avalonia-src`):

```powershell
git clone --depth 1 --branch 11.3.23 --filter=blob:none --sparse `
  https://github.com/AvaloniaUI/Avalonia.git "$env:USERPROFILE\AppData\Local\Temp\opencode\avalonia-src"
cd "$env:USERPROFILE\AppData\Local\Temp\opencode\avalonia-src"
git sparse-checkout set src/Avalonia.X11 src/Avalonia.Base build src/Shared src/tools/DevGenerators
```

## Parche

- `overrides/X11Window.Xdnd.cs`: destino XDND v5 en la ventana top-level (`XdndAware`,
  `XdndEnter/Position/Status/Leave/Drop/Finished`), conversión de coordenadas root a
  cliente con `XTranslateCoordinates`, y emisión de `RawDragEvent` con
  `DragDropDevice.Instance` para `DragEnter/DragOver/DragLeave/Drop`.
- `overrides/X11Window.cs`: llamadas mínimas a `InitializeXdnd`, despacho de
  `ClientMessage` XDND y reset en `Cleanup`.
- `overrides/ClipboardReadSession.cs`: selección y timestamp configurables para leer
  `XdndSelection`/`text/uri-list` (incluido INCR) y detectar denegaciones.

`MiDesk.Linux/MiDesk.Linux.csproj` copia automáticamente
`tools/avalonia-x11-patch/bin/Release/net8.0/Avalonia.X11.dll` sobre `PublishDir`
después de `dotnet publish`. Si no existe la DLL compilada, usa la copia reproducible
`tools/avalonia-x11-patch/prebuilt/Avalonia.X11.dll`; si faltan ambas, la publicación
falla con un error explícito.

## Compilar y publicar

```powershell
dotnet build tools\avalonia-x11-patch\Avalonia.X11.Patched.csproj -c Release -f net8.0
dotnet publish MiDesk.Linux\MiDesk.Linux.csproj -c Release -r linux-x64 --self-contained true -o publish\linux-client
```

Verificar que la DLL publicada coincide y conserva la identidad de ensamblado:

```powershell
Get-FileHash tools\avalonia-x11-patch\bin\Release\net8.0\Avalonia.X11.dll
Get-FileHash publish\linux-client\Avalonia.X11.dll
[Reflection.AssemblyName]::GetAssemblyName((Resolve-Path publish\linux-client\Avalonia.X11.dll).Path).FullName
# Avalonia.X11, Version=11.3.23.0, Culture=neutral, PublicKeyToken=c8d484a7012f9a8b
```

En ejecución, la ventana top-level debe exponer `XdndAware` (por ejemplo
`xprop -id <ventana> XdndAware` muestra `XdndAware(ATOM) = BITMAP`, que es el átomo 5).

## Alcance

Implementa solo drop target (recibir archivos). El drag source (`IPlatformDragSource`)
no se toca. El manejador `xdnd_drop.py` se conserva como respaldo en Acciones.
