using UdonSharp;
using UnityEngine;

namespace JanSharp
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    [SingletonScript("422883cc7af78c19e889139a03b3c8bb")] // Runtime/Prefabs/ChalkboardManager.prefab
    public class ChalkboardManager : UdonSharpBehaviour
    {
        [HideInInspector] public Chalkboard[] chalkboards;
        [HideInInspector] public Chalk[] chalks;
    }
}
