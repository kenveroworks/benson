using Benson.Core.Ink;
using Benson.Core.Models;

namespace Benson.Linux.Platform.AtSpi;

// Where the thing under one of Benson's marks goes when its page is scrolled or its window moved.
internal sealed partial class LinuxAccessibilityEngine
{
    public IMarkedThing? MarkedThingAt(PointD globalPoint, int pid)
    {
        var client = GetClient();
        // Under Wayland an app does not say where on the screen it is.
        if (client is null || _session.IsWayland) return null;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || (pid > 0 && app.Pid != pid)) return null;
        return Run(async () =>
        {
            if (await FindAtPointAsync(client, app, title, globalPoint).ConfigureAwait(false) is not { } thing) return null;
            AtspiRef? view = null, window = null;
            AtspiRef at = thing;
            for (int i = 0; i < 40 && await client.GetParentAsync(at).ConfigureAwait(false) is { IsNull: false } up && up != at; i++)
            {
                string role = await client.GetRoleNameAsync(up).ConfigureAwait(false);
                if (role is "frame" or "window" or "dialog") { window = up; break; }
                if (view is null && role is "scroll pane" or "viewport" or "document web" or "document frame") view = up;
                at = up;
            }
            return new MarkedThing(client, thing, view, window);
        }, TimeSpan.FromSeconds(1.5));
    }

    private sealed class MarkedThing(AtspiClient client, AtspiRef thing, AtspiRef? view, AtspiRef? window) : IMarkedThing
    {
        public (RectD? Frame, RectD? View) Look() => Run(async () =>
        {
            async Task<RectD?> Box(AtspiRef? part) => part is { } known ? await client.GetExtentsAsync(known, 0).ConfigureAwait(false) : null;
            var frame = await Box(thing).ConfigureAwait(false);
            var seen = await Box(window).ConfigureAwait(false);
            if (await Box(view).ConfigureAwait(false) is { } page) seen = seen is { } all ? page.Intersect(all) : page;
            return (frame, seen);
        }, TimeSpan.FromSeconds(0.5));
    }
}
