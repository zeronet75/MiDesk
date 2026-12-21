// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class PresenceTrackerTests
{
    [Fact]
    public void Un_equipo_con_varias_tarjetas_actualiza_todas()
    {
        var tracker = new PresenceTracker<string>();
        tracker.AddDot("111", "tira inferior");
        tracker.AddDot("111", "pestaña recientes");
        tracker.AddDot("222", "otra tarjeta");

        Assert.Collection(tracker.DotsFor("111"),
            d => Assert.Equal("tira inferior", d),
            d => Assert.Equal("pestaña recientes", d));
        Assert.Equal("otra tarjeta", Assert.Single(tracker.DotsFor("222")));
        Assert.Empty(tracker.DotsFor("333"));
    }

    [Fact]
    public void Reconstruir_las_tarjetas_descarta_los_puntos_viejos()
    {
        var tracker = new PresenceTracker<string>();
        tracker.AddDot("111", "vieja");
        tracker.ClearDots();
        tracker.AddDot("111", "nueva");

        Assert.Equal("nueva", Assert.Single(tracker.DotsFor("111")));
    }

    [Fact]
    public void Solo_avisa_del_cambio_y_recuerda_la_ultima_vez_en_linea()
    {
        var tracker = new PresenceTracker<string>();
        var now = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

        Assert.True(tracker.Update("111", true, now));
        Assert.False(tracker.Update("111", true, now.AddMinutes(1)));
        // Sin cambio de estado, pero la marca sí se refresca: es la ÚLTIMA vez visto.
        Assert.Equal(now.AddMinutes(1), tracker.LastSeenOf("111"));

        // Al desconectarse no se pisa la última vez visto.
        Assert.True(tracker.Update("111", false, now.AddMinutes(2)));
        Assert.Equal(now.AddMinutes(1), tracker.LastSeenOf("111"));

        // Al volver se actualiza.
        Assert.True(tracker.Update("111", true, now.AddMinutes(3)));
        Assert.Equal(now.AddMinutes(3), tracker.LastSeenOf("111"));
    }

    [Fact]
    public void Estado_desconocido_no_fija_ultima_presencia()
    {
        var tracker = new PresenceTracker<string>();

        Assert.True(tracker.Update("111", null, DateTime.UtcNow));
        Assert.False(tracker.Update("111", null, DateTime.UtcNow));
        Assert.Null(tracker.LastSeenOf("111"));
    }

    [Fact]
    public void Las_marcas_guardadas_se_restauran()
    {
        var tracker = new PresenceTracker<string>();
        var saved = new DateTime(2026, 12, 20, 23, 0, 0, DateTimeKind.Utc);

        tracker.SeedLastSeen(new Dictionary<string, DateTime> { ["111"] = saved });

        Assert.Equal(saved, tracker.LastSeenOf("111"));
    }
}
