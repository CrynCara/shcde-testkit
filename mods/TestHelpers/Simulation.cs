// Runs short work inside the simulation with AutomationRun.InSimulation and retries while the engine is busy.
//
// InSimulation takes the engine monitor for at most 100 ms and throws "Simulation is busy ..." if it cannot get
// it. While the game runs that happens now and then, so a test step should simply try again next frame.
using System;
using System.Collections.Generic;
using APIShared.Automation;
using APIShared;

namespace Testkit.Harness
{
    public static class Simulation
    {
        public const int DefaultAttempts = 300;
        private const string BusyMessage = "Simulation is busy";

        /// <summary>
        /// Calls <paramref name="action"/> inside the simulation and hands the value to <paramref name="done"/>.
        /// Waits one frame after each busy attempt. After <paramref name="maxAttempts"/> busy attempts, or on any
        /// other error, the exception leaves the iterator and fails the Automation step.
        /// </summary>
        /// <example><code>
        /// int lord = 0;
        /// foreach (var w in Simulation.Run(run, mission, () => (int)GamePlayerManagerAPI.Instance.GetAILord(2), v => lord = v))
        ///     yield return w;
        /// </code></example>
        public static IEnumerable<AutomationWait> Run<T>(AutomationRun run, MissionContext mission, Func<T> action, Action<T> done,
            int maxAttempts = DefaultAttempts)
        {
            if (run == null) throw new ArgumentNullException(nameof(run));
            if (action == null) throw new ArgumentNullException(nameof(action));
            for (int attempt = 1; ; attempt++)
            {
                bool ok = false;
                T value = default;
                try
                {
                    value = run.InSimulation(mission, action);
                    ok = true;
                }
                catch (InvalidOperationException e) when (attempt < maxAttempts && IsBusy(e)) { }
                if (ok)
                {
                    done?.Invoke(value);
                    yield break;
                }
                yield return AutomationWait.NextFrame;
            }
        }

        /// <summary>Same as <see cref="Run{T}"/> for work without a result.</summary>
        public static IEnumerable<AutomationWait> Run(AutomationRun run, MissionContext mission, Action action,
            int maxAttempts = DefaultAttempts)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            return Run(run, mission, () => { action(); return true; }, null, maxAttempts);
        }

        /// <summary>True for the exception InSimulation throws when the engine monitor is taken.</summary>
        public static bool IsBusy(Exception e) =>
            e is InvalidOperationException && e.Message != null && e.Message.StartsWith(BusyMessage, StringComparison.Ordinal);
    }
}
