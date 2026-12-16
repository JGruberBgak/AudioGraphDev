using System;
using Unity.IntegerTime;

namespace Graphity
{
    /// Where a trigger lands on the transport grid.
    public enum Quantize { None, Beat, Bar, }

    /// <summary>
    /// The graph's tempo. Each playing instance runs its own silent transport clock on the audio thread,
    /// counted in frames, so beats, bars and quantized triggers land on an exact sample.
    /// Beat 0 (also bar 0) is the first frame the instance renders.
    /// </summary>
    [Serializable]
    public struct TransportSettings
    {
        public float bpm;
        public int beatsPerBar;

        public const float k_MinBpm = 1f;
        public const float k_MaxBpm = 999f;

        public static TransportSettings Default => new() { bpm = 120f, beatsPerBar = 4 };

        /// Out-of-range values replaced by the defaults/limits, so the audio thread never divides by zero.
        public TransportSettings Sanitized() => new()
        {
            bpm = bpm <= 0f ? 120f : Math.Min(Math.Max(bpm, k_MinBpm), k_MaxBpm),
            beatsPerBar = beatsPerBar <= 0 ? 4 : beatsPerBar,
        };
    }

    /// <summary>
    /// Changes the tempo of a playing instance on the audio thread, at `when` (to the sample) or from the
    /// start of its next block. The clock re-anchors on that frame, so the current beat position is kept and
    /// only the speed changes. Already-scheduled quantized triggers follow the new tempo (they're stored as
    /// beats, not frames). Send with GraphityAudioGraph.SetTempo.
    /// </summary>
    public struct TransportMessage
    {
        public float bpm;          // <= 0 keeps the current tempo
        public int beatsPerBar;    // <= 0 keeps the current meter
        public DiscreteTime? when; // null = start of the next block; otherwise this instance's playback time
    }
}
