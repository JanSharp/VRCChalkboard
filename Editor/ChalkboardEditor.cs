using UnityEditor;
using UnityEngine;

namespace JanSharp
{
    public static class ChalkboardOnBuildRegister
    {
        [OrderedInitializeOnLoad]
        private static void OnAssemblyLoad() => OnBuildUtil.RegisterType<Chalkboard>(OnBuild);

        private static bool OnBuild(Chalkboard chalkboard)
        {
            bool success = true;
            SerializedObject so = new SerializedObject(chalkboard);

            if (chalkboard.bottomLeft == null || chalkboard.topRight == null || chalkboard.targetRenderer == null)
            {
                Debug.LogError($"{nameof(Chalkboard.bottomLeft)}, {nameof(Chalkboard.topRight)} and {nameof(Chalkboard.targetRenderer)} must all be set.", chalkboard);
                success = false;
            }
            else
            {
                Transform boardParent = chalkboard.bottomLeft.parent;
                so.FindProperty(nameof(Chalkboard.boardParent)).objectReferenceValue = boardParent;
                if (chalkboard.topRight.parent != boardParent)
                {
                    Debug.LogError($"{nameof(Chalkboard.bottomLeft)} and {nameof(Chalkboard.topRight)} must share the same parent", chalkboard);
                    success = false;
                }
            }

            so.ApplyModifiedProperties();

            return success;
        }
    }
}
