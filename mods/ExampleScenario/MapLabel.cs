// Pure helper: the map name part of the "mission is running" log line.
namespace Testkit.ExampleScenario
{
    internal static class MapLabel
    {
        /// <summary>
        /// " (name)" using the lifecycle name, else the game's current map name (a skirmish started from the
        /// lobby carries no lifecycle name, same fallback as the Observer), else an empty string so the
        /// log line does not show empty parentheses.
        /// </summary>
        public static string Suffix(string lifecycleName, string gameCurrentMapName)
        {
            if (!string.IsNullOrWhiteSpace(lifecycleName)) return " (" + lifecycleName + ")";
            if (!string.IsNullOrWhiteSpace(gameCurrentMapName)) return " (" + gameCurrentMapName + ")";
            return string.Empty;
        }
    }
}
