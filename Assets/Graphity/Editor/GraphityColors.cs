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
        //public static readonly Color Amplitude = new(0.03f, 1.00f, 0.82f); // cyan
        public static readonly Color Clip      = new(0.98f, 0.75f, 0.03f); // yellow
        public static readonly Color Trigger   = new(1.00f, 1.00f, 1.00f); // white
        public static readonly Color Tempo     = new(1.00f, 0.55f, 0.10f); // orange: toolbar tempo slider and downbeat flash
    }
}
