using System;

namespace NoSleep
{
    /// <summary>
    /// The app's state machine and the single source of truth: combines user intent with the
    /// app-watch result into the effective prevent-sleep state, and drives the routed
    /// prevention backend. All inputs flow through the Set* methods; every change re-applies
    /// and raises <see cref="StateChanged"/> for the UI to re-render from.
    /// </summary>
    internal sealed class SleepController : IDisposable
    {
        private readonly ISleepBackend _backend;
        private readonly AppMonitor _monitor;
        private readonly CountdownTimer _countdownTimer;
        private readonly SleepOptions _options = new SleepOptions();

        public SleepController(ISleepBackend backend, AppMonitor monitor, CountdownTimer countdownTimer)
        {
            _backend = backend;
            _monitor = monitor;
            _monitor.AnyRunningChanged += (s, e) => Apply();
            _countdownTimer = countdownTimer;
            _countdownTimer.Complete += (s, e) => UserEnable(false);
        }

        #region User

        private bool _userEnabled;

        public void UserEnable(bool value)
        {
            if (_userEnabled == value)
                return;
            _userEnabled = value;
            _countdownTimer.Stop();
            Apply();
        }
        
        public void UserEnable(EnableTime value) 
        {
            _countdownTimer.Start(TimeSpan.FromMinutes((int)value));
            _userEnabled = true;
            Apply();
        }

        #endregion

        #region Options

        public bool KeepScreenOn => _options.KeepDisplayOn;

        public bool BlockLidSleep => _options.BlockLidSleep;

        public ActivityMode Activity => _options.Activity;

        public void SetKeepScreenOn(bool value)
        {
            if (_options.KeepDisplayOn == value)
                return;
            _options.KeepDisplayOn = value;
            Apply();
        }

        public void SetBlockLidSleep(bool value)
        {
            if (_options.BlockLidSleep == value)
                return;
            _options.BlockLidSleep = value;
            Apply();
        }

        public void SetActivity(ActivityMode mode)
        {
            if (_options.Activity == mode)
                return;
            _options.Activity = mode;
            Apply();
        }
        
        #endregion

        #region Monitor

        /// <summary> Whether the apps-watching feature currently gates prevention (watching enabled AND list non-empty). </summary>
        private bool _watchingActive;
        public bool WatchingActive => _watchingActive;

        public void SetWatchingActive(bool value)
        {
            if (_watchingActive == value)
                return;
            _watchingActive = value;
            _monitor.SetActive(_watchingActive);
            Apply();
        }

        #endregion
        
        /// <summary> True when the lid override is wanted but the power APIs refused it while
        /// prevention was active. </summary>
        public bool LidOverrideFailed => _backend.LidOverrideFailed;
        /// <summary> Same formula as 1.5.x: enabled, and (not watching, or a watched app is running). </summary>
        public bool EffectivePreventSleep => _userEnabled || (WatchingActive && _monitor.AnyRunning);

        /// <summary> Raised on the UI thread after every state transition. </summary>
        public event EventHandler StateChanged;

        /// <summary> Re-evaluate the effective state and reconcile the backend. Idempotent. </summary>
        public void Apply()
        {
            if (EffectivePreventSleep)
                _backend.Arm(_options);
            else
                _backend.Disarm();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            _backend.Disarm();
            _backend.Dispose();
            _monitor.Dispose();
            _countdownTimer.Dispose();
        }
    }
}
