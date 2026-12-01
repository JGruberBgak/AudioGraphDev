%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!114 &1
MonoBehaviour:
  m_ObjectHideFlags: 61
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 0}
  m_Enabled: 1
  m_EditorHideFlags: 0
  m_Script: {fileID: 12501, guid: 0000000000000000e000000000000000, type: 0}
  m_Name: Test Audio Graph
  m_EditorClassIdentifier: UnityEditor.dll::Unity.GraphToolkit.Editor.Implementation.GraphObjectImp
  m_GraphModel:
    rid: 8736977059536961597
  references:
    version: 2
    RefIds:
    - rid: -2
      type: {class: , ns: , asm: }
    - rid: 2350728396226953289
      type: {class: VariableDeclarationModel, ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 10660683019256927629
          m_Value1: 8207667672297440429
        m_HashGuid:
          serializedVersion: 2
          Hash: 8d15d929b95af293ad04bf09437ee771
        m_Version: 2
        m_Name: New Variable
        m_UniqueId: 
        m_DataType:
          m_Identification: Graphity.AudioSignal, Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null
        m_IsExposed: 0
        m_Scope: 0
        m_ShowOnInspectorOnly: 0
        m_Tooltip: 
        m_InitializationValue:
          rid: 2350728396226953290
        m_Modifiers: 0
        m_VariableFlags: 0
    - rid: 2350728396226953290
      type: {class: 'Constant`1[[Graphity.AudioSignal, Assembly-CSharp]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data: {}
    - rid: 2350728396226953311
      type: {class: UserNodeModelImp, ns: Unity.GraphToolkit.Editor.Implementation, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 7096394437536009424
          m_Value1: 11539925183068108667
        m_HashGuid:
          serializedVersion: 2
          Hash: d04c648324757b627bf75b17d00c26a0
        m_Version: 2
        m_Position: {x: 787.06433, y: 226.8656}
        m_Title: 
        m_Tooltip: 
        m_NodePreviewModel:
          rid: -2
        m_State: 0
        m_InputConstantsById:
          m_KeyList:
          - In
          m_ValueList:
          - rid: 2350728396226953312
        m_PolymorphicPortSelections:
          m_KeyList: []
          m_ValueList: []
        m_InputPortInfos:
          expandedPortsById:
            m_KeyList: []
            m_ValueList: 
        m_OutputPortInfos:
          expandedPortsById:
            m_KeyList: []
            m_ValueList: 
        m_Collapsed: 0
        m_CurrentModeIndex: 0
        m_ElementColor:
          m_Color: {r: 0, g: 0, b: 0, a: 0}
          m_HasUserColor: 0
        m_Node:
          rid: 2350728396226953313
    - rid: 2350728396226953312
      type: {class: 'Constant`1[[Graphity.AudioSignal, Assembly-CSharp]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data: {}
    - rid: 2350728396226953313
      type: {class: AudioOutputNode, ns: Unity.GraphToolkit.Graphity.Editor, asm: Assembly-CSharp-Editor}
      data: 
    - rid: 8736977059536961597
      type: {class: GraphModelImp, ns: Unity.GraphToolkit.Editor.Implementation, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 9519213990210942272
          m_Value1: 4867194955757295623
        m_HashGuid:
          serializedVersion: 2
          Hash: 40b5736bb00a1b8407987c5606c08b43
        m_Name: 
        m_GraphNodeModels:
        - rid: 8736977059536961600
        - rid: 8736977240259559500
        - rid: 2350728396226953311
        m_GraphWireModels: []
        m_GraphStickyNoteModels: []
        m_GraphPlacematModels: []
        m_GraphVariableModels:
        - rid: 8736977059536961606
        - rid: 8736977059536961610
        - rid: 2350728396226953289
        m_GraphPortalModels: []
        m_SectionModels:
        - rid: 8736977059536961598
        m_LocalSubgraphs: []
        m_LastKnownBounds:
          serializedVersion: 2
          x: 148
          y: 174
          width: 811
          height: 145
        m_GraphElementMetaData:
        - m_Guid:
            m_Value0: 5667437692901155208
            m_Value1: 2883278622322827727
          m_HashGuid:
            serializedVersion: 2
            Hash: 886108e88dc8a64ecfa10778a1760328
          m_Category: 0
          m_Index: 0
        - m_Guid:
            m_Value0: 5019059058871397237
            m_Value1: 4088384080570335437
          m_HashGuid:
            serializedVersion: 2
            Hash: 756bbc369f47a745cdc0c1fba8dbbc38
          m_Category: 1
          m_Index: 0
        - m_Guid:
            m_Value0: 5213769138342109773
            m_Value1: 12460167847386403218
          m_HashGuid:
            serializedVersion: 2
            Hash: 4da2c65768075b4892d135f1a368ebac
          m_Category: 1
          m_Index: 1
        - m_Guid:
            m_Value0: 6882645196420839440
            m_Value1: 15610419029098216564
          m_HashGuid:
            serializedVersion: 2
            Hash: 1078b61f5711845f74bc65406659a3d8
          m_Category: 0
          m_Index: 1
        - m_Guid:
            m_Value0: 10660683019256927629
            m_Value1: 8207667672297440429
          m_HashGuid:
            serializedVersion: 2
            Hash: 8d15d929b95af293ad04bf09437ee771
          m_Category: 1
          m_Index: 2
        - m_Guid:
            m_Value0: 7096394437536009424
            m_Value1: 11539925183068108667
          m_HashGuid:
            serializedVersion: 2
            Hash: d04c648324757b627bf75b17d00c26a0
          m_Category: 0
          m_Index: 2
        m_Graph:
          rid: 8736977059536961599
    - rid: 8736977059536961598
      type: {class: SectionModel, ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 9909612866373644604
          m_Value1: 13416935650147589619
        m_HashGuid:
          serializedVersion: 2
          Hash: 3c71d70966048689f35d5249e38732ba
        m_Version: 2
        m_Items:
        - rid: 8736977059536961606
        - rid: 8736977059536961610
        - rid: 2350728396226953289
        m_Title: 
    - rid: 8736977059536961599
      type: {class: AudioDesignerGraph, ns: Unity.Graphity.Editor.Model, asm: Assembly-CSharp-Editor}
      data: 
    - rid: 8736977059536961600
      type: {class: UserNodeModelImp, ns: Unity.GraphToolkit.Editor.Implementation, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 5667437692901155208
          m_Value1: 2883278622322827727
        m_HashGuid:
          serializedVersion: 2
          Hash: 886108e88dc8a64ecfa10778a1760328
        m_Version: 2
        m_Position: {x: 432.28586, y: 174.29237}
        m_Title: 
        m_Tooltip: 
        m_NodePreviewModel:
          rid: -2
        m_State: 0
        m_InputConstantsById:
          m_KeyList:
          - Play Music
          - Music
          m_ValueList:
          - rid: 8736977059536961601
          - rid: 8736977240259559505
        m_PolymorphicPortSelections:
          m_KeyList: []
          m_ValueList: []
        m_InputPortInfos:
          expandedPortsById:
            m_KeyList: []
            m_ValueList: 
        m_OutputPortInfos:
          expandedPortsById:
            m_KeyList: []
            m_ValueList: 
        m_Collapsed: 0
        m_CurrentModeIndex: 0
        m_ElementColor:
          m_Color: {r: 0, g: 0, b: 0, a: 0}
          m_HasUserColor: 0
        m_Node:
          rid: 8736977059536961603
    - rid: 8736977059536961601
      type: {class: 'Constant`1[[System.Boolean, mscorlib]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Value: 0
    - rid: 8736977059536961603
      type: {class: MusicPlayerNode, ns: Unity.GraphToolkit.Graphity.Editor, asm: Assembly-CSharp-Editor}
      data: 
    - rid: 8736977059536961606
      type: {class: VariableDeclarationModel, ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 5019059058871397237
          m_Value1: 4088384080570335437
        m_HashGuid:
          serializedVersion: 2
          Hash: 756bbc369f47a745cdc0c1fba8dbbc38
        m_Version: 2
        m_Name: Play Music
        m_UniqueId: 
        m_DataType:
          m_Identification: System.Boolean, mscorlib
        m_IsExposed: 0
        m_Scope: 0
        m_ShowOnInspectorOnly: 0
        m_Tooltip: 
        m_InitializationValue:
          rid: 8736977059536961607
        m_Modifiers: 0
        m_VariableFlags: 0
    - rid: 8736977059536961607
      type: {class: 'Constant`1[[System.Boolean, mscorlib]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Value: 0
    - rid: 8736977059536961610
      type: {class: VariableDeclarationModel, ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 5213769138342109773
          m_Value1: 12460167847386403218
        m_HashGuid:
          serializedVersion: 2
          Hash: 4da2c65768075b4892d135f1a368ebac
        m_Version: 2
        m_Name: Music
        m_UniqueId: 
        m_DataType:
          m_Identification: UnityEngine.AudioClip, UnityEngine.AudioModule, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null
        m_IsExposed: 0
        m_Scope: 0
        m_ShowOnInspectorOnly: 0
        m_Tooltip: 
        m_InitializationValue:
          rid: 8736977059536961611
        m_Modifiers: 0
        m_VariableFlags: 0
    - rid: 8736977059536961611
      type: {class: 'Constant`1[[UnityEngine.AudioClip, UnityEngine.AudioModule]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Value: {fileID: 0}
    - rid: 8736977240259559500
      type: {class: VariableNodeModelImp, ns: Unity.GraphToolkit.Editor.Implementation, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Guid:
          m_Value0: 6882645196420839440
          m_Value1: 15610419029098216564
        m_HashGuid:
          serializedVersion: 2
          Hash: 1078b61f5711845f74bc65406659a3d8
        m_Version: 2
        m_Position: {x: 148.25865, y: 280.59692}
        m_Title: Music
        m_Tooltip: 
        m_NodePreviewModel:
          rid: -2
        m_State: 0
        m_InputConstantsById:
          m_KeyList: []
          m_ValueList: []
        m_PolymorphicPortSelections:
          m_KeyList: []
          m_ValueList: []
        m_InputPortInfos:
          expandedPortsById:
            m_KeyList: []
            m_ValueList: 
        m_OutputPortInfos:
          expandedPortsById:
            m_KeyList: []
            m_ValueList: 
        m_Collapsed: 0
        m_CurrentModeIndex: 0
        m_ElementColor:
          m_Color: {r: 0, g: 0, b: 0, a: 0}
          m_HasUserColor: 0
        m_DeclarationModel:
          rid: 8736977059536961610
        m_DeclarationModelHashGuid:
          serializedVersion: 2
          Hash: 4da2c65768075b4892d135f1a368ebac
        m_Mode: 0
    - rid: 8736977240259559505
      type: {class: 'Constant`1[[UnityEngine.AudioClip, UnityEngine.AudioModule]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}
      data:
        m_Value: {fileID: 0}
