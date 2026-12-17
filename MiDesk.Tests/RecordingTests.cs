// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text;
using MiDesk.Services;
using MiDesk.Services.Audio;
using MiDesk.Services.Recording;
using Vortice.MediaFoundation;

namespace MiDesk.Tests;

public sealed class RecordingTests
{
    [Fact]
    public void Ten_Minutes_Have_No_Av_Drift()
    {
        var timeline = new Mp4Timeline(15);

        for (var i = 0; i < 15 * 600; i++) timeline.NextVideoTimestamp();
        for (var i = 0; i < 600 / 0.020; i++) timeline.NextAudioTimestamp(AudioBlock.BlockBytes);

        Assert.True(timeline.DriftMs < 50, $"deriva A/V: {timeline.DriftMs:0.###} ms");
        Assert.Equal(600_000, timeline.VideoEnd100ns / 10_000.0, 1);
        Assert.Equal(600_000, timeline.AudioEnd100ns / 10_000.0, 1);
    }

    [Fact]
    public void Records_Playable_Mp4_With_Video_And_Audio()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-rec-{Guid.NewGuid():N}.mp4");

        try
        {
            var error = "";
            var recorder = Mp4Recorder.TryCreate(path, 320, 240, 10, true, message => error = message);
            Assert.True(recorder is not null, error);

            var bgra = new byte[320 * 240 * 4];
            for (var i = 0; i < bgra.Length; i += 4)
            {
                bgra[i] = 20;
                bgra[i + 1] = 120;
                bgra[i + 2] = 200;
                bgra[i + 3] = 255;
            }

            for (var frame = 0; frame < 10; frame++) recorder!.AddVideoFrame(bgra, 320, 240);

            var silence = new byte[AudioBlock.BlockBytes];
            for (var block = 0; block < 50; block++) recorder!.AddAudio(silence);

            recorder!.Dispose();

            Assert.True(File.Exists(path));
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 1000, "MP4 vacío");
            Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));

            var (timescale, duration) = ReadMvhd(bytes);
            var seconds = duration / (double)timescale;
            Assert.True(seconds is >= 0.5 and <= 1.5,
                $"duración {seconds:0.###} s (timescale={timescale}, duration={duration}, bytes={bytes.Length})");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void Abrupt_Stop_Still_Produces_Valid_Mp4()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-abrupt-{Guid.NewGuid():N}.mp4");

        try
        {
            var recorder = Mp4Recorder.TryCreate(path, 160, 120, 5, true, _ => { });
            Assert.NotNull(recorder);

            var bgra = new byte[160 * 120 * 4];
            recorder!.AddVideoFrame(bgra, 160, 120);
            recorder.AddVideoFrame(bgra, 160, 120);
            recorder.AddAudio(new byte[AudioBlock.BlockBytes]);

            recorder.Dispose(); // parada en mitad de la secuencia
            recorder.Dispose(); // idempotente

            var bytes = File.ReadAllBytes(path);
            Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));

            var (timescale, duration) = ReadMvhd(bytes);
            Assert.True(timescale > 0 && duration > 0);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void RecordingPaths_Sanitize_Prefix_And_Avoid_Collisions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "midesk-paths-" + Guid.NewGuid().ToString("N"));

        try
        {
            var first = RecordingPaths.Build(directory, "mi:pre*fijo?", "sesion");
            File.WriteAllBytes(first, Array.Empty<byte>());
            var second = RecordingPaths.Build(directory, "mi:pre*fijo?", "sesion");

            Assert.NotEqual(first, second);
            Assert.StartsWith("miprefijo_sesion_", Path.GetFileName(first));
            Assert.EndsWith(".mp4", first);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    [Fact]
    public async Task ScreenRecorder_Writes_Playable_Mp4()
    {
        var monitors = ScreenCapturer.Monitors;
        if (monitors.Count == 0) return;

        var path = Path.Combine(Path.GetTempPath(), $"midesk-screen-{Guid.NewGuid():N}.mp4");

        try
        {
            using (var recorder = new ScreenRecorder(path, monitors[0], 10))
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5));
            }

            Assert.True(File.Exists(path));
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 1000, "MP4 de pantalla vacío");
            Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));

            var (timescale, duration) = ReadMvhd(bytes);
            Assert.InRange(duration / (double)timescale, 0.5, 3.0);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task ScreenRecorder_With_System_Audio_Adds_Audio_Track()
    {
        var monitors = ScreenCapturer.Monitors;
        if (monitors.Count == 0) return;

        using (var engine = new AudioEngine())
        {
            if (engine.GetRenderDevices().Count == 0) return;
        }

        var path = Path.Combine(Path.GetTempPath(), $"midesk-screen-audio-{Guid.NewGuid():N}.mp4");

        try
        {
            using (var recorder = new ScreenRecorder(path, monitors[0], 10, null, true))
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5));
            }

            var bytes = File.ReadAllBytes(path);
            Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));

            var tracks = ReadMdhdDurations(bytes);
            Assert.True(tracks.Count >= 2, $"pistas encontradas: {tracks.Count}");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void Encoded_File_Has_Tracks_Index_And_Is_Seekable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-seek-{Guid.NewGuid():N}.mp4");

        try
        {
            var error = "";
            var recorder = Mp4Recorder.TryCreate(path, 160, 120, 5, true, message => error = message);
            Assert.True(recorder is not null, error);

            var bgra = new byte[160 * 120 * 4];
            for (var frame = 0; frame < 30; frame++) recorder!.AddVideoFrame(bgra, 160, 120);

            // 0,5 s por bloque: 12 bloques = 6 s exactos de audio.
            var audio = new byte[AudioBlock.BlockBytes * 25];
            for (var block = 0; block < 12; block++) recorder!.AddAudio(audio);
            recorder!.Dispose();

            var data = File.ReadAllBytes(path);
            Assert.True(Mp4Probe.HasTopLevel(data, "ftyp"));
            Assert.True(Mp4Probe.HasTopLevel(data, "moov"));

            var tracks = Mp4Probe.Tracks(data);
            Assert.Equal(2, tracks.Count);
            var video = tracks.Single(track => track.Handler == "vide");
            var sound = tracks.Single(track => track.Handler == "soun");

            Assert.InRange(video.DurationSeconds, 5.5, 6.5);
            Assert.InRange(sound.DurationSeconds, 5.5, 6.5);
            Assert.True(Math.Abs(video.DurationSeconds - sound.DurationSeconds) * 1000 < 50,
                $"deriva: {Math.Abs(video.DurationSeconds - sound.DurationSeconds) * 1000:0.###} ms");

            Assert.True(video.SampleCount >= 30, $"muestras de vídeo: {video.SampleCount}");
            Assert.True(sound.SampleCount > 0, "sin muestras de audio");
            Assert.True(video.HasIndex, "el vídeo no tiene índice stco/stsz");
            Assert.True(sound.HasIndex, "el audio no tiene índice stco/stsz");
            Assert.True(video.SyncSampleCount > 0, "el vídeo no tiene muestras clave");

            MediaFactory.MFStartup(false);
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null);

            reader.SetCurrentPosition(3L * 10_000_000);
            using var videoSample = reader.ReadSample(SourceReaderIndex.FirstVideoStream,
                (SourceReaderControlFlag)0, out _, out _, out var videoTimestamp);
            Assert.NotNull(videoSample);
            Assert.InRange(videoTimestamp, 2_000_0000L, 4_000_0000L);

            reader.SetCurrentPosition(3L * 10_000_000);
            using var audioSample = reader.ReadSample(SourceReaderIndex.FirstAudioStream,
                (SourceReaderControlFlag)0, out _, out _, out var audioTimestamp);
            Assert.NotNull(audioSample);
            Assert.InRange(audioTimestamp, 2_000_0000L, 4_000_0000L);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void Fast_Burst_Does_Not_Block_And_Finalizes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"midesk-burst-{Guid.NewGuid():N}.mp4");

        try
        {
            var recorder = Mp4Recorder.TryCreate(path, 160, 120, 15, true, _ => { });
            Assert.NotNull(recorder);

            var bgra = new byte[160 * 120 * 4];
            for (var frame = 0; frame < 1800; frame++) recorder!.AddVideoFrame(bgra, 160, 120);

            var audio = new byte[AudioBlock.BlockBytes];
            for (var block = 0; block < 6000; block++) recorder!.AddAudio(audio);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            recorder!.Dispose();
            watch.Stop();

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15),
                $"Dispose tardó {watch.Elapsed.TotalSeconds:0.###} s");

            var data = File.ReadAllBytes(path);
            Assert.True(Mp4Probe.HasTopLevel(data, "ftyp"));
            Assert.True(Mp4Probe.HasTopLevel(data, "moov"));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static (ulong Timescale, ulong Duration) ReadMvhd(byte[] bytes)
    {
        // El bitstream H.264 puede contener la cadena "mvhd": buscar desde el final
        // y validar que los valores sean plausibles.
        for (var i = bytes.Length - 8; i >= 0; i--)
        {
            if (bytes[i] != (byte)'m' || bytes[i + 1] != (byte)'v' ||
                bytes[i + 2] != (byte)'h' || bytes[i + 3] != (byte)'d')
                continue;

            var version = bytes[i + 4];
            ulong timescale;
            ulong duration;

            if (version == 0 && i + 24 <= bytes.Length)
            {
                timescale = ReadUInt32Be(bytes, i + 16);
                duration = ReadUInt32Be(bytes, i + 20);
            }
            else if (version == 1 && i + 36 <= bytes.Length)
            {
                timescale = ReadUInt32Be(bytes, i + 24);
                duration = ReadUInt64Be(bytes, i + 28);
            }
            else
            {
                continue;
            }

            if (timescale is > 0 and <= 1_000_000 && duration > 0 &&
                duration / (double)timescale < 24 * 3600)
                return (timescale, duration);
        }

        throw new InvalidOperationException("mvhd no encontrado en el MP4.");
    }

    private static List<(ulong Timescale, ulong Duration)> ReadMdhdDurations(byte[] bytes)
    {
        var tracks = new List<(ulong, ulong)>();
        for (var i = 0; i + 24 < bytes.Length; i++)
        {
            if (bytes[i] != (byte)'m' || bytes[i + 1] != (byte)'d' ||
                bytes[i + 2] != (byte)'h' || bytes[i + 3] != (byte)'d')
                continue;

            var version = bytes[i + 4];
            ulong timescale;
            ulong duration;

            if (version == 0 && i + 24 <= bytes.Length)
            {
                timescale = ReadUInt32Be(bytes, i + 16);
                duration = ReadUInt32Be(bytes, i + 20);
            }
            else if (version == 1 && i + 36 <= bytes.Length)
            {
                timescale = ReadUInt32Be(bytes, i + 24);
                duration = ReadUInt64Be(bytes, i + 28);
            }
            else
            {
                continue;
            }

            if (timescale is > 0 and <= 1_000_000 && duration > 0)
                tracks.Add((timescale, duration));
        }

        return tracks;
    }

    private static uint ReadUInt32Be(byte[] bytes, int offset) =>
        (uint)((bytes[offset] << 24) | (bytes[offset + 1] << 16) |
               (bytes[offset + 2] << 8) | bytes[offset + 3]);

    private static ulong ReadUInt64Be(byte[] bytes, int offset) =>
        ((ulong)ReadUInt32Be(bytes, offset) << 32) | ReadUInt32Be(bytes, offset + 4);
}
