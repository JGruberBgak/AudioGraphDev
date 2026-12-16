using System;

namespace Graphity
{
    public enum DspOp { Oscillator, ClipPlayer, Gain, Mix, Output, Log, } // append only: serialized as ints

    public enum Waveform { Sine, Saw, Square, Triangle, }

    /// <summary>
    /// One compiled node. The importer flattens the editor graph into a list of these,
    /// sorted so every node comes after the nodes it reads from (the last one is the Output).
    /// inputA / inputB are indices into that list, which are also the indices of the
    /// scratch buffers the inputs wrote into. -1 means "not connected" (silence).
    ///
    /// Blittable on purpose: it's copied into a NativeArray and read on the audio thread.
    /// </summary>
    [Serializable]
    public struct DspNodeDesc
    {
        public DspOp op;
        public int resource; // ClipPlayer: its first clip in GraphityAudioGraph's clip list (it owns clipCount in a row)
        public int inputA;
        public int inputB;

        // Meaning depends on op:
        //   Oscillator: param0 = frequency (Hz), param1 = amplitude
        //   Gain:       param0 = gain
        //   Mix:        param0 = gain A, param1 = gain B
        //   Log:        resource = index into GraphityAudioGraph's message list; makes no sound
        public float param0;
        public float param1;

        public Waveform waveform;

        // ClipPlayer: when the clip runs out, start again from its first sample (the node's Loop input).
        public bool loop;
        // ClipPlayer: how many clips it holds, and which one plays (its Index input; wraps around, read on each pass).
        public int clipCount;
        public int clipIndex;
        // ClipPlayer: crossfade lengths in seconds, used on every retrigger and loop (the node's Fade In / Fade Out inputs).
        public float fadeIn;
        public float fadeOut;
        // ClipPlayer: start mid-clip, where it would be had it started on beat 0 and looped since (the Seek to Metric input).
        public bool seekToMetric;

        // Trigger routing (see Routing.cs). Idle = something is wired to Play, so it waits to be started;
        // Playing = nothing wired, runs from the first frame.
        public NodeState initialState;
        // Routes run when this node emits NodeEvent.Started (its "On Play" output).
        public RouteRange onStarted;
    }
}
