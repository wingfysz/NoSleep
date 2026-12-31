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
    public enum EnableTime
    {
        Minutes30 = 30,
        Minutes60 = 60,
        Minutes120 = 120,
        Minutes300 = 300,
        Minutes600 = 600,
    }

    internal partial class TrayIcon : ApplicationContext
    {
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
        private readonly CountdownTimer _countdownTimer;

        /// <summary> User-controlled watched apps list. </summary>
        public BindingList<AppEntry> WatchedApps { get; }

        #region USER SETTINGS - feed the controller 
        // TODO：no need to save a copy , use controller's state var directly;
        // TODO: save states only for UI

        private EnableTime? _userEnableTime;
        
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
            InitializeUi();
            _trayIcon.Visible = true;

            // Domains. Wired after the UI exists: state transitions below refresh the menu and icon.
            // Routing: Modern Standby machines get the S0 backend, everything else keeps the classic one.
            // Interval settings are read once here (startup), like every other setting.
            _appMonitor = new AppMonitor(WatchedApps, Settings.Default.WatchAppsIntervalMs);
            _countdownTimer = new CountdownTimer();
            var backend = PowerPlatform.SleepMode == SleepMode.ModernStandby
                ? (ISleepBackend)new ModernStandbyBackend(Settings.Default.RefreshIntervalMs,
                                                           Settings.Default.JiggleIntervalMs,
                                                           Settings.Default.JiggleJitterPercent)
                : new ExecutionStateBackend(Settings.Default.RefreshIntervalMs,
                                            Settings.Default.JiggleIntervalMs,
                                            Settings.Default.JiggleJitterPercent);
            _controller = new SleepController(backend, _appMonitor, _countdownTimer);
            _controller.StateChanged += (s, e) => RefreshFromState();

            // Apply initial state. The null guards mean "the capability exists on this machine"
            // (lid override needs a lid); activity simulation works everywhere. Order matters only
            // in that SetUserEnabled/SyncWatching below gate the app scanner (optimistic while off
            // - see AppMonitor); Apply evaluates.
            _controller.SetKeepScreenOn(Settings.Default.DisplayRequired);
            if (_menuItemBlockLidSleep != null)
                _controller.SetBlockLidSleep(Settings.Default.BlockLidSleep);
            _controller.SetActivity(ValidatedActivity());
            _controller.UserEnable(false);
            SyncWatching();
            _controller.Apply();
        }
    }
}
