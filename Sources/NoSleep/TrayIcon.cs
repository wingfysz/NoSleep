using NoSleep.Properties;
using System;
using System.ComponentModel;
using System.Linq;
using System.Windows.Forms;

namespace NoSleep
{
    /// <summary>
    /// UI shell: tray icon + context menu. Holds no prevention logic - user actions are
    /// written into the settings and pushed into the <see cref="SleepController"/>, and all
    /// visuals are re-rendered from the controller's StateChanged event (one-way data flow).
    /// </summary>
    internal partial class TrayIcon : ApplicationContext
    {
        // --- UI elements ---
        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _menuItem_ConfigureApps;
        private ToolStripMenuItem _menuItem_Enabled;
        private readonly ToolStripMenuItem[] _sub_Enabled = new ToolStripMenuItem[7];
        private ToolStripMenuItem _menuItem_DisplayRequired;
        private ToolStripMenuItem _menuItem_BlockLidSleep;
        private ToolStripMenuItem _menuItem_SimulateActivity;
        private readonly ToolStripMenuItem[] _sub_SimulateActivity = new ToolStripMenuItem[4];
        private ToolStripMenuItem _menuItem_AutoStart;
        // --- Timers ---
        /// <summary> While the inactive icon is shown: watches the Windows color mode to keep the "zzz" visible on dark taskbars. </summary>
        private readonly Timer _themeWatchTimer;
        /// <summary> Cadence of <see cref="_themeWatchTimer"/>; matches the app's other timers. </summary>
        private const int ThemePollIntervalMs = 10000;
        // --- Runtime state ---
        /// <summary> Last taskbar color mode answer; the poll tick compares against it to skip redundant updates. </summary>
        private bool? _taskbarLight;

        // --- domains ---
        private readonly SleepController _controller;
        private readonly AppMonitor _appMonitor;
        public enum EnableOption
        {
            Infinite = -1,
            Disable = 0,
            Minutes30 = 30,
            Minutes60 = 60,
            Minutes120 = 120,
            Minutes300 = 300,
            Minutes600 = 600,
        }

        /// <summary> User-controlled watched apps list. </summary>
        public BindingList<AppEntry> WatchedApps { get; }

        #region USER SETTINGS - feed the controller

        /// <summary> Whether apps watching is enabled at all. </summary>
        public bool UserWatchingEnabled
        {
            get => Settings.Default.WatchedAppsEnabled;
            set
            {
                if (Settings.Default.WatchedAppsEnabled == value)
                    return;
                Settings.Default.WatchedAppsEnabled = value;
                Settings.Default.Save();
                SyncWatching();
            }
        }
        /// <summary> Whether the display is kept on while prevention is active. </summary>
        public bool UserKeepScreenOn
        {
            get => Settings.Default.DisplayRequired;
            set
            {
                if (Settings.Default.DisplayRequired == value)
                    return;
                Settings.Default.DisplayRequired = value;
                Settings.Default.Save();
                _controller.SetKeepScreenOn(value);
            }
        }
        /// <summary> Whether closing the lid must not put the machine to sleep while prevention
        /// is active (any machine with a lid, both sleep modes; lid-less machines show a
        /// disabled "No lid detected" line instead of this item). </summary>
        public bool UserBlockLidSleep
        {
            get => Settings.Default.BlockLidSleep;
            set
            {
                if (Settings.Default.BlockLidSleep == value)
                    return;
                Settings.Default.BlockLidSleep = value;
                Settings.Default.Save();
                _controller.SetBlockLidSleep(value);
            }
        }

        private EnableOption _enableOption = EnableOption.Disable;
        public EnableOption UserEnableOption
        {
            get => _enableOption;
            private set
            {
                _enableOption = value;
                _controller.SetEnabledCountDownMinutes((int)value);
            }
        }

        /// <summary> Activity simulation mode: 0 = off, 1 = prevent sleep attempts (Modern
        /// Standby only; away mode covers every classic trigger), 2 = simulate user presence
        /// (invisible), 3 = move the mouse (visible). Persisted as an int; invalid hand-edited
        /// values fall back to Off. </summary>
        public int UserSimulateActivity
        {
            get => (int)ValidatedActivity();
            set
            {
                int current = (int)ValidatedActivity();
                if (current == value)
                    return;
                Settings.Default.SimulateActivity = value;
                Settings.Default.Save();
                _controller.SetActivity(ValidatedActivity());
            }
        }

        private ActivityMode ValidatedActivity()
        {
            var mode = (ActivityMode)Settings.Default.SimulateActivity;
            return Enum.IsDefined(typeof(ActivityMode), mode) ? mode : ActivityMode.Off;
        }
        public bool UserAutoStart
        {
            get => Tools.AutostartCheck();
            set
            {
                if (value)
                    Tools.AutostartEnable();
                else
                    Tools.AutostartDisable();
            }
        }
        #endregion

        #region EFFECTIVE STATES (read-only for UI)
        /// <summary> If we effectively prevent sleep right now? </summary>
        public bool EffectivePreventSleep => _controller.EffectivePreventSleep;
        /// <summary> If Apps watching feature is active right now? </summary>
        public bool IsWatchingFeatureActive =>
            Settings.Default.WatchedAppsEnabled && WatchedApps.Count > 0;
        #endregion

        // CONSTRUCTOR

        public TrayIcon()
        {
            // FIX: Initialize apps list, if it is not initialized (C# has it at null, if not initialized)
            if (Settings.Default.WatchedApps == null)
                Settings.Default.WatchedApps = new System.Collections.Specialized.StringCollection();

            // Self-heal a lid override left behind by a crashed previous run, before anything arms it again.
            LidOverride.Heal();

            // Load watched apps from settings; persist on every change
            WatchedApps = new BindingList<AppEntry>(AppsConfig.Load());
            WatchedApps.ListChanged += (s, e) =>
            {
                AppsConfig.Save(WatchedApps.ToList());
                SyncWatching(); // list edits may toggle the watching feature on/off
            };

            // Initialize the taskbar color mode watcher (runs only while the inactive icon is shown)
            _themeWatchTimer = new Timer { Interval = ThemePollIntervalMs };
            _themeWatchTimer.Tick += ThemeWatchTimer_Tick;

            // Initialize application
            Application.ApplicationExit += OnApplicationExit;
            InitializeComponent();
            _trayIcon.Visible = true;

            // Domains. Wired after the UI exists: state transitions below refresh the menu and icon.
            // Routing: Modern Standby machines get the S0 backend, everything else keeps the classic one.
            // Interval settings are read once here (startup), like every other setting.
            _appMonitor = new AppMonitor(WatchedApps, Settings.Default.WatchAppsIntervalMs);
            var backend = PowerPlatform.SleepMode == SleepMode.ModernStandby
                ? (ISleepBackend)new ModernStandbyBackend(Settings.Default.RefreshIntervalMs,
                                                           Settings.Default.JiggleIntervalMs,
                                                           Settings.Default.JiggleJitterPercent)
                : new ExecutionStateBackend(Settings.Default.RefreshIntervalMs,
                                            Settings.Default.JiggleIntervalMs,
                                            Settings.Default.JiggleJitterPercent);
            _controller = new SleepController(backend, _appMonitor);
            _controller.StateChanged += (s, e) => RefreshFromState();

            // Apply initial state. The null guards mean "the capability exists on this machine"
            // (lid override needs a lid); activity simulation works everywhere. Order matters only
            // in that SetUserEnabled/SyncWatching below gate the app scanner (optimistic while off
            // - see AppMonitor); Apply evaluates.
            _controller.SetKeepScreenOn(Settings.Default.DisplayRequired);
            if (_menuItem_BlockLidSleep != null)
                _controller.SetBlockLidSleep(Settings.Default.BlockLidSleep);
            _controller.SetActivity(ValidatedActivity());
            _controller.SetEnabled(false);
            SyncWatching();
            _controller.Apply();
        }

        private void InitializeComponent()
        {
            // Initialize Tray icon
            _trayIcon = new NotifyIcon
            {
                Text = Settings.Default.AppName,
                Icon = Resources.TrayIcon
            };
            _trayIcon.Click += Click_TrayIcon;

            // Create tray menu items
            var _MenuItem_Close = new ToolStripMenuItem(Strings.TrayMenu_Close);
            _MenuItem_Close.Click += (e, s) => Application.Exit();

            _menuItem_AutoStart = new ToolStripMenuItem(Strings.TrayMenu_Autostart)
            {
                Checked = UserAutoStart,
                ToolTipText = Strings.Tooltip_Autostart
            };
            _menuItem_AutoStart.Click += Click_AutoStart;

            _menuItem_ConfigureApps = new ToolStripMenuItem(Strings.TrayMenu_ConfigureApps)
            {
                Checked = IsWatchingFeatureActive,
                ToolTipText = Strings.Tooltip_ConfigureApps
            };
            _menuItem_ConfigureApps.Click += Click_ConfigureApps;

            _sub_Enabled[0] = new ToolStripMenuItem(Strings.TrayMenu_EnableInfinit);
            _sub_Enabled[1] = new ToolStripMenuItem(Strings.TrayMenu_Enable30);
            _sub_Enabled[2] = new ToolStripMenuItem(Strings.TrayMenu_Enable60);
            _sub_Enabled[3] = new ToolStripMenuItem(Strings.TrayMenu_Enable120);
            _sub_Enabled[4] = new ToolStripMenuItem(Strings.TrayMenu_Enable300);
            _sub_Enabled[5] = new ToolStripMenuItem(Strings.TrayMenu_Enable600);
            _sub_Enabled[6] = new ToolStripMenuItem(Strings.TrayMenu_Disable);
            for (int mode = 0; mode < _sub_Enabled.Length; mode++)
            {
                if (_sub_Enabled[mode] == null)
                    continue;
                int captured = mode;
                _sub_Enabled[captured].Click += (s, e) => UserEnableOption = (EnableOption) captured;
            }
            
            _menuItem_Enabled = new ToolStripMenuItem(Strings.TrayMenu_Enabled)
            {
                ToolTipText = Strings.Tooltip_Enabled
            };
            _menuItem_Enabled.DropDownItems.AddRange(
                _sub_Enabled.Where(item => item != null).ToArray());

            _menuItem_DisplayRequired = new ToolStripMenuItem(Strings.TrayMenu_KeepScreenOn)
            {
                Checked = Settings.Default.DisplayRequired,
                ToolTipText = Strings.Tooltip_KeepScreenOn
            };
            _menuItem_DisplayRequired.Click += Click_DisplayRequired;

            // "Block sleep on lid close" exists wherever it does something: on a lid, in both
            // sleep modes (the power-scheme write is sleep-mode-agnostic). Lid-less machines get
            // a disabled placeholder instead, so the option's absence explains itself and the
            // menu shape stays the same on every device.
            if (PowerPlatform.LidPresent)
            {
                _menuItem_BlockLidSleep = new ToolStripMenuItem(Strings.TrayMenu_BlockLidSleep)
                {
                    Checked = Settings.Default.BlockLidSleep,
                    ToolTipText = Strings.Tooltip_BlockLidSleep
                };
                _menuItem_BlockLidSleep.Click += Click_BlockLidSleep;
            }
            var lidItem = _menuItem_BlockLidSleep ?? new ToolStripMenuItem(Strings.TrayMenu_NoLidDetected)
            {
                Enabled = false, // grayed on purpose: a real capability failure, not an app state
                ToolTipText = Strings.Tooltip_NoLidDetected
            };

            // Activity simulation: the continuous presence modes are plain SendInput and work
            // on any machine; the event-driven "prevent sleep attempts" mode only exists on
            // Modern Standby, where sleep triggers survive power requests. The parent tooltip
            // states the why (the S0 battery cliff being the killer case); each choice carries
            // its own short descriptive tooltip.
            _sub_SimulateActivity[0] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityOff)
            { ToolTipText = Strings.Tooltip_SimulateActivityOff };
            if (PowerPlatform.SleepMode == SleepMode.ModernStandby)
                _sub_SimulateActivity[1] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityPrevent)
                { ToolTipText = Strings.Tooltip_SimulateActivityPrevent };
            _sub_SimulateActivity[2] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityPresence)
            { ToolTipText = Strings.Tooltip_SimulateActivityPresence };
            _sub_SimulateActivity[3] = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivityReal)
            { ToolTipText = Strings.Tooltip_SimulateActivityReal };
            for (int mode = 0; mode < _sub_SimulateActivity.Length; mode++)
            {
                if (_sub_SimulateActivity[mode] == null)
                    continue;
                int captured = mode; // closure per item
                _sub_SimulateActivity[mode].Click += (s, e) => UserSimulateActivity = captured;
            }
            _menuItem_SimulateActivity = new ToolStripMenuItem(Strings.TrayMenu_SimulateActivity)
            {
                ToolTipText = Strings.Tooltip_SimulateActivity
            };
            _menuItem_SimulateActivity.DropDownItems.AddRange(
                _sub_SimulateActivity.Where(item => item != null).ToArray());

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
            _trayIcon.ContextMenuStrip.Items.Add(_menuItem_DisplayRequired);
            _trayIcon.ContextMenuStrip.Items.Add(_menuItem_SimulateActivity);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(_menuItem_ConfigureApps);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(_menuItem_AutoStart);
            _trayIcon.ContextMenuStrip.Items.Add(_menuItem_Enabled);
            _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            _trayIcon.ContextMenuStrip.Items.Add(_MenuItem_Close);
        }
    }
}
