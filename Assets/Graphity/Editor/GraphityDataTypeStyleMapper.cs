using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// Gives AudioSignal ports and wires their own colour/icon so audio routing stands out from control values.
    [DataTypeStyleMapper(typeof(AudioDesignerGraph))]
    public class GraphityDataTypeStyleMapper : DataTypeStyleMapper
    {
        public GraphityDataTypeStyleMapper()
        {
            var icon = EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D;
            Register(typeof(AudioSignal), icon, new Color(0.25f, 0.85f, 0.55f));
        }
    }
}
