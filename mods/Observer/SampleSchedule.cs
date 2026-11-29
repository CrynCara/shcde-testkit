// Pure scheduling and bookkeeping helpers: sample timing on the native map tick, the mission_end
// outcome, and a bounded event queue. No Unity, BepInEx or game references; also compiled into
// mods/Observer.Tests.
using System;
using System.Collections.Generic;

namespace Testkit.Observer
{
    public enum TickAction { None, Start, Sample }

    /// <summary>
    /// Sample timing for one mission. The first observed tick is t = 0 (mission_start); a sample is due at
    /// the first tick at or after each multiple of the interval. Paused time produces no ticks and therefore
    /// no samples. Used on the simulation thread only.
    /// </summary>
    public sealed class SampleSchedule
    {
        /// <summary>Script Extender's base simulation rate (DeterministicClock.BASE_TICKS_PER_SECOND).</summary>
        public const double TicksPerSecond = 40.0;

        private int _nextSampleAt;

        public SampleSchedule(int intervalTicks)
        {
            if (intervalTicks < 1) throw new ArgumentOutOfRangeException(nameof(intervalTicks));
            IntervalTicks = intervalTicks;
        }

        public int IntervalTicks { get; }
        public bool HasStart { get; private set; }
        public int StartTick { get; private set; }
        /// <summary>Elapsed ticks at the latest accepted tick; -1 before the first tick.</summary>
        public int LastElapsed { get; private set; } = -1;

        /// <summary>Interval in ticks for a configured number of game seconds (at least 1).</summary>
        public static int IntervalTicksFor(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return 1;
            double ticks = Math.Round(seconds * TicksPerSecond);
            return ticks >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)ticks);
        }

        /// <summary>Mission time in seconds for elapsed ticks.</summary>
        public static double Seconds(int elapsedTicks) => elapsedTicks / TicksPerSecond;

        /// <summary>Forward distance with signed wrap, same rule as APIShared SimulationClock.TryGetElapsedTicks.</summary>
        public static bool TryGetElapsed(int earlierTick, int currentTick, out int elapsed)
        {
            uint distance = unchecked((uint)(currentTick - earlierTick));
            elapsed = distance <= int.MaxValue ? (int)distance : 0;
            return distance <= int.MaxValue;
        }

        /// <summary>Advances with one native map tick and says what to record.</summary>
        public TickAction OnTick(int mapTick)
        {
            if (!HasStart)
            {
                HasStart = true;
                StartTick = mapTick;
                LastElapsed = 0;
                _nextSampleAt = IntervalTicks;
                return TickAction.Start;
            }
            if (!TryGetElapsed(StartTick, mapTick, out int elapsed) || elapsed < LastElapsed) return TickAction.None;
            LastElapsed = elapsed;
            if (elapsed < _nextSampleAt) return TickAction.None;
            long next = ((long)elapsed / IntervalTicks + 1) * IntervalTicks;
            _nextSampleAt = next > int.MaxValue ? int.MaxValue : (int)next;
            return TickAction.Sample;
        }
    }

    /// <summary>Derives mission_end reason and winners from per-player Vanilla win/loss codes.</summary>
    public static class MissionOutcome
    {
        public const int Unknown = -1, None = 0, Win = 1, Loss = 2;

        /// <param name="states">Index = player id (1..8); values are the codes above.</param>
        public static string Reason(int localPlayerId, IReadOnlyList<int> states)
        {
            if (states == null || localPlayerId < 1 || localPlayerId >= states.Count) return "unknown";
            switch (states[localPlayerId])
            {
                case Win: return "win";
                case Loss: return "loss";
                default: return "unknown";
            }
        }

        /// <summary>In a spectator game the local slot is an AI (slot 1), so its state says nothing about the
        /// outcome: the reason is "unknown". Winners are not affected.</summary>
        public static string ForSpectator(string reason, bool? spectator) =>
            spectator == true ? "unknown" : reason;

        public static List<int> Winners(IReadOnlyList<int> states)
        {
            var winners = new List<int>();
            if (states == null) return winners;
            for (int id = 1; id < states.Count; id++)
                if (states[id] == Win) winners.Add(id);
            return winners;
        }
    }

    /// <summary>
    /// Thread-safe FIFO with a capacity for droppable items: when full, the oldest droppable item is removed.
    /// Non-droppable items (mission start/end, errors) are always kept.
    /// </summary>
    public sealed class BoundedQueue<T>
    {
        private readonly LinkedList<T> _items = new LinkedList<T>();
        private readonly Func<T, bool> _droppable;
        private readonly int _maxDroppable;
        private int _droppableCount;

        public BoundedQueue(int maxDroppable, Func<T, bool> droppable)
        {
            if (maxDroppable < 1) throw new ArgumentOutOfRangeException(nameof(maxDroppable));
            _maxDroppable = maxDroppable;
            _droppable = droppable ?? throw new ArgumentNullException(nameof(droppable));
        }

        public int Count { get { lock (_items) return _items.Count; } }

        /// <summary>Adds an item; returns true if an older droppable item had to be removed.</summary>
        public bool Enqueue(T item)
        {
            lock (_items)
            {
                bool dropped = false;
                if (_droppable(item))
                {
                    if (_droppableCount >= _maxDroppable)
                    {
                        for (var node = _items.First; node != null; node = node.Next)
                        {
                            if (!_droppable(node.Value)) continue;
                            _items.Remove(node);
                            _droppableCount--;
                            dropped = true;
                            break;
                        }
                    }
                    _droppableCount++;
                }
                _items.AddLast(item);
                return dropped;
            }
        }

        /// <summary>
        /// Hands every queued item to <paramref name="handle"/> in order until the queue is empty (items added by
        /// <paramref name="handle"/> are included). Used by the normal drain and to flush synchronously at exit.
        /// An exception from <paramref name="handle"/> is not caught here; the item is already removed.
        /// Returns the number of items handled.
        /// </summary>
        public int DrainAll(Action<T> handle)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            int n = 0;
            while (TryDequeue(out var item)) { n++; handle(item); }
            return n;
        }

        public bool TryDequeue(out T item)
        {
            lock (_items)
            {
                var first = _items.First;
                if (first == null) { item = default(T); return false; }
                _items.RemoveFirst();
                item = first.Value;
                if (_droppable(item)) _droppableCount--;
                return true;
            }
        }
    }
}
