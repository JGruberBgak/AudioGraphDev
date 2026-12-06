using System;

namespace Graphity
{
    /// <summary>
    /// simple declaration of a trigger
    /// </summary>
    [Serializable]
    public struct QueueTrigger { }
    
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

    // Named control values. Each is just a float, but as its own type it gets its own port colour and
    // only connects to ports of the same kind (a Frequency can't be wired into a Gain).
    // [Serializable] is required: Graph Toolkit saves the value typed into an unconnected port.
    [Serializable] public struct AudioGain { public float Gain; }           // linear gain, 1 = unity
    [Serializable] public struct AudioFrequency { public float Frequency; } // Hz
    //[Serializable] public struct AudioAmplitude { public float Amplitude; } // linear, 0..1
}

