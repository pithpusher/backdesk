using Backdesk.Core;

namespace Backdesk.Core.Tests;

public sealed class ObservationStoreTests
{
    private static readonly PixelRect Rect = new(100, 50, 400, 300);
    private readonly FakeClock _clock = new();

    private static WindowRef Win(PixelRect? bounds = null, int dpi = 96, long hwnd = 42) =>
        new("s1", hwnd, 7, "Fixture", "WindowsForms10.Window", bounds ?? Rect, dpi, null, false);

    private Observation Make(ObservationStore store, PixelRect? frame = null) =>
        store.Add("s1", Win(), Rect, 96, CoordinateSpaces.WindowPx, "hash", frame ?? new PixelRect(0, 0, 400, 300), 30);

    [Fact]
    public void Get_returns_fresh_observation()
    {
        var store = new ObservationStore(_clock);
        var o = Make(store);
        Assert.StartsWith("obs_", o.ObservationId, StringComparison.Ordinal);
        Assert.Equal(o, store.Get(o.ObservationId, "s1"));
    }

    [Fact]
    public void Expires_after_ttl()
    {
        var store = new ObservationStore(_clock);
        var o = Make(store);
        _clock.Advance(29);
        store.Get(o.ObservationId, "s1");
        _clock.Advance(2);
        Assertions.ThrowsCode(ErrorCodes.ObservationExpired, () => store.Get(o.ObservationId, "s1"));
    }

    [Fact]
    public void Unknown_or_foreign_observation_is_invalid()
    {
        var store = new ObservationStore(_clock);
        var o = Make(store);
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => store.Get("obs_nope", "s1"));
        Assertions.ThrowsCode(ErrorCodes.TargetNotInSession, () => store.Get(o.ObservationId, "s2"));
    }

    [Fact]
    public void Stale_when_bounds_dpi_or_handle_differ()
    {
        var store = new ObservationStore(_clock);
        var o = Make(store);
        ObservationStore.CheckFresh(o, Win());
        Assertions.ThrowsCode(ErrorCodes.StaleObservation, () => ObservationStore.CheckFresh(o, Win(new PixelRect(101, 50, 400, 300))));
        Assertions.ThrowsCode(ErrorCodes.StaleObservation, () => ObservationStore.CheckFresh(o, Win(new PixelRect(100, 50, 401, 300))));
        Assertions.ThrowsCode(ErrorCodes.StaleObservation, () => ObservationStore.CheckFresh(o, Win(dpi: 144)));
        Assertions.ThrowsCode(ErrorCodes.StaleObservation, () => ObservationStore.CheckFresh(o, null));
        Assertions.ThrowsCode(ErrorCodes.StaleObservation, () => ObservationStore.CheckFresh(o, Win(hwnd: 43)));
    }

    [Fact]
    public void Coordinates_must_be_inside_frame()
    {
        var store = new ObservationStore(_clock);
        var o = Make(store, new PixelRect(10, 20, 100, 50));
        Assert.Equal((10, 20), ObservationStore.ToWindowPoint(o, 0, 0));
        Assert.Equal((109, 69), ObservationStore.ToWindowPoint(o, 99, 49));
        Assertions.ThrowsCode(ErrorCodes.OutsideAuthorizedSurface, () => ObservationStore.ToWindowPoint(o, 100, 0));
        Assertions.ThrowsCode(ErrorCodes.OutsideAuthorizedSurface, () => ObservationStore.ToWindowPoint(o, -1, 0));
        Assertions.ThrowsCode(ErrorCodes.OutsideAuthorizedSurface, () => ObservationStore.ToWindowPoint(o, 0, 50));
    }

    [Fact]
    public void Prune_forgets_old_entries()
    {
        var store = new ObservationStore(_clock);
        var o = Make(store);
        _clock.Advance(3600);
        store.Prune();
        Assertions.ThrowsCode(ErrorCodes.InvalidArgument, () => store.Get(o.ObservationId, "s1"));
    }
}
