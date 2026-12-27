using CairoDesktop.Application.Interfaces;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Logging;
using ManagedShell.Interop;
using System;
using System.Runtime.InteropServices;

namespace CairoDesktop.Infrastructure.ObjectModel
{
    public class CairoAppBarWindow : AppBarWindow
    {
        protected readonly ICairoApplication _cairoApplication;
        protected readonly IWindowManager _windowManager;
        
        public CairoAppBarWindow() : base(null, null, null, AppBarScreen.FromPrimaryScreen(), AppBarEdge.Bottom, AppBarMode.Normal, 0)
        { }

        public CairoAppBarWindow(ICairoApplication cairoApplication, ShellManager shellManager, IWindowManager windowManager, AppBarScreen screen, AppBarEdge edge, int modeSetting, double height) : base(
            shellManager.AppBarManager, shellManager.ExplorerHelper, shellManager.FullScreenHelper, screen, edge, SettingToAppBarMode(modeSetting), height)
        {
            _cairoApplication = cairoApplication;
            _windowManager = windowManager;
        }

        public CairoAppBarWindow(ICairoApplication cairoApplication, ShellManager shellManager, IWindowManager windowManager, AppBarScreen screen, AppBarEdge edge, AppBarMode mode, double height) : base(
            shellManager.AppBarManager, shellManager.ExplorerHelper, shellManager.FullScreenHelper, screen, edge, mode, height)
        {
            _cairoApplication = cairoApplication;
            _windowManager = windowManager;
            
            AllowsTransparency = true;
        }

        protected override void SetScreenProperties(ScreenSetupReason reason)
        {
            WindowManagerEventReason cairoReason;

            // Manually map enum values so that we don't need to maintain order.
            switch (reason)
            {
                case ScreenSetupReason.DeviceChange:
                    cairoReason = WindowManagerEventReason.DeviceChange;
                    break;
                case ScreenSetupReason.DpiChange:
                    cairoReason = WindowManagerEventReason.DpiChange;
                    break;
                default:
                    cairoReason = WindowManagerEventReason.DisplayChange;
                    break;
            }

            _windowManager.NotifyDisplayChange(cairoReason); // update Cairo window list based on new screen setup
        }

        protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (Screen.Primary && ProcessScreenChanges && !AllowClose)
            {
                if (msg == (int)NativeMethods.WM.SETTINGCHANGE && wParam == (IntPtr)NativeMethods.SPI.SETWORKAREA)
                {
                    _windowManager.NotifyDisplayChange(WindowManagerEventReason.WorkArea);
                }
                else if (msg == (int)NativeMethods.WM.DWMCOMPOSITIONCHANGED)
                {
                    _windowManager.NotifyDisplayChange(WindowManagerEventReason.DwmChange);
                }
            }

            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        }

        protected override void OnFullScreenEnter(FullScreenApp app)
        {
            if (IsMaximizedWindow(app))
            {
                // A maximized window can look full-screen when no app bar reserves space (e.g. auto-hide),
                // because its client area then fills the whole monitor. See #925.
                // Defer to another genuine full-screen app on this screen, if there is one.
                app = null;
                foreach (FullScreenApp other in _fullScreenHelper.FullScreenApps)
                {
                    if ((other.screen.DeviceName == Screen.DeviceName || other.screen.IsVirtualScreen) && !IsMaximizedWindow(other))
                    {
                        app = other;
                        break;
                    }
                }

                if (app == null)
                {
                    ShellLogger.Debug($"CairoAppBarWindow: {Name} on {Screen.DeviceName} ignoring maximized window mistaken as full-screen");
                    return;
                }
            }

            base.OnFullScreenEnter(app);
        }

        private static bool IsMaximizedWindow(FullScreenApp app)
        {
            if (!IsZoomed(app.hWnd) || !NativeMethods.GetWindowRect(app.hWnd, out NativeMethods.Rect rect))
            {
                return false;
            }

            // A maximized window's frame extends past the monitor edges, so its outer rect only
            // matches the screen bounds exactly when it is truly full-screen (frameless).
            var bounds = app.screen.Bounds;
            return !(rect.Left == bounds.Left && rect.Top == bounds.Top &&
                     rect.Right == bounds.Right && rect.Bottom == bounds.Bottom);
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(IntPtr hWnd);

        protected static AppBarMode SettingToAppBarMode(int setting)
        {
            switch (setting)
            {
                case 0:
                    return AppBarMode.Normal;
                case 1:
                    return AppBarMode.None;
                case 2:
                    return AppBarMode.AutoHide;
                default:
                    return AppBarMode.Normal;
            }
        }
    }
}
