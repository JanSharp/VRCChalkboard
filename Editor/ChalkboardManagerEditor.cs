using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace JanSharp
{
    internal static class ChalkboardManagerOnBuild
    {
        private static Chalkboard[] allBoards;
        private static Chalk[] allChalks;

        [OrderedInitializeOnLoad]
        private static void OnAssemblyLoad()
        {
            OnBuildUtil.RegisterTypeCumulative<Chalkboard>(OnChalkboardsBuild, order: -10);
            OnBuildUtil.RegisterTypeCumulative<Chalk>(OnChalkBuild, order: -10);
            OnBuildUtil.RegisterType<ChalkboardManager>(OnBuild, order: 0);
        }

        private static bool OnChalkboardsBuild(IEnumerable<Chalkboard> chalkboards)
        {
            allBoards = chalkboards.ToArray();
            return true;
        }

        private static bool OnChalkBuild(IEnumerable<Chalk> chalks)
        {
            allChalks = chalks.ToArray();
            return true;
        }

        private static bool OnBuild(ChalkboardManager manager)
        {
            SerializedObject so = new SerializedObject(manager);
            EditorUtil.SetArrayProperty(
                so.FindProperty(nameof(ChalkboardManager.chalkboards)),
                allBoards,
                (p, v) => p.objectReferenceValue = v);
            EditorUtil.SetArrayProperty(
                so.FindProperty(nameof(ChalkboardManager.chalks)),
                allChalks,
                (p, v) => p.objectReferenceValue = v);
            so.ApplyModifiedProperties();

            SetIds(allBoards, nameof(Chalkboard.boardId));
            SetIds(allChalks, nameof(Chalk.chalkId));

            return true;
        }

        private static void SetIds<T>(T[] allValues, string idPropertyName)
            where T : Object
        {
            for (uint i = 0u; i < (uint)allValues.Length; i++)
            {
                SerializedObject so = new SerializedObject(allValues[i]);
                so.FindProperty(idPropertyName).uintValue = i;
                so.ApplyModifiedProperties();
            }
        }
    }
}
