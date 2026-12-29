using System;
using System.Windows.Forms;

namespace NoSleep
{
    /// <summary>  
    /// A simple second-granularity countdown. Runs entirely on the UI thread (no cross-thread  
    /// sync needed, same as <see cref="JiggleScheduler"/> and <see cref="AppMonitor"/>).  
    /// Raises <see cref="Notify"/> once per elapsed minute while the countdown is running, and  
    /// <see cref="Complete"/> exactly once when it reaches zero - at which point the internal  
    /// timer stops itself so there is no further ticking or negative remaining time.  
    /// On the final tick only <see cref="Complete"/> fires, never a trailing <see cref="Notify"/>,  
    /// even if the remaining time happens to be an exact multiple of 60 seconds.  
    /// </summary>  
    internal sealed class CountdownTimer : IDisposable
    {
        private readonly Timer _timer;
        private TimeSpan _duration;
        private TimeSpan _remaining;
        private int _notifyCount;

        public event EventHandler Notify;
        public event EventHandler Complete;

        public TimeSpan Remaining => _remaining;

        public CountdownTimer()
        {
            _timer = new Timer { Interval = 1000 }; // 以 1 秒为粒度 tick  
            _timer.Tick += Tick;
        }

        public void Start(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(duration));
            _duration = duration;
            _remaining = duration;
            _notifyCount = 0;
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            _remaining = TimeSpan.Zero;
        }

        private void Tick(object sender, EventArgs e)
        {
            _remaining -= TimeSpan.FromSeconds(1);

            if (_remaining <= TimeSpan.Zero)
            {
                _timer.Stop();
                Complete?.Invoke(this, EventArgs.Empty);
                return;
            }

            var mins = (int)((_duration - _remaining).TotalSeconds / 60); // 已过整分钟
            if (mins <= _notifyCount)
                return;
            _notifyCount = mins;
            Notify?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() => _timer.Dispose();
    }
}