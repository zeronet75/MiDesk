// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;
using MiDesk.Services.Audio;
using MiDesk.Services.Recording;
using Vortice.MediaFoundation;

namespace MiDesk.Tests;

public sealed class AuditRecordingTests
{
    [Fact]
    public void TryCreate_Failure_Disposes_Writer_And_Deletes_Partial_File()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-fail-{Guid.NewGuid():N}.mp4");
        try
        {
            MediaFactory.MFStartup(false);
            using var attributes = MediaFactory.MFCreateAttributes(2);
            attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
            attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
            var writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attributes);
            Assert.True(File.Exists(path));

            Mp4Recorder.CleanupFailedCreate(writer, path);

            Assert.False(File.Exists(path));
            // El archivo no debe quedar bloqueado: se puede volver a crear y borrar.
            File.WriteAllBytes(path, new byte[] { 1 });
            File.Delete(path);
            Assert.False(File.Exists(path));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void TryCreate_Invalid_Dimensions_Leaves_No_File()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-bad-{Guid.NewGuid():N}.mp4");
        try
        {
            var error = "";
            var recorder = Mp4Recorder.TryCreate(path, 15, 120, 10, true, message => error = message);
            Assert.Null(recorder);
            Assert.False(string.IsNullOrEmpty(error));
            Assert.False(File.Exists(path));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public void Nominal_One_Second_Tracks_Match_At_1_And_30_Fps(int fps)
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-nominal-{fps}-{Guid.NewGuid():N}.mp4");
        try
        {
            var error = "";
            var recorder = Mp4Recorder.TryCreate(path, 160, 120, fps, true, message => error = message);
            Assert.True(recorder is not null, error);

            var bgra = new byte[160 * 120 * 4];
            for (var frame = 0; frame < fps; frame++) recorder!.AddVideoFrame(bgra, 160, 120);

            var block = new byte[AudioBlock.BlockBytes];
            for (var i = 0; i < 50; i++) recorder!.AddAudio(block); // 1 s a 20 ms por bloque

            recorder!.Dispose();

            var data = File.ReadAllBytes(path);
            var tracks = Mp4Probe.Tracks(data);
            Assert.Equal(2, tracks.Count);
            var video = tracks.Single(track => track.Handler == "vide");
            var sound = tracks.Single(track => track.Handler == "soun");

            Assert.InRange(video.DurationSeconds, 0.8, 1.35);
            Assert.InRange(sound.DurationSeconds, 0.8, 1.35);
            var driftMs = Math.Abs(video.DurationSeconds - sound.DurationSeconds) * 1000;
            Assert.True(driftMs < 150, $"desfase vídeo/audio: {driftMs:0} ms");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void AlignTracks_Does_Not_Stop_At_Two_Second_Video_Cap()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-align-{Guid.NewGuid():N}.mp4");
        try
        {
            var error = "";
            var recorder = Mp4Recorder.TryCreate(path, 160, 120, 1, true, message => error = message);
            Assert.True(recorder is not null, error);

            var bgra = new byte[160 * 120 * 4];
            recorder!.AddVideoFrame(bgra, 160, 120); // 1 s nominal

            var block = new byte[AudioBlock.BlockBytes];
            for (var i = 0; i < 250; i++) recorder!.AddAudio(block); // 5 s

            recorder!.Dispose();

            var data = File.ReadAllBytes(path);
            var tracks = Mp4Probe.Tracks(data);
            Assert.Equal(2, tracks.Count);
            var video = tracks.Single(track => track.Handler == "vide");
            var sound = tracks.Single(track => track.Handler == "soun");
            Assert.InRange(video.DurationSeconds, 4.5, 5.5);
            Assert.InRange(sound.DurationSeconds, 4.5, 5.5);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task Realtime_Low_Frame_Rate_Follows_Wall_Clock()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-real-{Guid.NewGuid():N}.mp4");
        try
        {
            var error = "";
            var recorder = Mp4Recorder.TryCreate(path, 160, 120, 30, false, message => error = message);
            Assert.True(recorder is not null, error);

            var bgra = new byte[160 * 120 * 4];
            for (var i = 0; i < 5; i++)
            {
                recorder!.AddVideoFrame(bgra, 160, 120);
                await Task.Delay(60);
            }

            recorder!.Dispose();

            var data = File.ReadAllBytes(path);
            var video = Mp4Probe.Tracks(data).Single(track => track.Handler == "vide");
            Assert.InRange(video.DurationSeconds, 0.18, 0.6);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void RecordingPaths_Are_Unique_Even_Concurrently()
    {
        var directory = Path.Combine(Path.GetTempPath(), "midesk-paths-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new string[40];
            Parallel.For(0, paths.Length, i =>
            {
                paths[i] = RecordingPaths.Build(directory, "pre:fijo", "sesion");
            });

            Assert.Equal(paths.Length, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var path in paths)
            {
                Assert.StartsWith("prefijo_sesion_", Path.GetFileName(path));
                Assert.EndsWith(".mp4", path);
            }
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    [Fact]
    public void ScreenRecorder_Failure_Throws_And_Leaves_No_File()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-screen-fail-{Guid.NewGuid():N}.mp4");
        try
        {
            var monitor = new MonitorInfo(0, @"\\.\DISPLAY99", 0, 0, 15, 16);
            Assert.Throws<InvalidOperationException>(() => new ScreenRecorder(path, monitor, 10));
            Assert.False(File.Exists(path));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void ScreenRecorder_With_Audio_Disposes_When_Creation_Fails()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-screen-audio-fail-{Guid.NewGuid():N}.mp4");
        try
        {
            var monitor = new MonitorInfo(0, @"\\.\DISPLAY99", 0, 0, 15, 16);
            Assert.ThrowsAny<Exception>(() =>
                new ScreenRecorder(path, monitor, 10, null, withSystemAudio: true));
            Assert.False(File.Exists(path));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
