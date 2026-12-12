// Feature checks for the loaded APIShared build, so a test plugin can fail with a clear message instead of a
// TypeLoadException when it runs against an older APIShared.
using System;
using APIShared.Automation;

namespace Testkit.Harness
{
    public static class ApiFeatures
    {
        /// <summary>True if the loaded APIShared has SkirmishStartOptions (custom lords, castles, start positions,
        /// teams, game speed; APIShared 0.85.0 and later).</summary>
        public static bool HasSkirmishStartOptions =>
            typeof(AutomationRun).Assembly.GetType("APIShared.Automation.SkirmishStartOptions", false) != null;

        /// <summary>Version of the loaded APIShared assembly, for log lines.</summary>
        public static Version ApiSharedVersion => typeof(AutomationRun).Assembly.GetName().Version;
    }
}
