using System;

namespace Graphity
{
    // ---- Trigger routing ----
    // Each node has a small state (NodeState). Triggers and node events are sources; the compiler turns every
    // trigger wire into a Route ("when this source happens, do this action to that node") and stores them in one
    // flat list, grouped by source (RouteRange). At runtime, firing a source walks its range and applies each
    // action, on the exact frame; a node that starts emits its own Started event, which walks its range in turn.
    //
    // Adding an event (e.g. a clip's Finished) = a new NodeEvent, a RouteRange for it on DspNodeDesc, and one line
    // where the realtime notices it. Adding an action (e.g. Stop) = a new NodeAction and a case in ApplyRoute.

    /// Where a node is in its life. Only nodes with a wired Play input ever sit in Idle.
    public enum NodeState : byte
    {
        Idle,    // waiting for a trigger: silent, and a clip's playback is paused at its start
        Playing, // running
    }

    /// Things a node can do that other nodes listen to. Each one is an output port in the editor.
    public enum NodeEvent : byte
    {
        Started, // "On Play": the node was just started (or restarted)
    }

    /// What a route does to its target node.
    public enum NodeAction : byte
    {
        Start, // (re)start: oscillator to phase 0, clip to its first sample, Log node logs
    }

    /// One wire's worth of behaviour: do `action` to node `target`. A Clip Player started through a TriggerVariable
    /// that's also wired into its Index gets that TriggerVariable's value with the start (setsIndex/index), so the
    /// trigger that fired picks the clip.
    [Serializable]
    public struct Route
    {
        public int target;        // index into the compiled node list
        public NodeAction action;
        public bool setsIndex;    // Start on a Clip Player: set its Index to `index` first
        public int index;
    }

    /// A source's routes: GraphityAudioGraph's route list, [first, first + count).
    [Serializable]
    public struct RouteRange
    {
        public int first;
        public int count;

        public static RouteRange Empty => new() { first = 0, count = 0 };
    }
}
