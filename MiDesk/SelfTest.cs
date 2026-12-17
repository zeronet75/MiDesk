// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk;

public static class SelfTest
{
    public static async Task<int> RunAsync()
    {
        var lines = new List<string>();
        var exit = 1;

        void W(string s)
        {
            lines.Add(s);
            Log.Write("[selftest] " + s);
        }

        try
        {
            // Configuración local: la autoprueba no debe mutar ConfigStore.Config.
            var cfg = new AppConfig();
            IdentityService.EnsureIdentity(cfg);
            cfg.ListenPort = 17070;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            var chatSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ChatReceived += text => chatSignal.TrySetResult(text);
            host.Start();
            await Task.Delay(400);

            var frames = 0;
            var guest = await RemoteGuest.ConnectDirectAsync("127.0.0.1", 17070,
                SecureTransport.LocalFingerprint, () => Task.FromResult<string?>("test1234"), null,
                CancellationToken.None);
            guest.FrameData += (_, _) => Interlocked.Increment(ref frames);

            await Task.Delay(2500);
            var monitors = guest.Monitors.Count;
            W($"hostId={guest.HostId} hostName={guest.HostName} monitors={monitors} frames={frames}");

            const string chatText = "hola desde la autoprueba";
            await guest.SendChat(chatText);
            var receivedChat = "";
            try
            {
                receivedChat = await chatSignal.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (TimeoutException)
            {
            }
            W($"chat={receivedChat}");

            exit = guest.HostId == cfg.Id && monitors > 0 && frames > 0 &&
                   string.Equals(receivedChat, chatText, StringComparison.Ordinal)
                ? 0
                : 1;
            await guest.DisposeAsync();
        }
        catch (Exception ex)
        {
            W("ERROR: " + ex);
            exit = 2;
        }

        W(exit == 0 ? "SELFTEST OK" : "SELFTEST FAIL");
        try
        {
            File.WriteAllLines(Path.Combine(ConfigStore.DataDir, "selftest.log"), lines);
        }
        catch { }

        return exit;
    }
}
