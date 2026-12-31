using System;
using System.Linq;
using System.Windows.Forms;
using NoSleep.Properties;

namespace NoSleep
{
    internal partial class TrayIcon
    {
        // --- UI elements ---
        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _menuItemConfigureApps;
        private ToolStripMenuItem _menuItemEnabled;
        private readonly ToolStripMenuItem[] _subEnabled = new ToolStripMenuItem[7];
        private ToolStripMenuItem _menuItemDisplayRequired;
        private ToolStripMenuItem _menuItemBlockLidSleep;
        private ToolStripMenuItem _menuItemSimulateActivity;
        private readonly ToolStripMenuItem[] _subSimulateActivity = new ToolStripMenuItem[4];
        private ToolStripMenuItem _menuItemAutoStart;
        
        private void InitializeUi()
        {
            // Initialize Tray icon
            _trayIcon = new NotifyIcon
            {
                Text = Settings.Default.AppName,
                Icon = Resources.TrayIcon
            };
            _trayIcon.Click += Click_TrayIcon;

            // Create tray menu items
            var menuItemClose = new ToolStripMenuItem(Strings.TrayMenu_Close);
            menuItemClose.Click += (e, s) => Application.Exit();

            _menuItemAutoStart = new ToolStripMenuItem(Strings.TrayMenu_Autostart)
            {
                Checked = UserAutoStart,
                ToolTipText = Strings.Tooltip_Autostart
            };
            _menuItemAutoStart.Click += Click_AutoStart;

            _menuItemConfigureApps = new ToolStripMenuItem(Strings.TrayMenu_ConfigureApps)
            {
                Checked = IsWatchingFeatureActive,
                ToolTipText = Strings.Tooltip_ConfigureApps
            };
            _menuItemConfigureApps.Click += Click_ConfigureApps;

            _subEnabled[0] = new ToolStripMenuItem(Strings.TrayMenu_Enable30);
            _subEnabled[0].Click += (sender, e) => Click_Timer(EnableTime.Minutes30);
            _subEnabled[1] = new ToolStripMenuItem(Strings.TrayMenu_Enable60);
            _subEnabled[1].Click += (sender, e) => Click_Timer(EnableTime.Minutes60);
            _subEnabled[2] = new ToolStripMenuItem(Strings.TrayMenu_Enable120);
            _subEnabled[2].Click += (sender, e) => Click_Timer(EnableTime.Minutes120);
            _subEnabled[3] = new ToolStripMenuItem(Strings.TrayMenu_Enable300);
            _subEnabled[3].Click += (sender, e) => Click_Timer(EnableTime.Minutes300);
            _subEnabled[4] = new ToolStripMenuItem(Strings.TrayMenu_Enable600);
            _subEnabled[4].Click += (sender, e) => Click_Timer(EnableTime.Minutes600);
            _subEnabled[5] = new ToolStripMenuItem(Strings.TrayMenu_Disable);
            _subEnabled[5].Click += Click_Enable;
            
            _menuItemEnabled = new ToolStripMenuItem(Strings.TrayMenu_Enabled)
            {
                ToolTipText = Strings.Tooltip_Enabled
            };
            _menuItemEnabled.DropDownItems.AddRange(
                _subEnabled.Where(item => item != null).ToArray<ToolStripItem>());

            _menuItemDisplayRequired = new ToolStripMenuItem(Strings.TrayMenu_KeepScreenOn)
            {
                Checked = Settings.Default.DisplayRequired,
                ToolTipText = Strings.Tooltip_KeepScreenOn
            };
            _menuItemDisplayRequired.Click += Click_DisplayRequired;

            // "Block sleep on lid close" exists wherever it does something: on a lid, in both
            // sleep modes (the power-scheme write is sleep-mode-agnostic). Lid-less machines get
            // a disabled placeholder instead, so the option's absence explains itself and the
            // menu shape stays the same on every device.
            if (PowerPlatform.LidPresent)
            {
                _menuItemBlockLidSleep = new ToolStripMenuItem(Strings.TrayMenu_BlockLidSleep)
                {
                    Checked = Settings.Default.BlockLidSleep,
                    ToolTipText = Strings.Tooltip_BlockLidSleep
                };
                _menuItemBlockLidSleep.Click += Click_BlockLidSleep;
            }
            var lidItem = _menuItemBlockLidSleep ?? new ToolStripMenuItem(Strings.TrayMenu_NoLidDetected)
            {
                Enabled = false, // grayed on purpose: a real capability failure, not an app state
                ToolTipText = Strings.Tooltip_NoLidDetected
            };

            // Activity simulation: the continuous presence modes are plain SendInput and work
            // on any machine; the event-driven "prevent sleep attempts" mode only exists on
            // Modern Standby, where sleep triggers survive power requests. The parent tooltip
            // states why (the S0 battery cliff being the killer case); each choice carries
            // its own short descriptive tooltip.
            _subSimulateActivity[0] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityOff)
            { ToolTipText = Strings.Tooltip_SimulateActivityOff };
            if (PowerPlatform.SleepMode == SleepMode.ModernStandby)
                _subSimulateActivity[1] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityPrevent)
                { ToolTipText = Strings.Tooltip_SimulateActivityPrevent };
            _subSimulateActivity[2] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityPresence)
            { ToolTipText = Strings.Tooltip_SimulateActivityPresence };
            _subSimulateActivity[3] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityReal)
            { ToolTipText = Strings.Tooltip_SimulateActivityReal };
            for (int mode = 0; mode < _subSimulateActivity.Length; mode++)
            {
                if (_subSimulateActivity[mode] == null)
                    continue;
                int captured = mode; // closure per item
                _subSimulateActivity[mode].Click += (s, e) => UserSimulateActivity = captured;
            }
            _menuItemSimulateActivity = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivity)
            {
                ToolTipText = Strings.Tooltip_SimulateActivity
            };
            _menuItemSimulateActivity.DropDownItems.AddRange(
                _subSimulateActivity.Where(item => item != null).ToArray<ToolStripItem>());

            // Sleep-mode indicator: non-interactive info line at the very top (issue #8).
            // The mode cannot change without a reboot, so the text is fixed for the run.
            var modeText = PowerPlatform.SleepMode == SleepMode.ModernStandby ? Strings.TrayMenu_SleepModeModern
                        : PowerPlatform.SleepMode == SleepMode.Classic ? Strings.TrayMenu_SleepModeClassic
                        : Strings.TrayMenu_SleepModeUnknown;
            var modeIndicator = new ToolStripControlHost(new Label
            {
                Text = modeText,
                AutoSize = true,
                Enabled = false, // grayed on purpose: informational, not interactive
                Margin = new Padding(8, 4, 8, 4)
            });

            // Initialize context menu with created items. Order: the sleep-mode indicator,
            // then the sleep-behavior options (lid first - the most sleep-mode-coupled one,
            // and its disabled "No lid detected" placeholder then sits at the group's edge),
            // then app watching as its own group, then app lifecycle settings with the master
            // switch closing the actable region, and Close under the final separator.
            _trayIcon.ContextMenuStrip = new ContextMenuStrip();
            _trayIcon.ContextMenuStrip.Items.Add(modeIndicator);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(lidItem);
            _trayIcon.ContextMenuStrip.Items.Add(_menuItemDisplayRequired);
            _trayIcon.ContextMenuStrip.Items.Add(_menuItemSimulateActivity);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(_menuItemConfigureApps);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(_menuItemAutoStart);
            _trayIcon.ContextMenuStrip.Items.Add(_menuItemEnabled);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(menuItemClose);
        }

        /// <summary> The single UI render: menu checked states, icon and the theme watcher - all from the current state. </summary>
        private void RefreshFromState()
        {
            int index = Array.IndexOf(Enum.GetValues(typeof(EnableTime)), _userEnableTime);
            if (index >= 0 && index < _subEnabled.Length)
                _subEnabled[index].Checked = true;
            _subEnabled[5].Checked = _controller.EffectivePreventSleep;
            
            _menuItemDisplayRequired.Checked = _controller.KeepScreenOn;
            _menuItemConfigureApps.Checked = IsWatchingFeatureActive;
            if (_menuItemBlockLidSleep != null)
            {
                _menuItemBlockLidSleep.Checked = _controller.BlockLidSleep;
                // Principle: menu items are ALWAYS reconfigurable; behavior is gated on the
                // user-enabled state, not the menu. The item grays out only for a real refusal:
                // the override is wanted AND the power APIs rejected it while prevention was
                // active. "Not applied right now because NoSleep is disabled" is normal and
                // must never disable the item - the setting applies on the next enable.
                _menuItemBlockLidSleep.Enabled = !_controller.BlockLidSleep || !_controller.LidOverrideFailed;
            }
            for (int mode = 0; mode < _subSimulateActivity.Length; mode++)
            {
                if (_subSimulateActivity[mode] != null) // slot 1 is S0-only and null elsewhere
                    _subSimulateActivity[mode].Checked = (int)_controller.Activity == mode;
            }

            // The color mode watcher is only needed while the inactive icon is displayed.
            _themeWatchTimer.Enabled = !EffectivePreventSleep;
            if (EffectivePreventSleep)
                _trayIcon.Icon = Resources.TrayIcon;
            else
                UpdateInactiveTrayIcon();
        }
    }
}
