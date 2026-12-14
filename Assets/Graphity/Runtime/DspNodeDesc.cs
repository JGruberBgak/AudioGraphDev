using System;

namespace Graphity
{
    public enum DspOp { Oscillator, ClipPlayer, Gain, Mix, Output, } 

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
        public int resource; // ClipPlayer: what index into GraphityAudioGraph's clip list, -1 = none
        public int inputA;
        public int inputB;

        // Meaning depends on op:
        //   Oscillator: param0 = frequency (Hz), param1 = amplitude
        //   Gain:       param0 = gain
        //   Mix:        param0 = gain A, param1 = gain B
        public float param0;
        public float param1;

        public Waveform waveform;

        // Bit t set = trigger t starts this node. 0 = no trigger wired: runs from the start.
        // A ulong keeps the struct blittable; it caps a graph at 64 triggers.
        public ulong startMask;
    }
}
