using NoSleep.Properties;
using System;
using System.Windows.Forms;

namespace NoSleep
{
    internal partial class TrayIcon
    {
        /// <summary> Feed the watching-feature state (enabled setting + non-empty list) into the controller. </summary>
        private void SyncWatching()
        {
            _controller.SetWatchingActive(IsWatchingFeatureActive);
            RefreshFromState(); // the checked state of "Configure apps" depends on the list too
        }

        // PRIVATE EVENT HANDLERS
        /// <summary> Tray icon click (the icon ITSELF) - enable/disable global state.</summary>
        private void Click_TrayIcon(object sender, EventArgs e)
        {
            if (e is MouseEventArgs e2 && e2.Button == MouseButtons.Left) {}
        }
        
        /// <summary> Click on "Enabled" menu item - toggle the enabled state.</summary>
        private void Click_Timer(EnableTime value)
        {
            _userEnableTime = value;
            _controller.UserEnable(value);
        }

        private void Click_Enable(object sender, EventArgs e)
        {
            _userEnableTime = null;
            _controller.UserEnable(!_controller.EffectivePreventSleep);
        }

        /// <summary> Click on "Keep screen on" menu item - toggle the display required flag.</summary>
        private void Click_DisplayRequired(object sender, EventArgs e)
        {
            UserKeepScreenOn = !UserKeepScreenOn;
        }

        /// <summary> Click on "Block sleep on lid close" menu item - toggle the lid override.</summary>
        private void Click_BlockLidSleep(object sender, EventArgs e)
        {
            UserBlockLidSleep = !UserBlockLidSleep;
        }

        /// <summary> Click on "Configure apps" menu item - show the form to adjust the apps watch list. </summary>
        private void Click_ConfigureApps(object sender, EventArgs e)
        {
            using (var configForm = new ConfigureAppsForm(this))
                configForm.ShowDialog();
        }

        /// <summary> Click on "Autostart at login" menu item - toggle the autostart state and update the menu item accordingly.</summary>
        private void Click_AutoStart(object sender, EventArgs e)
        {
            UserAutoStart = !_menuItemAutoStart.Checked;
            // Refresh menu item checked state from the actual AutoStart state (if the program was able to change it).
            _menuItemAutoStart.Checked = UserAutoStart;
        }

        /// <summary> On application exit - hide tray icon and release everything the domains asserted.</summary>
        private void OnApplicationExit(object sender, EventArgs e)
        {
            _trayIcon.Visible = false;
            _controller.Dispose();
            _themeWatchTimer.Dispose();
        }

        /// <summary> Taskbar color mode tick - refresh the inactive icon if the user switched light/dark theme.</summary>
        private void ThemeWatchTimer_Tick(object sender, EventArgs e)
        {
            // Skip the icon update while the theme answer is unchanged (the icon is re-applied on every state change anyway).
            if (!EffectivePreventSleep && _taskbarLight != WinU.IsTaskbarLightTheme())
                UpdateInactiveTrayIcon();
        }

        /// <summary> Sets the inactive ("zzz") tray icon, white on dark taskbars so it stays visible (issue #16).
        /// Always applies: the enabled state overwrites the icon, so it must be re-set on every transition into the inactive state. </summary>
        private void UpdateInactiveTrayIcon()
        {
            _taskbarLight = WinU.IsTaskbarLightTheme();
            _trayIcon.Icon = _taskbarLight.Value ? Resources.TrayIconInactive : Resources.TrayIconInactiveWhite;
        }
    }
}
