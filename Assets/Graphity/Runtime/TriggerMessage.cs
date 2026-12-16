using Unity.IntegerTime;

namespace Graphity
{
    /// <summary>
    /// Fires one trigger on a playing GraphityAudioGraph. Every node whose Play input is wired
    /// (directly or through other nodes' "On Play") to that trigger starts on the exact frame.
    /// Send with GraphityAudioGraph.Trigger, or ControlContext.builtIn.SendMessage.
    /// </summary>
    public struct TriggerMessage
    {
        public int trigger;        // trigger ID, from GraphityAudioGraph.FindTrigger
        public DiscreteTime? when; // null = start of the next block; otherwise this instance's playback time
        // null = inherit the Trigger node's Quantize setting. Beat/Bar: wait for the first beat/bar
        // at or after `when` (or now) on this instance's transport, to the sample.
        public Quantize? quantize;
    }
}
