using System.Collections.Generic;

namespace Cairo.Core.FullScreen
{
    public readonly struct Bounds
    {
        public Bounds(int left, int top, int right, int bottom)
        {
            Left = left; Top = top; Right = right; Bottom = bottom;
        }

        public int Left { get; }
        public int Top { get; }
        public int Right { get; }
        public int Bottom { get; }

        public bool SameAs(Bounds o) => Left == o.Left && Top == o.Top && Right == o.Right && Bottom == o.Bottom;
    }

    /// <summary>Facts about a window the shell has gathered from Win32. T is the shell's handle type.</summary>
    public sealed class WindowFacts<T>
    {
        public WindowFacts(T app, bool isZoomed, Bounds? outerRect, Bounds screen, string screenName, bool isVirtualScreen)
        {
            App = app;
            IsZoomed = isZoomed;
            OuterRect = outerRect;
            Screen = screen;
            ScreenName = screenName;
            IsVirtualScreen = isVirtualScreen;
        }

        public T App { get; }
        public bool IsZoomed { get; }

        /// <summary>Null when GetWindowRect failed.</summary>
        public Bounds? OuterRect { get; }
        public Bounds Screen { get; }
        public string ScreenName { get; }
        public bool IsVirtualScreen { get; }
    }

    /// <summary>
    /// A maximized window can look full-screen when no app bar reserves space (e.g. auto-hide),
    /// because its client area then fills the whole monitor. See #925.
    /// </summary>
    public static class FullScreenRules
    {
        /// <summary>
        /// A maximized window's frame extends past the monitor edges, so its outer rect only
        /// matches the screen bounds exactly when it is truly full-screen (frameless).
        /// </summary>
        public static bool IsMaximizedNotFullScreen<T>(WindowFacts<T> w) =>
            w.IsZoomed && w.OuterRect.HasValue && !w.OuterRect.Value.SameAs(w.Screen);

        /// <summary>
        /// The app an app bar on <paramref name="myScreen"/> should treat as full-screen, or null to ignore.
        /// A maximized window defers to another genuine full-screen app on the same screen.
        /// </summary>
        public static WindowFacts<T> PickFullScreenApp<T>(WindowFacts<T> entering, IEnumerable<WindowFacts<T>> all, string myScreen)
        {
            if (!IsMaximizedNotFullScreen(entering))
            {
                return entering;
            }

            foreach (var other in all)
            {
                if ((other.ScreenName == myScreen || other.IsVirtualScreen) && !IsMaximizedNotFullScreen(other))
                {
                    return other;
                }
            }

            return null;
        }
    }
}
