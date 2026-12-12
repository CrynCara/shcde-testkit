// Decides when a game that sits idle in the main menu should be closed. Pure logic without Unity, so it can be
// unit tested; MenuWatchdog feeds it the game state and carries out its answers.
//
//   Update(now, inMenu, userActive) is called regularly (for example every half second) with a monotonic time.
//   - The idle time starts when the main menu is shown and nobody is using the game; leaving the menu or user
//     input resets it.
//   - Once the idle time reaches Limit the answer is Quit (once). From then on the state no longer matters: a
//     quit cannot be taken back.
//   - ForceAfter later (if greater than zero) the answer is Force (once): the game did not exit by itself.
using System;

namespace Testkit.Harness
{
    public enum MenuIdleAction
    {
        /// <summary>Nothing to do.</summary>
        None,
        /// <summary>The idle time has just started (main menu shown, nobody using the game).</summary>
        Started,
        /// <summary>The idle limit is reached: close the game now.</summary>
        Quit,
        /// <summary>The game is still running ForceAfter after Quit: end the process.</summary>
        Force,
    }

    public sealed class MenuIdleClock
    {
        private TimeSpan? _idleSince;
        private TimeSpan? _quitAt;
        private bool _forced;

        /// <param name="limit">Idle time in the main menu before the game is closed; must be greater than zero.</param>
        /// <param name="forceAfter">Time after Quit before Force; zero or less never forces.</param>
        public MenuIdleClock(TimeSpan limit, TimeSpan forceAfter)
        {
            if (limit <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(limit), "must be greater than zero");
            Limit = limit;
            ForceAfter = forceAfter;
        }

        public TimeSpan Limit { get; }
        public TimeSpan ForceAfter { get; }
        public bool QuitRequested => _quitAt.HasValue;

        /// <summary>Idle time so far at <paramref name="now"/> (zero when not idle).</summary>
        public TimeSpan IdleFor(TimeSpan now) => _idleSince.HasValue ? now - _idleSince.Value : TimeSpan.Zero;

        public MenuIdleAction Update(TimeSpan now, bool inMenu, bool userActive)
        {
            if (_quitAt.HasValue)
            {
                if (_forced || ForceAfter <= TimeSpan.Zero || now - _quitAt.Value < ForceAfter) return MenuIdleAction.None;
                _forced = true;
                return MenuIdleAction.Force;
            }
            if (!inMenu || userActive)
            {
                _idleSince = null;
                return MenuIdleAction.None;
            }
            if (!_idleSince.HasValue)
            {
                _idleSince = now;
                return MenuIdleAction.Started;
            }
            if (now - _idleSince.Value < Limit) return MenuIdleAction.None;
            _quitAt = now;
            return MenuIdleAction.Quit;
        }
    }
}
