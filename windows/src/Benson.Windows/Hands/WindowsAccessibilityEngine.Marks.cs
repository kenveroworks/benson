using System.Runtime.InteropServices;
using Benson.Core.Accessibility;
using Benson.Core.Ink;
using Benson.Core.Models;

namespace Benson.Windows.Hands;

// Where the thing under one of Benson's marks goes when its page is scrolled or its window moved.
public sealed partial class WindowsAccessibilityEngine
{
    public IMarkedThing? MarkedThingAt(PointD globalPoint, int pid)
    {
        try
        {
            if (ElementAt(globalPoint) is not { } found || (pid > 0 && found.Pid != pid)) return null;
            ControlNode? view = null, window = null;
            foreach (var up in Uia.Upwards(found.Element).Take(60))
            {
                if (up.Type == UiaType.Window) { window = up; break; }
                if (view is null && !ReferenceEquals(up, found.Element) && (up.Type == UiaType.Document || Uia.Scrolls(up))) view = up;
            }
            return new MarkedControl(found.Element, view, window);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException) { return null; }
    }

    private sealed class MarkedControl(ControlNode control, ControlNode? view, ControlNode? window) : IMarkedThing
    {
        public (RectD? Frame, RectD? View) Look()
        {
            var seen = Box(window);
            if (Box(view) is { } page) seen = seen is { } all ? page.Intersect(all) : page;
            return (Box(control), seen);
        }

        private static RectD? Box(ControlNode? n)
        {
            try { return n is null ? null : Uia.ReadAgain(n)?.Box; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException) { return null; }
        }
    }
}
