using Unity.IntegerTime;

namespace Graphity
{
    /// <summary>
    /// Changes one parameter slot of one compiled node on a playing GraphityAudioGraph.
    /// Send with GraphityAudioGraph.SetParameter, or ControlContext.builtIn.SendMessage.
    ///
    /// Slots:  Oscillator 0 = frequency, 1 = amplitude | Gain 0 = gain
    ///         Mix 0 = gain A, 1 = gain B              | ClipPlayer 0 = gain
    /// </summary>
    public struct ParamMessage
    {
        public int node;           // index into the compiled node list
        public int slot;           // 0 = param0, 1 = param1
        public float value;        // the new value
        public float rampSeconds;  // glide time from the current value; 0 = jump
        public DiscreteTime? when; // null = as soon as possible; otherwise this instance's playback time
    }
}
