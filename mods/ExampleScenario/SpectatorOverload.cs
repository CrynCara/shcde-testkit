// Finds the spectator overload of AutomationRun.StartSkirmish by reflection.
//
// The overload StartSkirmish(string map, IEnumerable<AILords> opponents, int? peaceTimeMinutes,
// Action beforeLaunch, bool spectator) exists only in newer APIShared builds. Looking it up by reflection
// lets this mod build and run against an APIShared without it. Pure (no game references): compiled into
// mods/ExampleScenario.Tests too.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Testkit.ExampleScenario
{
    public static class SpectatorOverload
    {
        /// <summary>Public instance method <c>StartSkirmish</c> with the parameters
        /// (string, IEnumerable&lt;lordType&gt;, int?, Action, bool) returning IEnumerable&lt;waitType&gt;, or null if the type has none.</summary>
        public static MethodInfo Find(Type runType, Type lordType, Type waitType)
        {
            if (runType == null || lordType == null || waitType == null) return null;
            Type opponents = typeof(IEnumerable<>).MakeGenericType(lordType);
            Type result = typeof(IEnumerable<>).MakeGenericType(waitType);
            return runType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "StartSkirmish" && Matches(m.GetParameters(), opponents) &&
                                     result.IsAssignableFrom(m.ReturnType));
        }

        private static bool Matches(ParameterInfo[] p, Type opponents) =>
            p.Length == 5 &&
            p[0].ParameterType == typeof(string) &&
            p[1].ParameterType == opponents &&
            p[2].ParameterType == typeof(int?) &&
            p[3].ParameterType == typeof(Action) &&
            p[4].ParameterType == typeof(bool);
    }
}
