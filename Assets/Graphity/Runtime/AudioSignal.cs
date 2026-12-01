using System;

namespace Graphity
{
    /// <summary>
    /// Port type for audio-rate connections in the Graphity graph editor.
    ///
    /// This type deliberately carries NO samples. Graph Toolkit is editor-only and never runs
    /// on the audio thread, so a wire between two ports is only a description of routing.
    /// The type exists so that:
    ///   - audio outputs can only connect to audio inputs (Graph Toolkit type-checks ports),
    ///   - audio wires get their own colour/icon (see GraphityDataTypeStyleMapper),
    ///   - the importer knows which connections to compile into DSP buffers.
    ///
    /// The actual samples live in the buffers that GraphityAudioGraph allocates at runtime.
    /// </summary>
    [Serializable]
    public struct AudioSignal { }
}
