using UnityEngine;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// One colour per kind of value. Used for port/wire colours (GraphityDataTypeStyleMapper) and dial colours
    /// (KnobBinding), so a value looks the same everywhere it appears.
    internal static class GraphityColors
    {
        public static readonly Color Signal    = new(0.25f, 0.85f, 0.55f); // mint green
        public static readonly Color Frequency = new(0.68f, 0.35f, 1.00f); // purple
        public static readonly Color Gain      = new(0.60f, 1.00f, 0.10f); // bright lime green
        public static readonly Color Amplitude = new(1.00f, 0.70f, 0.15f); // amber
    }
}
