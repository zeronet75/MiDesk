// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Modo ayudante: MiDesk se arranca elevado (UAC) solo para servir un Remote Shell
/// con privilegios. Se comunica con la instancia normal por una tubería con nombre,
/// porque un proceso elevado por UAC no puede heredar los pipes del shell original.
/// </summary>
internal static class ElevatedShellHelper
{
    /// <summary>Detecta «--shell-helper &lt;tubería&gt; [cmd|powershell]» en la línea de comandos.</summary>
    public static bool TryParse(string[] args, out string pipeName, out string shell)
    {
        pipeName = "";
        shell = "cmd";
        var i = Array.IndexOf(args, "--shell-helper");
        if (i < 0 || i + 1 >= args.Length || args[i + 1].Length == 0) return false;
        pipeName = args[i + 1];
        if (i + 2 < args.Length) shell = args[i + 2];
        return true;
    }

    /// <summary>Sirve el shell elevado hasta que se cierre la tubería. Devuelve el código de salida.</summary>
    public static int Run(string pipeName, string shell)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            pipe.Connect(15000);

            var isPowerShell = string.Equals(shell, "powershell", StringComparison.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo(isPowerShell ? "powershell.exe" : "cmd.exe")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!isPowerShell) psi.Arguments = "/Q";

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("No se pudo iniciar el shell elevado.");

            // Entrada: de la tubería al shell.
            var input = Task.Run(() =>
            {
                var buffer = new byte[4096];
                try
                {
                    int n;
                    while ((n = pipe.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        process.StandardInput.Write(Encoding.UTF8.GetString(buffer, 0, n));
                        process.StandardInput.Flush();
                    }
                }
                catch { }
                try { process.StandardInput.Close(); } catch { }
            });

            // Salida: del shell a la tubería (stdout y stderr comparten el destino).
            var output = (StreamReader reader) => Task.Run(() =>
            {
                var buffer = new char[2048];
                try
                {
                    int n;
                    while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        var bytes = Encoding.UTF8.GetBytes(new string(buffer, 0, n));
                        lock (pipe) { pipe.Write(bytes, 0, bytes.Length); pipe.Flush(); }
                    }
                }
                catch { }
            });
            var stdout = output(process.StandardOutput);
            var stderr = output(process.StandardError);

            process.StandardInput.Write(isPowerShell
                ? "[Console]::OutputEncoding=[Text.Encoding]::UTF8\r\n"
                : "chcp 65001>nul\r\n");
            process.StandardInput.Flush();

            Task.WaitAll(stdout, stderr);
            input.Wait(TimeSpan.FromSeconds(3));
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write("Shell elevado: " + ex.Message);
            return 1;
        }
    }
}
