using Unity.IntegerTime;

namespace Graphity
{
    /// <summary>
    /// Changes one parameter slot of one compiled node on a playing GraphityAudioGraph.
    /// Send with GraphityAudioGraph.SetParameter, or ControlContext.builtIn.SendMessage.
    ///
    /// Slots:  Oscillator 0 = frequency, 1 = amplitude | Gain 0 = gain
    ///         Mix 0 = gain A, 1 = gain B              | ClipPlayer 0 = gain, 2 = fade in, 3 = fade out (seconds),
    ///                                                 |            4 = loop (0 = off, anything else = on),
    ///                                                 |            5 = index (which clip of its list plays),
    ///                                                 |            6 = seek to metric (0 = off)
    ///
    /// The ClipPlayer slots 2-6 don't glide and ignore `when`: they're just stored, and read the next time the clip
    /// retriggers or reaches its loop point. A fade already running keeps the length it started with; changing loop
    /// never restarts the clip.
    /// </summary>
    public struct ParamMessage
    {
        public const int FadeInSlot = 2;  // ClipPlayer: Fade In, in seconds
        public const int FadeOutSlot = 3; // ClipPlayer: Fade Out, in seconds
        public const int LoopSlot = 4;    // ClipPlayer: Loop, 0 = off
        public const int IndexSlot = 5;   // ClipPlayer: Index, rounded to a whole number
        public const int SeekToMetricSlot = 6; // ClipPlayer: Seek to Metric, 0 = off

        public int node;           // index into the compiled node list
        public int slot;           // 0 = param0, 1 = param1, or a ClipPlayer slot (FadeInSlot ... SeekToMetricSlot)
        public float value;        // the new value
        public float rampSeconds;  // glide time from the current value; 0 = jump
        public DiscreteTime? when; // null = as soon as possible; otherwise this instance's playback time
    }
}
