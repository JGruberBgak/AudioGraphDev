using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// Gives each Graphity value type its own port/wire colour. Colours live in GraphityColors so the dials match.
    [DataTypeStyleMapper(typeof(AudioDesignerGraph))]
    public class GraphityDataTypeStyleMapper : DataTypeStyleMapper
    {
        public GraphityDataTypeStyleMapper()
        {
            //var icon = EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D;
            Register(typeof(AudioSignal), (EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D), GraphityColors.Signal);

            Register(typeof(AudioGain), (EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D), GraphityColors.Gain);
            Register(typeof(AudioFrequency), (EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D), GraphityColors.Frequency);
            Register(typeof(AudioAmplitude), (EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D), GraphityColors.Amplitude);
        }
    }
}
