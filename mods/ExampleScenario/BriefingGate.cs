// Decision logic for the briefing screen that follows a skirmish start (pure, unit-tested).
//
// After the skirmish has started the game shows a briefing (map title, lord portraits) and the simulation
// does not advance until it is closed. The scenario waits a short time for the screen to appear, closes it
// with the game's own resume command, and carries on without it when none appears.
namespace Testkit.ExampleScenario
{
    public enum BriefingDecision
    {
        /// <summary>Keep waiting: no briefing yet and the grace period has not run out.</summary>
        Wait,
        /// <summary>The briefing is showing: close it.</summary>
        Close,
        /// <summary>No briefing appeared within the grace period: continue without closing anything.</summary>
        Skip
    }

    public static class BriefingGate
    {
        public static BriefingDecision Decide(bool briefingVisible, double secondsSinceMissionStart, double graceSeconds)
        {
            if (briefingVisible) return BriefingDecision.Close;
            return secondsSinceMissionStart >= graceSeconds ? BriefingDecision.Skip : BriefingDecision.Wait;
        }
    }
}
