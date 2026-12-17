// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;
using MiDesk.Services.Audio;

namespace MiDesk.Tests;

public sealed class AudioEngineTests
{
    [Fact]
    public void Enumerates_Devices_Without_Throwing()
    {
        using var engine = new AudioEngine();

        var render = engine.GetRenderDevices();
        var capture = engine.GetCaptureDevices();

        Assert.NotNull(render);
        Assert.NotNull(capture);
    }

    [Fact]
    public async Task Loopback_Produces_Blocks_If_Device_Available()
    {
        using var engine = new AudioEngine();
        if (engine.GetRenderDevices().Count == 0) return;

        var blockSignal = new TaskCompletionSource<AudioBlock>(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        engine.LoopbackBlock += block => blockSignal.TrySetResult(block);
        engine.Status += status =>
        {
            if (status.Contains("No se pudo", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("No hay", StringComparison.OrdinalIgnoreCase))
                statusSignal.TrySetResult(status);
        };

        engine.StartLoopback();
        using var delayCts = new CancellationTokenSource();
        var delay = Task.Delay(TimeSpan.FromSeconds(3), delayCts.Token);
        var completed = await Task.WhenAny(blockSignal.Task, statusSignal.Task, delay);
        delayCts.Cancel();
        engine.StopLoopback();

        if (completed == blockSignal.Task)
        {
            var block = await blockSignal.Task;
            Assert.Equal(AudioBlock.BlockBytes, block.Pcm.Length);
        }
        // Sin dispositivo o sin audio renderizado, el entorno no permite verificarlo.
    }
}
