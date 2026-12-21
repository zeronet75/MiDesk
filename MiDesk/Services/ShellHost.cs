// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Shell remoto (CMD o PowerShell) con stdio redirigido. Solo se inicia si la sesión
/// concedió el permiso correspondiente. También puede ir por una tubería con nombre
/// hacia un ayudante elevado (ver <see cref="ElevatedShellHelper"/>).
/// </summary>
public sealed class ShellHost : IDisposable
{
    private readonly Process? _process;
    private readonly Stream? _pipe;
    private readonly Action<string> _onOutput;
    private readonly CancellationTokenSource _cts = new();

    public static ShellHost Start(string shell, Action<string> onOutput)
    {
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

        var process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar el shell.");
        var host = new ShellHost(process, onOutput);

        // Fijar UTF-8 para que los acentos no se corrompan.
        host.Write(isPowerShell
            ? "[Console]::OutputEncoding=[Text.Encoding]::UTF8\r\n"
            : "chcp 65001>nul\r\n");

        return host;
    }

    /// <summary>
    /// Pide elevación por UAC y se conecta al shell elevado que sirve el ayudante.
    /// Lanza <see cref="InvalidOperationException"/> si se cancela el UAC.
    /// </summary>
    public static async Task<ShellHost> StartElevatedAsync(string shell, Action<string> onOutput)
    {
        var name = "midesk-shell-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        try
        {
            var exe = Environment.ProcessPath
                ?? throw new InvalidOperationException("No se conoce el ejecutable de MiDesk.");
            // La shell la pide el invitado: se normaliza y se pasa como argumentos separados,
            // nunca interpolada en una cadena.
            var kind = string.Equals(shell, "powershell", StringComparison.OrdinalIgnoreCase)
                ? "powershell" : "cmd";
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            psi.ArgumentList.Add("--shell-helper");
            psi.ArgumentList.Add(name);
            psi.ArgumentList.Add(kind);
            try
            {
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException("Elevación cancelada (UAC).");
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            return new ShellHost(server, onOutput);
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    private ShellHost(Process process, Action<string> onOutput)
    {
        _process = process;
        _onOutput = onOutput;
        _ = Task.Run(() => PumpAsync(_process.StandardOutput, _cts.Token));
        _ = Task.Run(() => PumpAsync(_process.StandardError, _cts.Token));
    }

    private ShellHost(Stream pipe, Action<string> onOutput)
    {
        _pipe = pipe;
        _onOutput = onOutput;
        _ = Task.Run(() => PumpPipeAsync(_cts.Token));
    }

    private async Task PumpAsync(StreamReader reader, CancellationToken ct)
    {
        var buffer = new char[2048];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (read == 0) break;
                _onOutput(new string(buffer, 0, read));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("Shell: " + ex.Message);
        }
    }

    private async Task PumpPipeAsync(CancellationToken ct)
    {
        var buffer = new byte[4096];
        try
        {
            while (!ct.IsCancellationRequested && _pipe is not null)
            {
                var read = await _pipe.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (read == 0) break;
                _onOutput(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("Shell (tubería): " + ex.Message);
        }
    }

    public void Write(string text)
    {
        if (_process is not null)
        {
            try
            {
                _process.StandardInput.Write(text);
                _process.StandardInput.Flush();
            }
            catch (Exception ex)
            {
                Log.Write("Shell stdin: " + ex.Message);
            }
            return;
        }

        if (_pipe is null) return;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            lock (_pipe)
            {
                _pipe.Write(bytes, 0, bytes.Length);
                _pipe.Flush();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Shell stdin (tubería): " + ex.Message);
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        if (_process is not null)
        {
            try { if (!_process.HasExited) _process.Kill(true); } catch { }
            try { _process.Dispose(); } catch { }
        }
        try { _pipe?.Dispose(); } catch { }
        _cts.Dispose();
    }
}
